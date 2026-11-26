# ADR-0020: Local Infrastructure — Docker Compose vs. Host-Installed Services vs. Test-Containers Only

**Status:** Proposed — drafted by Claude, awaiting review
**Date:** 2026-11-27
**Deciders:** Platform Architect (solo capstone)

## Context

The platform needs Postgres (one database per service), RabbitMQ, Redis and, from Phase 9 onward, Prometheus (alert rules) available on a developer machine, and later the whole stack of services, gateway and frontend. Requirements:

- **One command up, one command down** — a fresh clone should reach a working platform without a setup guide.
- **Disposable** — wiping all state must be a single command, because a payments platform under test needs repeatable starting points (and the audit log is immutable by design, so test data in it can only be cleared by dropping the database).
- **Matches what the tests do** — every integration test already runs against real Postgres/RabbitMQ in Testcontainers; local running should behave the same way.
- **Light enough for a 16 GB solo machine**, alongside an IDE, a browser and the services under development.
- **Reproducible network and security boundaries** — the Audit Service's restricted database role, per-service databases and (later) network segmentation must be expressible as configuration, not as steps in a README.

## Decision

Run local infrastructure — and, from Phase 12, the full stack — with **Docker Compose**: a single `docker-compose.yml` at the repository root.

- Today it runs Postgres, RabbitMQ, Redis and Prometheus. `infra/postgres-init/01-create-databases.sh` creates the per-service databases and the restricted `audit_writer` role on first start of an empty volume; `infra/prometheus/` holds the scrape configuration and the dead-letter-queue alert rule.
- Host ports are fixed in the `3xxxx` range (Postgres `34567`, RabbitMQ AMQP `35672`, management UI `35673`, Redis `36379`, Prometheus `39090`) so each service's `appsettings.Development.json` is stable across restarts and does not collide with software already on the machine.
- Services run from the IDE or `dotnet run` against those ports until Phase 12 adds them to the same file, with health-checked start-up ordering, `.env`-based configuration, restart policies and resource limits, and `edge` / `backend` / `data` networks.
- State lives in named volumes: `docker compose down` keeps it, `docker compose down -v` wipes it.

## Options Considered

### Option A: Host-installed services (Postgres, RabbitMQ, Redis installed directly)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Low to start, high to keep consistent — each dependency has its own installer, service manager, version and config location, and none of it is captured in the repository. |
| Cost | No container overhead, but it pollutes the developer machine and diverges between machines. |
| Scalability | n/a (single machine) |
| Learning value | Low — teaches nothing about the containerized deployment the platform is meant to demonstrate. |

**Pros:** no Docker dependency; native performance.
**Cons:** not reproducible; version drift from the Testcontainers images the tests use; per-service databases and restricted roles become manual steps; no clean wipe; cannot express network boundaries.

### Option B: Docker Compose (chosen)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Low — one file, `up` / `down`, health checks, named volumes, networks. |
| Cost | Light; reuses the Docker installation Testcontainers already requires. |
| Scalability | Single host. No horizontal scaling or zero-downtime rollout — none is claimed. |
| Learning value | Good — containerization, health-checked start-up ordering, network segmentation, configuration and secrets handling, and image release in CI, all in plain, readable configuration. |

**Pros:** reproducible from a clean checkout; identical images to the test suite; wipe-and-restart in seconds; boundaries (roles, networks, ports) are version-controlled configuration; survives Docker restarts without re-provisioning.
**Cons:** single host only; production-style rollout strategies (rolling, autoscaling) can be discussed but not exercised.

### Option C: Testcontainers only (no long-running local stack)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Lowest — nothing to start. |
| Cost | Every run pays container start-up; nothing persists between runs. |
| Scalability | n/a |
| Learning value | Moderate — but there is no running platform to explore, demo, load-test or observe. |

**Pros:** no persistent infrastructure to manage at all.
**Cons:** cannot run services against shared state, use the management UI or Prometheus, demo the platform, or later run load and chaos tests against a live stack.

## Trade-off Analysis

The tests already prove behaviour against real brokers and databases, so the local stack's job is different: to be a *running platform* that can be explored, observed and later load-tested. That needs persistence, stable ports and a one-command lifecycle — which Compose provides at almost no cost beyond the Docker the tests already need. Host-installed services lose reproducibility; Testcontainers alone loses the running system. The price of Compose is that it is a single host, which the platform's own deployment documentation already states plainly: environments are configuration variants of one Compose file, not separate infrastructure.

## Consequences

- Production-style rollout concerns (autoscaling, rolling updates, zero-downtime deploys) are documented as out of scope rather than demonstrated; rollback is "redeploy the previous git-SHA image tag."
- Network segmentation (Phase 12) is the platform's isolation control, in place of any orchestrator-level control; service-to-service mTLS is a documented non-goal.
- Chaos testing (Phase 17) kills containers and relies on restart policies for recovery.
- Initialisation scripts only run against an empty Postgres volume; anything added to them later must also be applied by hand to an existing volume (or the volume wiped).
- Credentials are local-development-only plaintext in `docker-compose.yml`, moving to a gitignored `.env` file in Phase 12, as recorded in `docs/Security-Model.md`.

## Action Items

1. [x] Add `docker-compose.yml`, `infra/postgres-init/`, `infra/prometheus/`; verify Postgres/RabbitMQ/Redis/Prometheus healthy, databases created, alert rule loaded.
2. [x] Point service configuration at the Compose service names and published ports.
3. [x] Document the workflow, ports and credentials in `docs/Deployment-Strategy.md`.
4. [ ] Phase 11: Dockerfiles; Phase 12: add services to Compose, `.env.example`, networks, smoke test.
5. [ ] Review this ADR and set Status to Accepted (or amend).
