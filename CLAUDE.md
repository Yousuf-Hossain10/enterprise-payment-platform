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

**Day:** 56
**Phase:** 11 — Docker Packaging **complete** (Phases 1–11 done; Phases 1–9 pushed through `4757f63`; Phases 10–11 were started without a review checkpoint because you asked me to keep working)
**Last completed:** Day 56 — Frontend image, Trivy scanning, size budget; **Phase 11 complete**. `deploy/docker/Dockerfile.frontend`: `npm ci --ignore-scripts` build, nginx-unprivileged **slim** (uid 101, port 8080, ~43 MB vs 100 MB budget) serving the SPA and **proxying `/api` to the gateway** (single origin; `GATEWAY_URL`/`GATEWAY_RESOLVER` configurable; per-request resolution so it starts before the gateway), SPA fallback, hashed-asset immutable caching, **strict CSP + security headers** (`deploy/docker/nginx/`), Angular prod build set to `inlineCritical:false`/`fonts:false` so it emits no inline script/handler. **Verified:** hardened run (read-only root, caps dropped, no-new-privileges; scratch tmpfs must be owned by uid 101) healthy; **all 28 Playwright tests pass against the packaged nginx image** incl. axe in both colour schemes; new `e2e/tests/csp.spec.ts` proves the CSP is *quiet* (full journey, zero violations/console errors) and *effective* (injected script + `onerror` handler blocked, exfiltration `fetch` to another origin blocked) and **skips itself against the dev server** (confirmed: 4 skipped) so it cannot pass vacuously. `e2e/global-setup.ts` warms the stack with one full journey so cold-start costs aren't charged to whichever test goes first (a first-run flake found and fixed). **Trivy (`scripts/scan-images.sh`, runs from its own container, named cache volume — a bind-mounted cache hit "no space left"): all 7 images clean (0 fixable CRITICAL/HIGH, 0 secrets).** It caught real issues: first frontend base had 68 findings (3 critical); a newer base still had 6 nginx CVEs because **the base pins nginx to its build-time version so `apk upgrade` skipped it** — fixed with `apk add --upgrade nginx` (now 1.30.8). I deliberately did NOT add an ignore list: one CVE was in the resolver, which this config uses. **Phase 11 DoD:** every service has a working multi-stage non-root Dockerfile ✔ (all 7 verified); Trivy zero unresolved critical CVEs ✔; images tagged with the commit SHA ✔ (`scripts/build-images.sh`, `-dirty` for uncommitted builds); "pushed to a registry" ✘ — no registry exists yet (GHCR push lands with the Phase 14 release job). Committed to `main` (`feat(docker): add frontend image and trivy vulnerability scanning`). **Phase 12 (Compose Full Stack) is next.** Nothing since `4757f63` is pushed (needs your explicit go-ahead; ~16 local commits waiting). Learning Journal entries outstanding for you: Day 42, 46, 54 and Phases 5, 6, 7.

**Infra note:** local infrastructure runs on **Docker Compose** (ADR-0020): `docker compose up -d` at the repo root starts Postgres (host 34567; identity/wallet/payment/notification/audit databases and the restricted `audit_writer` role created by `infra/postgres-init/`), RabbitMQ (AMQP 35672, UI 35673, metrics 35692), Redis (36379) and Prometheus (39090). `docker compose down -v` wipes all state. Phase 12 adds the services themselves to the same file; Phase 13 adds per-environment overrides, a migration job and verified backup/restore. In-service `appsettings.json` hostnames use Compose service names (`postgres`, `rabbitmq`, `wallet-service:8080`); each `appsettings.Development.json` uses the published host ports. Design-time EF factories default to Postgres on host port 34567 (override with `<SERVICE>_DB_CONNECTION`). Migrations for Identity, Wallet, Payment and Notification have not been applied to the Compose Postgres (Audit's have); run `dotnet ef database update` per service when a live day needs them.

**Backlog note (carried forward):** Phase 5/6 and Phase 7 Learning Journal entries are still outstanding for the user to write.

*(Update this section at the end of every session so the next session picks up in the right place.)*
