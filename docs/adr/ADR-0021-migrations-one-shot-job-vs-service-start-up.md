# ADR-0021: Migrations — One-Shot Job as Database Owner vs. at Service Start-Up

**Status:** Proposed — drafted by Claude, awaiting review
**Date:** 2026-11-27
**Deciders:** Platform Architect (solo capstone)

## Context

Five services own a database each (Identity, Wallet, Payment, Notification, Audit), all on one Postgres instance, and their schema is managed by EF Core migrations. Something has to apply those migrations, and whatever does so needs rights to create and alter tables. The question from `ADR-Template-and-Starter-Log.md` is what can go wrong when a service migrates its own schema on boot, and what running as a restricted role buys.

Until Day 63 the question was avoided rather than answered: services never migrated (a fresh volume had no tables, so on an empty database the Wallet outbox dispatcher failed fast and the container restart-looped until `scripts/migrate-local.sh` was run by hand), and every service except Audit connected as the **owner** role — the same role that creates tables. That meant the process serving requests could `DROP TABLE`, and a network-isolation review (Day 62) showed that one compromised service could connect to any other service's database, because they shared credentials.

The forces:

- **The serving process should not be able to change the schema.** A SQL-injection or a compromised dependency in a payments service should be limited to the rows it legitimately handles. Audit already proved the pattern: its `audit_writer` role has `SELECT`/`INSERT` only, and triggers reject `UPDATE`/`DELETE`/`TRUNCATE`.
- **Schema change must be a deliberate, observable step with a clear success or failure** — not a side effect of whichever container starts first.
- **A crash-looping service must never be able to leave a migration half-applied.**
- **Services run as several replicas in any real deployment** (even if Compose runs one each) — concurrent starters must not race to migrate.
- **Local developer experience:** `docker compose up` from a clean checkout must produce a working stack with no manual step.
- **Solo project, Compose only** — no external orchestrator and no separate migration-tooling service to operate.

## Decision

Migrations are applied by a **dedicated one-shot job, run as the database owner**, and services connect as **restricted per-service roles that cannot migrate**.

Concretely:

- **`deploy/docker/Dockerfile.migrate`** builds one EF migration *bundle* per database-owning service (`dotnet ef migrations bundle`, framework-dependent) into a small image; **`deploy/docker/migrate/run-migrations.sh`** runs them in turn and stops at the first failure. Bundles need no SDK, source or `dotnet ef` at run time. The connection string is a run-time argument, never baked into the image.
- **`migrate` in `docker-compose.yml`** is a one-shot service (`restart: "no"`) on its own network (`data-migrate`, shared only with Postgres). It is the **only** thing given `POSTGRES_USER`/`POSTGRES_PASSWORD`, the owner credentials.
- **Every database-owning service `depends_on: migrate: condition: service_completed_successfully`.** If migrations fail, no service starts (verified by forcing a wrong owner password: Compose reported `service "migrate" didn't complete successfully` and the dependent service stayed down).
- **`infra/postgres-init/01-create-databases.sh`** creates a runtime role per service (`identity_app`, `wallet_app`, `payment_app`, `notification_app`, `audit_writer`). Each may `CONNECT` only to its own database (`CONNECT` is revoked from `PUBLIC`), has `USAGE` but not `CREATE` on schema `public`, and gets `SELECT, INSERT, UPDATE, DELETE` (Audit: `SELECT, INSERT`) on tables the owner creates *later*, via `ALTER DEFAULT PRIVILEGES`. Passwords come from `.env`.
- **`scripts/verify-database-roles.sh`** proves it by attempting what each role must not do (50 checks: `CREATE`/`ALTER`/`DROP`/`TRUNCATE` refused, other databases refused, Audit `UPDATE`/`DELETE` refused), pairing each refusal with a working operation on the same role, and confirms from `pg_stat_activity` that each running service is connected as its own role and none as the owner.

## Options Considered

### Option A: One-shot migration job, run as the database owner
| Dimension | Assessment |
|-----------|------------|
| Complexity | Moderate: a Dockerfile, a runner script, one Compose service, per-service roles and default privileges. All of it is declarative and inspectable. |
| Cost | A ~370 MB image (the ASP.NET runtime plus five ~30 MB bundles) built once; no running cost, the job exits. |
| Scalability | Independent of replica count: it runs once per deployment, so adding replicas adds no migration contention. |
| Learning value | High: privilege separation, default privileges, bundles, Compose completion-conditions. |

**Pros:**
- Services hold no schema-changing right, so a compromised or buggy service cannot alter or drop tables, and cannot reach another service's database — closing the shared-credentials gap found on Day 62.
- A failed or slow migration is a visible, separate failure with its own logs and exit code; services never start against a half-migrated database.
- No race between replicas: exactly one process migrates.
- Migrations are re-runnable (applied ones are skipped) so the job can run on every `up`, and the same image is what a release pipeline would run before rolling out new service images.

**Cons:**
- A new artifact to build, version and scan (it is covered by `scripts/build-images.sh`, the size budget and the Trivy scan).
- Per-service roles and default privileges are extra moving parts; a table created by a *different* role than the one default privileges name would silently lack grants (mitigated: only the owner creates tables, and the role-verification script would catch a missing grant by failing the "writes rows" check).
- Strictly ordered: new service code that needs a column cannot be deployed before the job has run. This is the intended order, but it makes **expand/contract** migrations (add column, deploy, then drop the old one) a discipline rather than an option.
- Adding a database-owning service means adding it to the job, the init script and Compose — three places.

### Option B: Each service migrates its own schema at start-up
| Dimension | Assessment |
|-----------|------------|
| Complexity | Lowest: one line (`Database.Migrate()`) per service. |
| Cost | None. |
| Scalability | Poor: every replica attempts it on boot, so concurrent starters race (EF takes a lock on its history table, but a slow migration still makes every other replica block or fail its readiness). |
| Learning value | Low; it hides the problem rather than exposing it. |

**Pros:**
- Nothing extra to build or run; "it just works" on first start.
- A service can never run against a schema older than its code.

**Cons:**
- The serving process needs schema-change rights, so the owner role (or equivalent) must be its runtime credential. A compromise of the request-handling process then compromises the schema, and any other database those credentials can reach.
- A service that crash-loops mid-migration can leave a partially applied change; a migration that takes minutes makes the service look unhealthy.
- Replicas race; rolling deploys run old and new code against a schema that is changing underneath the old code.
- Failure is entangled with application start-up, so "the service won't start" has two possible causes that look identical to an orchestrator.

## Trade-off Analysis

The decision turns on **who holds the power to change the schema**. Option B gives it to the most exposed process in the system — the one reachable from the internet through the gateway — and Option A gives it to a short-lived, unreachable job. In a payments platform the schema and the audit trail are what must survive a service compromise, so the extra moving parts of Option A are the right price; Option B's only real advantage (no extra artifact) is one a solo developer pays back every time a migration fails mysteriously.

A middle option — each service migrates itself at start-up *but* behind a distributed lock, using a separate privileged connection string — was considered and rejected: it keeps the privileged credential inside the serving container's environment, which is the thing being removed.

**Accepted cost, stated plainly:** the restricted-role model is only as good as the grants. `ALTER DEFAULT PRIVILEGES FOR ROLE <owner>` covers tables the owner creates after the role exists, which is every table here because the init script runs on the empty volume before the job. A role created *later* (a new service added to an existing volume) needs an explicit one-off `GRANT ... ON ALL TABLES`; that is documented in the init script and caught by `verify-database-roles.sh`.

## Consequences

- No service connects as the database owner. The owner credentials exist only in the `migrate` job's environment and in Postgres itself.
- `docker compose up` from a clean checkout (after `cp .env.example .env`) produces a migrated, working stack with no manual step; the interim `scripts/migrate-local.sh` is deleted. Verified from a wiped state (`docker compose down -v`): job runs, services start, smoke test passes.
- Two new gates in the verification set: `scripts/verify-database-roles.sh` (privilege model) and the failed-migration behaviour (services stay down).
- The same discipline now covers recovery: `scripts/restore-verify.sh` restores into a scratch instance and verifies the Audit hash chain through the real service running as `audit_writer`, so the restored grants are exercised as well as the data; `scripts/check-environment-parity.sh` guarantees no environment override can re-introduce a service, network or credential difference that undoes this model.
- The Day 62 flagged gap — services sharing one owner role and so able to reach each other's databases — is closed at the database layer. Network-level reachability of Postgres is unchanged (one instance); the credentials are now per service.
- Releases must run the job before (or as part of) rolling out service images, and schema changes must be backward-compatible with the previous service version for the window between the two (expand/contract). Phase 14's release job should do exactly this.
- Existing volumes created before this change have no `*_app` roles; `docker compose down -v` is the supported path locally. A real environment would apply the same statements once, by hand.
- Production-grade concerns left out on purpose: no locking beyond what EF takes on its own history table (there is one job instance), no automatic rollback of a failed migration (EF migrations apply transactionally per migration where Postgres allows it; a failed one leaves earlier migrations applied and the job exiting non-zero), and no separate "migration" credential rotation story.

## Action Items

1. [x] Build the migration bundles image and runner — `deploy/docker/Dockerfile.migrate`, `deploy/docker/migrate/run-migrations.sh`
2. [x] Add the `migrate` job and the `service_completed_successfully` dependencies — `docker-compose.yml`
3. [x] Create restricted per-service roles with default privileges — `infra/postgres-init/01-create-databases.sh`; passwords in `.env.example`
4. [x] Point each service's connection string at its own role — `docker-compose.yml`
5. [x] Prove the privilege model — `scripts/verify-database-roles.sh`
6. [x] Include the image in the build, size-budget and vulnerability-scan scripts
7. [ ] Phase 14: run the job as an explicit step of the release pipeline, before new service images roll out
8. [ ] Phase 16 / Security-Model: record the role model and the owner-credential scope in `docs/Security-Model.md`
9. [ ] Review: confirm Option A and the accepted cost above; flip Status to Accepted
