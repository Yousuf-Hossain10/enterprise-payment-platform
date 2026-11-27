# Payment Platform UI

Angular 22 single-page app (standalone components, signals, lazy-loaded routes, Vitest). It talks to **one origin only — the Gateway** — never to an individual service.

## Run it

```bash
npm install
npm start          # ng serve on http://localhost:4200
```

`ng serve` proxies `/api/*` to the gateway on `http://localhost:5227` (`proxy.conf.json`), so the browser sees a single origin: no CORS, and no service address anywhere in the code. Start the gateway and the services it routes to first (see `docs/Deployment-Strategy.md` for ports).

```bash
npm run build      # production build into dist/
npm test           # Vitest, once:  npx ng test --watch=false
npm run e2e        # Playwright end-to-end suite against the REAL stack (see below)
```

## End-to-end tests

`npm run e2e` drives a real browser through the real Angular app, gateway, and the Identity, Wallet and Payment services against real Postgres and RabbitMQ - nothing is mocked. Prerequisite: `docker compose up -d` at the repo root. Then `e2e/prepare.mjs` builds the .NET solution and migrates each service's database, and Playwright starts the whole stack itself (every service is configured purely through environment variables in `playwright.config.ts`, so it works on a fresh clone) and reuses anything already running locally.

- The browser is the Microsoft Edge already on the machine (`E2E_CHANNEL=chrome` for Chrome); no browser download is needed.
- **Against the full Compose stack (what CI does):** `E2E_EXTERNAL_STACK=1 npx playwright test` skips starting any service and tests whatever is already serving `E2E_BASE_URL` (default `http://localhost:4200`) - i.e. the packaged frontend image with nginx and its Content-Security-Policy, in front of the containerised backend (`docker compose up -d --build --wait`). This is the only mode in which the CSP tests run rather than skip. The stack's sign-in rate limit is 5 per minute per client, far below what the suite needs, so start it with `LOGIN_RATE_LIMIT_PER_MINUTE=100000` (a throwaway stack only). `E2E_CHANNEL=chromium` uses Playwright's own Chromium (`npx playwright install chromium`) instead of the installed Edge.
- The suite covers the happy path (register, open an account, add funds, pay, see the balance change), an overspend, a double-click that must not spend twice, reload/session restore, sign-out, wrong credentials, a taken email, isolation between two users, and off-site `returnUrl` rejection.
- Identity's login limit (5 per minute per client) is raised for the suite only, via `LoginRateLimit__PermitLimit`; production keeps the real limit.
- **Accessibility** (`e2e/tests/accessibility.spec.ts`): axe-core (WCAG 2.2 A and AA) runs against every page and the states users actually meet — empty, mid-validation-error, server error, with a toast showing, success and refusal results — in **both the light and dark colour schemes**; a guard test proves the checker really reports violations (missing alt text, low contrast, unlabelled input, empty button), so a clean result means something. Keyboard tests cover the skip link, a full register/sign-out/sign-in using only the keyboard, focus moving to the content after navigation, a visible focus indicator on every control, and dismissing a toast with Escape. Automated checks catch only part of what matters; they complement, not replace, manual screen-reader testing.
- Locators are scoped to each page's named region: during a route change the previous page is still on screen, and both pages have an "Amount" field.


## Authentication

- **Sign-in** (`/login`) posts to `/api/v1/auth/login` through the gateway. The access token is held in memory (`AuthService`), never stored; the rotating refresh token is kept in `sessionStorage` (`TokenStorage`) so a reload keeps the session. The reasoning, and the stronger cookie-session alternative, are in `docs/Security-Model.md` section 2.
- **`authInterceptor`** attaches the token to calls under `/api/v1` only, and on a 401 refreshes and retries **once**. Concurrent 401s share a single refresh — refresh tokens rotate on use, so a second parallel refresh would be rejected and sign the user out. A refresh the server rejects ends the session; a transient failure (network, 502) does not.
- **`authGuard`** keeps signed-out users off `/wallet` and `/payments` and returns them to where they were going after sign-in. It is a convenience, not security: the gateway and services enforce authentication for real.
- **Registration** (`/register`) creates the account and signs the user straight in. `returnUrl` is restricted to same-origin paths by one shared helper (`core/auth/return-url.ts`) used by both pages (open-redirect protection).

## Wallet and payments

- **`WalletStore`** (signals) holds the signed-in user's accounts once, shared by the wallet page and the payment form so they never disagree about a balance. It keeps showing the previous accounts while refreshing, and **clears itself the moment the user signs out** so the next person on this tab never sees the previous one's balances.
- **Money-safe retries.** Every financial write sends an `Idempotency-Key`, and `AttemptKey` keeps it correct: the key is **reused** when a submit's outcome is unknown (network drop, 5xx) so the server recognises a replay instead of moving money twice, and **replaced** when the attempt had a definite outcome (success, or a 4xx refusal) or the user changed the request. A payment is *create* then *capture*; the capture key is `capture-<paymentId>`, so repeating a capture can never debit twice.
- **Add test funds** is a labelled simulation (no real money). Amounts are validated as money: positive, at most two decimal places (a third would be silently rounded by someone), at most the per-request limit.
- The frontend has no debit call: money leaves an account only through a captured payment.

## Structure

```text
src/app/
├── app.ts / app.html      # the shell: skip link, header + primary nav, <main>, footer
├── app.routes.ts          # top-level routes - every feature is lazy-loaded
├── app.config.ts          # providers (router, title strategy)
├── core/                  # app-wide singletons and plumbing - one instance, used everywhere
│   ├── api-config.ts      #   API_BASE_URL ('/api/v1' - relative, gateway origin)
│   ├── app-title-strategy.ts  # "<Page> - Payment Platform" document titles
│   └── not-found-page.ts
├── features/              # one folder per user-facing capability; owns its pages, services, routes
│   ├── auth/              #   /login          (Day 49: sign-in, session, silent refresh)
│   ├── wallet/            #   /wallet         (Day 50: balance view)
│   └── payments/          #   /payments       (Day 50: payment form)
└── shared/                # reusable presentational pieces with no feature knowledge (added as needed)
```

Conventions:

- **Features don't import from each other.** If two need the same thing it belongs in `core/` (behaviour) or `shared/` (UI).
- **Standalone components, no NgModules.** A feature's `*.routes.ts` is its public entry point; `app.routes.ts` loads it lazily, so each feature ships as its own chunk.
- **Every route has a `title`.** It is the first thing a screen reader announces on navigation.
- **Accessibility is part of the shell**, not a later pass: landmarks, a skip link, a visible focus indicator, focus moved to `<main>` after each navigation, and colour tokens chosen for WCAG AA contrast in light and dark schemes. Day 53 verifies this with axe-core.
- **State is signals.** NgRx is not used (see ADR-0009, written on Day 54).
