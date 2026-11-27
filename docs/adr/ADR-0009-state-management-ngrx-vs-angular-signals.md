# ADR-0009: State Management — NgRx vs. Angular Signals

**Status:** Proposed — drafted by Claude, awaiting review
**Date:** 2026-11-27
**Deciders:** Platform Architect (solo capstone)

## Context

Reached at Phase 10. Starter question from `ADR-Template-and-Starter-Log.md`: *at what point does application state become complex enough to justify NgRx's boilerplate?*

What state the Angular frontend (`src/Frontend/payment-platform-ui`) actually has, after Days 48–53:

| State | Owner today | Shared by | Lifetime |
|---|---|---|---|
| Session (access token, signed-in email, "is authenticated") | `AuthService` (`core/auth/auth.service.ts`) | interceptor, guard, shell header, both feature pages | until sign-out or the tab closes |
| The user's accounts and balances | `WalletStore` (`features/wallet/wallet-store.ts`) | wallet page, payments page | cleared on sign-out |
| Transient messages (toasts) | `NotificationService` (`core/notifications/`) | every feature, the global error handler | seconds, or until dismissed |
| Form state (values, validity, in-flight flags) | each page component | one page | one page |

Constraints that matter:

- **Correctness over cleverness.** The one genuinely tricky piece of state logic — the single-flight token refresh (`AuthService.refresh`, required because Identity rotates refresh tokens on use) — is concurrency control, not data-flow bookkeeping. It would be needed under any state library.
- **Cross-slice effects are few and explicit.** A payment changes a wallet balance (`WalletStore.refreshQuietly`); signing out clears the wallet (`effect` in `WalletStore`). No slice derives from more than one other.
- **Bundle and complexity budget.** The production initial bundle is about 74 kB gzipped, with each page lazy-loaded; the app is one developer's pet project with a handful of screens.
- **Tests must stay cheap.** The suite is 251 unit tests plus 24 end-to-end tests; state logic is verified with ordinary unit tests and `HttpTestingController`.

## Decision

Use **Angular signals in small, injectable, single-purpose stores/services**, and do **not** adopt NgRx.

The conventions that make this safe rather than ad hoc (all visible in the code):

1. State lives in a private `signal`, exposed read-only (`asReadonly()`); the only way to change it is a method on the owning service. Components never `set` another service's state.
2. Derived values are `computed`, never copied by hand.
3. Side effects stay in the owning service (HTTP calls, timers, storage) — not in components.
4. Anything user-specific is cleared when the session ends (`WalletStore` watches `AuthService.isAuthenticated`), so one user's data can never be shown to the next on the same tab.
5. Everything that reads state is tested against the real service with a stubbed edge (HTTP or auth), never against a mock of the store itself.

## Options Considered

### Option A: Signals + injectable stores (chosen)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Low. One small class per concern (`WalletStore` is ~100 lines including documentation); no actions, reducers, effects or selectors to write per feature. |
| Cost | No extra dependency; nothing to learn beyond Angular itself. |
| Scalability | Fine for a few independent slices. Degrades if many slices become interdependent, because the data flow lives in method calls rather than in a declared, inspectable pipeline. |
| Learning value | Teaches the platform's current idiom (signals, `computed`, `effect`, zoneless change detection) and keeps the focus on the real distributed-systems problems elsewhere in the project. |

**Pros:** least code, easiest tests, no framework ceremony, works naturally with zoneless Angular, state shape is obvious from reading one file.
**Cons:** no enforced single direction of data flow, no built-in devtools/time-travel, discipline (the conventions above) rather than structure prevents misuse.

### Option B: NgRx (Store, Effects, Selectors)
| Dimension | Assessment |
|-----------|------------|
| Complexity | High for this scope: every slice needs actions, a reducer, selectors and (for HTTP) effects, before any behaviour. The ratio of ceremony to logic would be poor with ~3 small slices. |
| Cost | A sizeable dependency tree and a second mental model alongside Angular's own reactivity. |
| Scalability | Strong when many teams and many interdependent slices share state: a single store, explicit actions, replayable history, mature devtools. |
| Learning value | Real, but it is learning a state-management framework rather than anything this platform's hard problems need. |

**Pros:** enforced unidirectional flow; excellent debuggability via action log and time-travel; established conventions for large teams.
**Cons:** boilerplate dominates at this size; indirection (action → reducer/effect → selector) makes a simple "load accounts" harder to follow than the direct method it replaces.

### Option C: NgRx SignalStore (or another signal-based store library)
A middle path: store structure and conventions with far less ceremony than classic NgRx. Rejected *for now*, not on merit: with three stores, the project's own conventions already provide the structure, and adding a library to formalise three files adds a dependency without removing real complexity. It is the natural next step if the conventions start to feel like they need enforcing.

## Trade-off Analysis

NgRx pays off when the *relationships between* pieces of state are the hard part: many slices reacting to the same events, derived data spanning slices, a need to reconstruct "how did we get here" from an action log. None of that is true here. The hard parts of this frontend's state are elsewhere and are solved by targeted code regardless of library: single-flight refresh, retry-safe idempotency keys (`AttemptKey`), clearing user data on sign-out. Using NgRx would wrap those in more ceremony without changing them.

The honest cost of the chosen approach is that its safety is conventional, not structural. That is acceptable at this size because the conventions are small, are encoded in tests (for example the sign-out clearing test), and every store is one short file.

## Consequences

- New shared state means a new small store following the five conventions, not a new library.
- **Revisit when** any of these become true: more than roughly five or six stores or any store derives from two others; several features must react to the same event in coordinated ways; a bug can only be diagnosed by replaying a sequence of state changes; or more than one developer works on state concurrently. At that point adopt NgRx SignalStore (Option C) first, classic NgRx only if cross-slice event choreography appears.
- Zoneless change detection is relied on (the app config has no Zone.js change-detection provider); signals are what make that work, so this decision and that one reinforce each other.
- State is in memory only (plus the refresh token in `sessionStorage`, see `docs/Security-Model.md` section 2): there is deliberately no persisted client-side cache of financial data.

## Action Items

1. [x] Implement `WalletStore`, `NotificationService` and signal-based `AuthService` following the conventions (Days 49–51).
2. [x] Test sign-out clearing, single-flight refresh and store behaviour (Vitest, `HttpTestingController`).
3. [ ] Review this ADR and set Status to Accepted (or amend).
4. [ ] Re-evaluate against the "revisit when" triggers at the Phase 17 documentation refresh (Day 87).
