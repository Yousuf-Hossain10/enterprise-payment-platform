# ADR-0010: Gateway — YARP vs. Ocelot

**Status:** Proposed — drafted by Claude, awaiting review
**Date:** 2026-11-27
**Deciders:** Platform Architect (solo capstone)

## Context

Reached at Phase 10. Starter question from `ADR-Template-and-Starter-Log.md`: *what's actually different between them beyond "one is Microsoft's"?*

The frontend must talk to a single origin — the gateway (`src/Gateway/Gateway.Api`) — never to individual services. What the gateway actually has to do, all implemented and tested by Day 53:

- **Route by prefix, with no path rewriting**: each service owns `/api/v1/<resource>` (`auth`, `accounts`, `payments`, `notifications`, `audit`).
- **Authenticate at the edge**: validate the JWT with the shared signing key so an unauthenticated request is rejected before costing a downstream call; leave `/api/v1/auth/**` anonymous. The services still validate and authorize for themselves.
- **Expose a deliberately narrow part of one service**: Wallet is routable only for `GET/POST /accounts`, `GET /accounts/{id}` and `POST /accounts/{id}/fund`. Debit and credit are not routable from outside at all — a route allow-list, with a test that proves it.
- **Guarantee a correlation id**: the client's, or a generated one written onto the forwarded request so the downstream service continues the same id.
- **Return RFC 7807 `problem+json`** for its own errors and for upstream failure (502/504), per `docs/API-Guidelines.md`.
- **Later**: per-endpoint rate limiting (Phase 16, Day 81), and tracing/metrics via the platform's shared observability library.

Constraints: .NET 8; the other services are ordinary ASP.NET Core apps sharing `BuildingBlocks.*` middleware (correlation, Serilog, observability, JWT); one developer; the gateway must be testable end to end without infrastructure.

## Decision

Use **YARP** (`Yarp.ReverseProxy` 2.3.0) as an ASP.NET Core reverse proxy configured from `appsettings.json`, with the platform's own middleware around it:

- Routes and clusters are configuration (`ReverseProxy` section in `Gateway.Api/appsettings.json`); cluster addresses are Compose service names in the base file and `localhost` ports in the (gitignored) `appsettings.Development.json`.
- Authentication is the standard ASP.NET Core JWT bearer handler (`AddPlatformJwtAuthentication`), applied per route through YARP's `AuthorizationPolicy` (`anonymous` for `auth`, `default` for the rest).
- Cross-cutting behaviour is ordinary middleware in the same pipeline: `UseStatusCodePages` + `AddProblemDetails` for problem responses, the shared `CorrelationIdMiddleware`, and (planned) ASP.NET Core's built-in rate limiter.
- Tests run the real gateway in front of real Kestrel stub servers (`Gateway.Tests`, 35 tests): routing, forwarding, auth, the Wallet allow-list, correlation, and 502 behaviour.

## Options Considered

### Option A: YARP (chosen)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Low. A route/cluster table in configuration plus a few lines of `Program.cs`; everything else is standard ASP.NET Core middleware the team already uses in every service. |
| Cost | Open source, maintained by Microsoft, no commercial component. |
| Scalability | Built on the framework's own HTTP stack (Kestrel/`HttpClient`); designed as a high-throughput building block. Single-host here, so scale is not exercised. |
| Learning value | High and transferable: it is "ASP.NET Core with a proxy endpoint", so the same middleware, auth, rate-limiting and testing skills apply, and extension points (transforms, custom middleware, `IProxyConfigProvider`) are the framework's own. |

**Pros:** fits the existing pipeline and tooling exactly; authorization policies, rate limiter, problem details, observability are the standard ones; excellent testability (the whole pipeline runs in-process); first-class .NET 8 support; extensible in code when configuration is not enough.
**Cons:** deliberately a *proxy*, not a full API-gateway product — no built-in request aggregation, caching, or admin UI; anything beyond routing/transforms is code you write.

### Option B: Ocelot
| Dimension | Assessment |
|-----------|------------|
| Complexity | Low to start: also a configuration-driven route table, with more gateway-style features in the box. Its own configuration vocabulary and middleware pipeline are a second system to learn alongside ASP.NET Core's. |
| Cost | Open source, community-maintained. |
| Scalability | Adequate for this scale; the project's pace of change and release cadence depend on its maintainers and community rather than the platform vendor. |
| Learning value | Moderate: useful gateway concepts (aggregation, QoS), but the skills are Ocelot-specific more than they are .NET-general. |

**Pros:** more built in for classic API-gateway needs — request aggregation, load-balancing options, QoS/circuit-breaking and caching in configuration; large existing body of examples.
**Cons:** its own configuration schema and an opinionated pipeline that sits somewhat apart from standard ASP.NET Core middleware; features this platform would use (JWT, rate limiting, problem details) are re-expressed in Ocelot's terms; the project's maintenance trajectory is less assured than a Microsoft-maintained component.

## Trade-off Analysis

Beyond "one is Microsoft's", the real difference is **what each gives you versus what it asks you to adopt**. Ocelot ships more gateway features; YARP ships a better-integrated *proxy* and leaves features to the ASP.NET Core pipeline you already have. For this platform the features actually needed are all ones ASP.NET Core already provides well (JWT, rate limiting, problem details, correlation, observability), so YARP's integration beats Ocelot's extra built-ins; the one thing Ocelot offers that the plan might want — request aggregation — is not needed (the frontend makes simple per-resource calls) and would be a deliberate piece of BFF code if it ever were.

The Wallet allow-list is a good illustration: it is just several explicit YARP routes with methods, tested with real requests. Expressing "debit exists but is not routable" is natural in a route table where *absence of a route* is the control.

## Consequences

- Aggregation, response caching and any client-specific shaping (true BFF behaviour) are code to write in the gateway if ever required; none is needed now.
- Gateway resilience (timeouts, active health checks, circuit breaking) is YARP/`HttpClient` configuration or code, not a checkbox; today each cluster has one destination, so retry/failover policy is not yet exercised and is noted for Phase 15/17.
- Rate limiting at the gateway (Day 81) will use ASP.NET Core's rate limiter in the same pipeline; Identity's own per-client login limit already depends on the gateway forwarding the client address (`X-Forwarded-For`, trusted only from the gateway's network) — a coupling to keep in mind when the gateway gains its own proxy in front.
- Route configuration is part of the security posture (the Wallet allow-list): changes to `appsettings.json` routes deserve the same review as code, and `Gateway.Tests` is the safety net.

## Action Items

1. [x] Scaffold YARP with routes for all services; JWT validation, problem+json, correlation (Day 47).
2. [x] Restrict Wallet to an explicit allow-list and test that debit/credit are unreachable (Day 50).
3. [ ] Review this ADR and set Status to Accepted (or amend).
4. [ ] Add gateway rate limiting (Phase 16, Day 81) and revisit resilience policies (Phase 15/17).
