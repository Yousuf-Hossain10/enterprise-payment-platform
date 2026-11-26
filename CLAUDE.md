# Enterprise Payment Platform — Capstone Project Context

This is a solo capstone project simulating a production-grade fintech platform (.NET 8 microservices, Angular, Docker Compose, full observability/security/CI-CD).

**Remote repository:** https://github.com/Yousuf-Hossain10/enterprise-payment-platform

Read the following files in this folder before doing any work — they are the full spec, in order of authority:

1. `Enterprise_Payment_Platform_Developer_Instruction.md` — original spec and non-negotiable engineering rules
2. `Enterprise_Payment_Platform_Tutorial.md` — the phase-by-phase build guide (19 phases, with code patterns and Definitions of Done)
3. `Phase4-17_Breakdown_and_Security_Model.md` — expanded phase detail and the Security-Model.md outline
4. `Sprint-Plan-Day-by-Day.md` — the day-by-day schedule this project follows; **this is what tells you what to build today**
5. `ADR-Template-and-Starter-Log.md` — Architecture Decision Record format and the log of decisions to make
6. `Learning-Journal-Template.md` — devlog format for documenting the learning journey
7. `Concept-Study-Guide.md` — underlying theory per phase

## Non-negotiable rules

- **One day's tasks at a time.** Look up today's day number in `Sprint-Plan-Day-by-Day.md` (see "Current Progress" below), do only that day's tasks, then stop for that session.
- **Always state which Day/Phase you're working on** before starting, and confirm it matches what's expected next.
- **Autonomy within a phase, checkpoint between phases.** You do not need my explicit approval for each day's local commit — commit to `main` at the end of each day's tasks with the message from `Sprint-Plan-Day-by-Day.md` (or an accurate equivalent if the work diverged), update "Current Progress" below, and move to the next day in the same session if I've asked you to keep going. Stop and wait for explicit review before: (1) pushing to `origin` — batch several days of local commits into one push when I ask for a checkpoint, not after every commit; (2) starting a new phase; (3) any ADR decision point (see below). If anything in a day's work feels architecturally significant or uncertain even if it's not an ADR point, flag it in your summary rather than pushing ahead silently.
- **Commit directly to `main` through Phase 13.** No feature branches or PRs yet — there's no CI to gate them on until Phase 14 adds branch protection and required checks (Day 71), so a PR before then has nothing to review against. Don't use `/create-pr` or similar until Phase 14.
- **Never skip ahead to a later phase** even if it would be more convenient — dependencies matter, and so does not overwhelming a single session.
- **No placeholder or stub code** unless a task explicitly calls for scaffolding — this repo is meant to read as production-oriented throughout, per the main instruction doc.
- **Follow the Definition of Done** for the current phase (in the tutorial) before considering a phase complete, not just the day's task list.
- **Commit messages**: Conventional Commits (`type(scope): imperative summary`), per the conventions section at the top of `Sprint-Plan-Day-by-Day.md`. Use the exact commit message suggested for the day unless the actual work diverged — then write an accurate one in the same style.
- **ADRs are drafted by Claude, reviewed by me.** (Reversed 2026-08-17 — originally "mine to write, not yours.") When a day's tasks reach a decision point listed in `ADR-Template-and-Starter-Log.md`, draft the full ADR — Context, Decision, Options Considered, Trade-off Analysis, Consequences, Action Items — grounded in the actual implementation (real file paths, real parameters), and flag it for review rather than stopping and waiting.
- **Remind me to write a Learning Journal entry** at the end of any day marked with one in the sprint plan, before moving on.

## Current Progress

**Day:** 45
**Phase:** 9 — Audit Service (Phase 8 — Notification Service — complete)
**Last completed:** Day 45 — Paginated/filterable audit query API. `GET /api/v1/audit?entityId=&type=&correlationId=&from=&to=&cursor=&limit=&order=` (`Audit.Api/Controllers/AuditController`): cursor (keyset) pagination on the unique chain `Sequence` per `docs/API-Guidelines.md` — response `{items, nextCursor}`, next page detected by fetching limit+1 (no COUNT over a growing table), opaque base64url cursor (hand-rolled; `Base64Url` is .NET 9 only), `order=desc` (newest first, default) or `asc`, limit 1–200, `from` inclusive/`to` exclusive on `OccurredAtUtc`, all filters combinable; invalid parameters → RFC 7807 `problem+json` 400. Read-only: no write routes exist (POST/PUT/PATCH/DELETE → 405). Secured with JWT + `[RequirePermission("audit:read")]` — Identity issues no roles today, so **nobody can read the audit log until an operator is granted `audit:read`** (fail-closed; granting it is future Identity/role work). Application: `QueryAuditEntriesQueryHandler`, `AuditCursor`; Infrastructure: `AuditQueryRepository` (AsNoTracking). Bug found by the HTTP test and fixed: class-level `[Produces("application/json")]` was forcing problem responses to `application/json` — removed. **Note:** `Payment.Api`'s `PaymentsController` has the same `[Produces("application/json")]` attribute, so its error responses likely have the same content-type defect — not verified or touched. 98 Audit tests (cursor/handler unit tests; WebApplicationFactory HTTP tests against real Postgres as `audit_writer`: 401/403/200, each filter, combined filters, full pagination walks in both orders over 60 rows, cursor stability under concurrent inserts, 400s, no write routes). Committed to `main` (`feat(audit): add paginated audit query api`), not yet pushed. Day 44's correlation-id gap flag (events carry no correlation id, so Audit's `CorrelationId` is always null) still stands for your decision.

**Infra note (changed 2026-11-27):** **Kubernetes has been removed from the entire project** (user decision — too heavy for a pet project). Local infrastructure is **Docker Compose**: `docker compose up -d` at the repo root starts Postgres (host 34567; identity/wallet/payment/notification databases created by `infra/postgres-init/`), RabbitMQ (AMQP 35672, UI 35673, metrics 35692), Redis (36379) and Prometheus (39090), with the same credentials as before. Deleted: `scripts/bootstrap.*`/`teardown.*`, `infra/*-values.yaml`, ADR-0011/0012/0013/0016 skeletons and the Day 62/66 journal skeletons. Spec and docs rewritten to match: Phase 12 is now **Compose Full Stack** (Days 57–62), Phase 13 (Helm) is removed (Days 63–66 unallocated), Phase 14's Helm job became Compose validation + image release, mTLS/service mesh is a documented non-goal. In-service `appsettings.json` hostnames now use Compose service names (`postgres`, `rabbitmq`, `wallet-service:8080`). ADR-0020 (Compose vs Kubernetes) is **drafted and awaiting your review**. EF migrations have not yet been applied to the fresh Compose Postgres (run per service when a live day needs them).

**Backlog note (carried forward):** Phase 5/6 and Phase 7 Learning Journal entries are still outstanding for the user to write.

*(Update this section at the end of every session so the next session picks up in the right place.)*
