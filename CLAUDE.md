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

**Day:** 51 (+ decisions follow-up)
**Phase:** 10 — Angular Frontend (Phases 1–9 complete and pushed through `4757f63`)
**Last completed:** Day 51 follow-up — the three open decisions, resolved (you asked me to pick the best fit for the project). **(1) Token storage — accepted as-is, documented:** access token in memory, refresh token in `sessionStorage`; the gateway cookie-session (BFF) is recorded in `docs/Security-Model.md` §2 as the production upgrade path but NOT built (it would rework Identity's delivery, gateway transforms/CSRF and the whole frontend auth layer — disproportionate for this project). In-scope XSS mitigations: Angular output escaping (no `innerHTML`/`bypassSecurityTrust*`), no third-party scripts, and a strict **Content-Security-Policy to be served with the frontend image (Phase 11, Day 56)**. **(2) Payment ownership — fixed** (`785b0d4`): `Payment.OwnerId` recorded from the JWT subject at creation (migration `AddPaymentOwner`, applied to the live DB; pre-existing dev rows are unowned and so unreachable); `GET /payments/{id}` and capture are scoped to the owner and answer 404 identically for someone else's payment; reusing another user's idempotency key is a 409 revealing nothing; `PaymentErrors` constants replace magic strings; handlers reject an empty caller. Payment.Tests 95 (incl. real-Postgres two-user HTTP tests). **(3) Registration page — built:** `/register` (email, password with the 12-char rule shown up front and linked via `aria-describedby`, confirm-password with an accessible mismatch error, `autocomplete=new-password`), registers then signs in automatically and lands on `returnUrl`/wallet; server errors (e.g. email taken) shown inline; header gains "Create account", login/register link to each other carrying `returnUrl`. The open-redirect protection is now a shared, tested helper (`core/auth/return-url.ts`). Frontend tests **239**. Docker had been restarted (containers stopped; volumes intact) — `docker compose up -d` brought everything back and the Payment migration was applied to the live DB. Committed locally; **nothing since `4757f63` is pushed** (the last push attempt was blocked by the permission classifier — it needs your explicit go-ahead). Learning Journal entries outstanding for you: Day 42, Day 46, Phases 5, 6, 7.

**Infra note:** local infrastructure runs on **Docker Compose** (ADR-0020): `docker compose up -d` at the repo root starts Postgres (host 34567; identity/wallet/payment/notification/audit databases and the restricted `audit_writer` role created by `infra/postgres-init/`), RabbitMQ (AMQP 35672, UI 35673, metrics 35692), Redis (36379) and Prometheus (39090). `docker compose down -v` wipes all state. Phase 12 adds the services themselves to the same file; Phase 13 adds per-environment overrides, a migration job and verified backup/restore. In-service `appsettings.json` hostnames use Compose service names (`postgres`, `rabbitmq`, `wallet-service:8080`); each `appsettings.Development.json` uses the published host ports. Design-time EF factories default to Postgres on host port 34567 (override with `<SERVICE>_DB_CONNECTION`). Migrations for Identity, Wallet, Payment and Notification have not been applied to the Compose Postgres (Audit's have); run `dotnet ef database update` per service when a live day needs them.

**Backlog note (carried forward):** Phase 5/6 and Phase 7 Learning Journal entries are still outstanding for the user to write.

*(Update this section at the end of every session so the next session picks up in the right place.)*
