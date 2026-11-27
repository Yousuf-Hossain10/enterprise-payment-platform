# Security Model

This is the outline defined in `Phase4-17_Breakdown_and_Security_Model.md`, populated with what's actually decided as of Phase 1. Several sections are deliberately thin here and get filled in by the phase that implements them (noted per section) — this file is written once at Phase 1 and kept living, not written once and frozen.

## 1. Identity & Access

- **Authentication flow:** username/password login issuing a JWT access token + refresh token pair (Identity Service, Phase 5). No third-party OIDC provider — Identity *is* the authorization server for this platform, which is a deliberate scope reduction appropriate for a simulation rather than a real multi-tenant system.
- **Role/claims model:** JWT carries role and permission claims; authorization is enforced via the `[RequirePermission("wallet:debit")]`-style attribute from `BuildingBlocks.Security` (`Coding-Standards.md`), not ad hoc role string checks in handlers.
- **Service-to-service auth:** every service validates the same JWT issued by Identity (shared signing key/JWKS) rather than services re-authenticating to each other independently. Whether internal calls (e.g. Payment → Wallet) also require the caller's JWT to be forwarded, versus a separate service-identity credential, is decided in Phase 5/7 as those services are built — flagged here as an open question, not yet an ADR-worthy one on its own.

## 2. Token Lifecycle

- Access token TTL and refresh token rotation/revocation strategy are decided as ADR-0005 (JWT vs. opaque tokens + introspection) in Phase 5 — not finalized yet, per `Technology-Decisions.md`'s ADR index.
- Whatever the TTL, refresh tokens rotate on use (a used refresh token is immediately invalidated and replaced) and are revocable server-side (`RefreshToken.Revoked` flag, per the domain model sketched in the tutorial's Phase 5 section) — this part is fixed regardless of the ADR-0005 outcome, since it's a baseline expectation, not a trade-off.
- **Ownership is enforced where the data lives.** Every Wallet account operation and every Payment read or capture is scoped to its owner using the validated token's subject (never a client-supplied owner): Wallet checks `Account.OwnerId`, Payment checks `Payment.OwnerId` (recorded from the JWT subject at creation). Something that belongs to someone else is reported exactly like something that does not exist (404), so a caller cannot probe which ids exist. Payment also forwards the paying user's own token to Wallet when capturing, so a payment naming another user's account fails at the wallet. Idempotency keys are global, so reusing a key first used by another user is a 409 that reveals nothing about the original request. *Legacy data:* payments created before ownership was recorded (development data only) have no owner and are therefore unreachable.
- **Browser token storage (Angular frontend, Day 49).** The 15-minute access token is held **in memory only** and never written to any storage. The 14-day refresh token is kept in `sessionStorage` (cleared when the tab closes, not shared across tabs) so a page reload does not sign the user out; on start-up the app trades it for a new access token before the first route renders. This is a deliberate trade-off: any script running in the page (XSS) can read `sessionStorage`, whereas memory-only storage would sign the user out on every reload. Mitigations: refresh tokens rotate on every use (a stolen, already-used token is rejected), are revocable server-side, and the frontend ships no third-party scripts. **Decision (accepted for this project):** keep this model. For a single-origin, no-third-party-script simulation it is proportionate, and the cookie-session alternative — the gateway (already the BFF) holding the tokens and giving the browser only an `httpOnly`, `SameSite=Strict` session cookie so no token ever reaches page script — would mean reworking Identity's token delivery, the gateway (response transforms, cookie handling, CSRF protection) and the frontend's whole auth layer. It is the right design for a real deployment and is recorded here as the production upgrade path, not built. The proportionate XSS mitigations that ARE in scope: Angular's default output escaping (no `innerHTML`/`bypassSecurityTrust*` anywhere), no third-party scripts, and a strict `Content-Security-Policy` served with the frontend image (Phase 11, Day 56).
- Signing keys do not live in `appsettings.json` or source control — local dev sources them from a gitignored `.env` file (Phase 12); where a real system would keep them (Vault, a cloud KMS) is noted as a "how this would differ in production" callout when Phase 16 is reached, not implemented here.

## 3. Secrets Management

- **Local/dev:** credentials live in a gitignored `.env` file with a committed `.env.example` of local-dev values; `docker-compose.yml` contains no secret and refuses to start if one is missing (Phase 12).
- **Database privilege separation (Phase 13, ADR-0021):** the database *owner* credentials are used only by the one-shot migration job. Each service connects to its own database as its own restricted role (`identity_app`, `wallet_app`, `payment_app`, `notification_app`, `audit_writer`): it cannot change the schema, cannot connect to any other service's database, and Audit's role is append-only (`SELECT`/`INSERT`; triggers also reject `UPDATE`/`DELETE`/`TRUNCATE`). A compromised service is therefore limited to the rows it legitimately handles. Proven by `scripts/verify-database-roles.sh`. This is an accepted risk at this project stage — the local Compose stack (see `Deployment-Strategy.md`) is single-user with no external exposure.
- **What a real production system would do instead:** a secrets manager (Vault, a cloud KMS or secrets service) with rotation and audited access, rather than env files. Not implemented — standing one up for a solo local-only project would be infrastructure cosplay without a real secret-rotation need to justify it; noted here as a known simulation gap.
- CI/CD secret handling (how GitHub Actions accesses deploy credentials without printing them to logs) is defined in Phase 14 once the pipeline exists.

## 4. Network Security

- Compose network segmentation (Phase 12, Day 61) — separate `edge`, `backend` and `data` networks — means only the gateway and frontend are published to the host, and a container can only reach the networks it joins (e.g. only services that own a database join `data`). No service can reach another service or datastore it has no documented reason to use.
- TLS terminates at the edge (a load balancer in a real deployment; this local simulation serves plain HTTP on localhost, and the services themselves do no HTTPS redirection — inside a container there is no HTTPS port to redirect to); internal Compose-network traffic is plaintext HTTP — mTLS between services is an explicit, documented non-goal, not an oversight, since network segmentation already provides meaningful isolation without the operational cost of a service mesh at this scale.

## 5. Data Protection

- Postgres encryption at rest is deferred to whatever the underlying storage layer provides (Docker named volumes have no encryption-at-rest guarantee) — noted explicitly as a simulation limitation, not something this project claims to solve.
- **This platform simulates payment data; it does not process real payment data.** No real cardholder data, no real PCI-DSS scope. Amounts, account identifiers, and "payments" are internal-ledger constructs only — this is stated here explicitly so the security posture is never misread as a claim of real financial-system compliance.
- PII is limited to what Identity stores (email, password hash) — no additional PII fields are planned elsewhere in the system as currently scoped.

## 6. Application Security Controls

- Input validation via FluentValidation base validators (`BuildingBlocks.Common`, Phase 4) on every command/query DTO — validation happens at the Application boundary, not scattered in controllers.
- Rate limiting at the Gateway on sensitive endpoints (login, payment creation) — implemented in Phase 16 (Day 81), specified here as a requirement so it isn't dropped.
- Idempotency-key enforcement on financial endpoints — see `API-Guidelines.md`.
- Dependency scanning (Dependabot/Snyk) and secrets scanning (gitleaks) run in CI from Phase 16 (Day 80) onward.

## 7. Threat Modeling

- Full STRIDE threat models for Wallet, Payment, and Identity are written in Phase 16 (Day 79) — these are the three highest-value targets (money movement and the credentials that unlock it), so they're modeled first and in most depth.
- Notification and Audit get lighter-weight review at the same time, since their blast radius on compromise is materially lower (no money movement, no credential storage).

### 7.1 Identity Service — early threat notes (Phase 5)

These two threats are addressed now, ahead of the full Phase 16 STRIDE pass, because Identity issues the credential every other service trusts — leaving them unmitigated until Day 79 would mean weeks of the platform running with no defense at all.

- **Brute-force credential guessing (Spoofing).** `POST /api/v1/auth/login` is rate-limited per client IP: 5 attempts per rolling 1-minute window (`Identity.Api/LoginRateLimiting.cs`), fixed-window, no queueing — the 6th attempt in a window gets `429` immediately rather than waiting. This is a service-level stopgap: the Gateway doesn't exist yet (Phase 10) and its own rate limiting on sensitive endpoints lands Phase 16 (Day 81); this policy is the interim defense-in-depth layer and stays in place as a second layer once the Gateway's exists too. Per-IP partitioning is a known-imperfect mitigation (shared NAT/proxy IPs, IPv6 rotation) — a stronger identity-aware limiter (per-account, with backoff) is left as a Phase 16 refinement rather than solved here, since the login handler already returns the same generic "Invalid email or password" error for both unknown-email and wrong-password cases, which removes the cheaper enumeration attack this would otherwise also need to cover.
- **Refresh token theft (Spoofing / Elevation of Privilege).** Refresh tokens are opaque, high-entropy (64 random bytes, base64url), and stored server-side only as a SHA-256 hash — a database read alone (backup leak, read replica compromise) does not yield a usable token. Rotation-on-use means a stolen-but-unused token is invalidated the moment the legitimate client next refreshes, and the replaced-token chain (`ReplacedByTokenHash`) means a captured *and* replayed old token, after the legitimate client has already rotated past it, is detectable as reuse rather than silently accepted — see `RefreshCommandHandler`. Logout (`RevokeCommandHandler`) gives an explicit server-side kill switch independent of expiry. What's *not* yet built: automatic revoke-entire-chain-on-reuse-detected (currently reuse of an already-rotated token just fails closed as "invalid," it doesn't proactively revoke the rest of that user's active tokens) — flagged as a Phase 16 hardening item, not a Phase 5 gap, since the baseline (fail closed) is already safe, just not maximally responsive.

### 6.1 Audit log integrity (Phase 9)

The Audit Service's `AuditEntries` table is protected in layers, each with a stated limit (see ADR-0008 and `Audit-Retention-Policy.md`):

- **Privilege separation.** The service runs as the `audit_writer` role with only `SELECT`/`INSERT`; migrations run as the database owner. A compromised Audit Service process cannot rewrite history through its own connection.
- **Guard triggers.** `UPDATE`/`DELETE`/`TRUNCATE` are rejected for every role, including the owner, so accidents and casual tampering fail loudly. *Limit:* a database superuser can drop the trigger.
- **Hash chain.** Each entry's SHA-256 covers its content and its predecessor's hash; `GET /api/v1/audit/verify` finds an edited, removed, inserted or reordered row and reports where. *Limit:* on its own it proves internal consistency and **detects** tampering — it does not prevent it, and an attacker who can rewrite every row from some point forward can recompute valid hashes.
- **External anchor.** `AuditAnchorBackgroundService` publishes the chain head (sequence + hash) to the structured log every five minutes (`Audit chain anchor` events), and `GET /api/v1/audit/verify?anchorSequence=&anchorHash=` proves the anchored entry still carries exactly the published hash — which catches the full-rewrite-with-recomputed-hashes attack that the chain alone cannot (covered by a test). The anchor is only as strong as the place the logs go: stdout to the log pipeline (Loki, Phase 15) is a separate store with its own access and retention, but not write-once; a production system would also publish to object-lock storage or a transparency log.
- **Read access.** `audit:read` permission required; no role currently grants it, so the log is unreadable until an operator model exists (fail-closed).
- **Completeness.** Audit sees only what is published on the event bus, so an action that publishes no event is not audited. Events carry the correlation id of the request that caused them, so an audit entry can be tied to the originating request (`correlationId` filter); an event raised outside any request is recorded with a null correlation id.

## 8. Security Testing

- OWASP ZAP baseline scan against the running platform, Phase 16 (Day 82). Findings are triaged in the same day's ADR/journal entry; no unresolved high-severity findings is the Definition of Done bar (per `Phase4-17_Breakdown_and_Security_Model.md`).
- Cadence beyond the one-time Phase 16 scan (e.g. re-running before considering the project "done" in Phase 17) is noted as a to-do rather than committed to a fixed schedule, since this is a capstone, not an operated production system with an ongoing release cadence.

## 9. Incident Response

- In a solo/simulated context, "incident response" means: the project owner plays every role (detector, responder, postmortem author). This is stated explicitly rather than pretending an on-call rotation exists.
- A written incident-response runbook is produced in Phase 17 (Day 88) and dry-run at least once before being considered done, per that phase's Definition of Done.
- Until Phase 17, if something resembling a real security issue is found during development (e.g. a secret accidentally committed), it's treated seriously in the moment — fixed, rotated if it was a real credential, and noted in that day's Learning Journal entry — rather than deferred to "the security phase."
