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
```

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
