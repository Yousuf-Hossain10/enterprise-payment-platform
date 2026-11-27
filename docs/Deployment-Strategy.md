# Deployment Strategy

## Local Infrastructure: Docker Compose

Local infrastructure and (from Phase 12) the full platform run on **Docker Compose** — `docker-compose.yml` at the repository root, with per-environment override files from Phase 13. See ADR-0020 for why Compose.

Daily workflow:

```bash
docker compose up -d        # start Postgres, RabbitMQ, Redis, Prometheus
docker compose ps           # check health
docker compose down         # stop; data is kept in named volumes
docker compose down -v      # stop and wipe all data (fresh start)
```

Application services run in the same Compose stack (`docker compose up -d --build`), or from the IDE / `dotnet run` against the published host ports with `docker compose up -d postgres rabbitmq`. The published infrastructure ports are a **dev-environment** feature (`deploy/compose/dev.yml`).

| Component | Host port | Notes |
|---|---|---|
| Postgres | `34567` | user `payment_platform`; databases `identity`, `wallet`, `payment`, `notification`, `audit` created by `infra/postgres-init/01-create-databases.sh` on first start of an empty volume |
| RabbitMQ AMQP | `35672` | user `payment_platform` |
| RabbitMQ management UI | `35673` | http://localhost:35673 |
| RabbitMQ Prometheus metrics | `35692` | per-queue metrics served on `/metrics/detailed` |
| Redis | `36379` | password auth |
| Prometheus | `39090` | scrapes RabbitMQ; evaluates `infra/prometheus/alerts/*.yml` (dead-letter-queue alert) |

Host ports are deliberately in the `3xxxx` range to avoid colliding with other software on a developer machine. They match each service's `appsettings.Development.json`, so nothing needs reconfiguring when the stack is recreated.

### Service ports when running from the IDE

Services run on their `launchSettings.json` HTTP ports; the Gateway (the single origin the frontend uses) is the only thing a client should ever call. The gateway's `appsettings.Development.json` points each cluster at these:

| Service | Local HTTP port |
|---|---|
| Gateway | `5227` |
| Identity | `5182` |
| Wallet | `5107` |
| Payment | `5019` |
| Notification | `5053` |
| Audit | `5285` |

Inside the Compose network (Phase 12) every service listens on `8080` and is addressed by its Compose service name (`http://identity-service:8080`, ...), which is what the base `appsettings.json` files already use.

Grafana and Loki join the Compose stack in Phase 15 (observability).

## `BuildingBlocks.Observability` + EF Core Npgsql: Pin `Npgsql.OpenTelemetry` to 8.x

Any service that references both `BuildingBlocks.Observability` (for `AddNpgsql()` tracing instrumentation, Day 15) and `Npgsql.EntityFrameworkCore.PostgreSQL` (for its own DbContext) will hit a runtime `TypeLoadException` — `Npgsql.OpenTelemetry`'s default version resolves to Npgsql 10.x transitively, which is binary-incompatible with the 8.x-line Npgsql the EF Core provider expects, even though both projects build cleanly (the conflict only surfaces when the app actually opens a connection). First hit and fixed in Identity Service, Day 18 — `Ping.Api`'s Phase 4 composition proof didn't catch this because it never used a real DbContext, only in-memory fakes.

**Fix:** `BuildingBlocks.Observability.csproj` pins `Npgsql.OpenTelemetry` to `8.0.9` explicitly (matching the 8.x line the rest of the stack uses) rather than letting it float to whatever's latest. If a service also references `AspNetCore.HealthChecks.NpgSql` for its readiness check, pin that to the matching `8.0.x` line too — its newer versions have the same problem.

## Environments

There is one real environment: a developer machine running Docker Compose. `dev`, `staging` and `prod` are **configuration variants of the same Compose file**, not separate infrastructure — stated explicitly so the distinction isn't mistaken for a claim of real multi-environment hosting.

| Environment | Purpose | How it differs (and only this) |
|---|---|---|
| **dev** (`deploy/compose/dev.yml`) | Local iteration; the default | Infrastructure ports published on loopback, `Debug` logging, relaxed limits (2 CPU / 768 MB per .NET service), images built locally and tagged `local` |
| **staging** (`staging.yml`) | A dress rehearsal of the production configuration | Images pinned to `IMAGE_TAG`, base file's production-like limits, `Information` logging, rotated container logs, no infrastructure ports |
| **prod** (`prod.yml`) | The "as if this were real" configuration, deployed by the CI release job behind a manual approval gate (Phase 14) | Images pinned to a git SHA and never built on the host (`up --no-build`), `Warning` logging, memory reservations on top of the limits, rotated logs, nothing published but the frontend |

The base file, `docker-compose.yml`, is the **topology**: which services exist, their networks, health checks, dependencies and restart policies. It is identical in every environment. An override may change only **image tag, resource limits, log level, log rotation and published ports** — never which services or networks exist — so a bug caught in dev is exercising the same topology production runs. `scripts/check-environment-parity.sh` turns that rule into a test: it renders the merged configuration of each environment, blanks out exactly those fields, and requires everything else to be identical. Proven able to fail: a prod-only extra service, a prod-only network change, and a prod-only health-check/secret change are each reported.

```bash
# select the environment with COMPOSE_FILE in .env (dev is the default in .env.example), or with -f:
docker compose -f docker-compose.yml -f deploy/compose/prod.yml config --quiet      # validate the merged file
IMAGE_TAG=$(git rev-parse --short HEAD) docker compose -f docker-compose.yml -f deploy/compose/prod.yml up -d --no-build
```

Notes:

- The only door in is the frontend (`edge` network, port `4200`, `FRONTEND_HOST_PORT`); the gateway itself is not published — the frontend's nginx proxies `/api` to it so the browser sees one origin. The original plan said "only the gateway published"; this is the same intent with the frontend in front.
- Infrastructure ports live only in `dev.yml`. Compose appends list-valued keys (`ports`) from an override to the base's list rather than replacing them, so the base file cannot carry them or prod could not drop them.
- Log level is `Serilog__MinimumLevel__Default` (and the `Microsoft.AspNetCore` override) on the six .NET services. Note that the `Logging:LogLevel` section in each `appsettings.json` is **not** read by Serilog — the services log through `UsePlatformSerilog`, which reads `Serilog:*` — so it is these variables, not that section, that control verbosity.
- Staging and prod refuse to start without `IMAGE_TAG` (`${IMAGE_TAG:?...}`), so an unpinned `latest`-style deployment cannot happen by omission. Images are tagged with the commit SHA by `scripts/build-images.sh`; pushing them to a registry arrives with Phase 14's release job.

## Metrics and Dashboards (Phase 15)

Prometheus scrapes the six .NET services (`/metrics` on port 8080, job name = Compose service name) and RabbitMQ every 15 s. Grafana (`http://localhost:33000` in dev; sign in as `admin` with `GRAFANA_ADMIN_PASSWORD` from `.env`; not published in prod) has its data source and dashboards **provisioned from files** in `infra/grafana/`, so a fresh `docker compose up` has working dashboards with nothing clicked together and the UI cannot silently drift from the repository (`allowUiUpdates: false`).

**One RED dashboard per service** (`infra/grafana/dashboards/Services/`, folder *Services*): **R**ate (requests/s, by route and by status class), **E**rrors (5xx share, 5xx per second by route — the service's failures — with 4xx shown separately because those are the caller's mistakes), **D**uration (p50/p95/p99 from the request-duration histogram), plus saturation hints (in-flight requests, thread-pool queue, Kestrel connections, managed heap). Health probes and the metrics scrape are excluded so an idle service does not look busy. The six files are **generated from one template** (`python infra/grafana/generate_dashboards.py`) so they cannot drift and a change to what "RED" means is made once; the generated JSON is committed.

**Network placement.** Prometheus joins each service's own `to-<service>` network (hub-and-spoke, like the gateway) so it can scrape without the services being able to reach each other; Grafana sits on a `dashboards` network shared with Prometheus alone. `scripts/verify-network-isolation.sh` proves it: Prometheus reaches every service and RabbitMQ's metrics port but not Postgres; Grafana reaches Prometheus and nothing else. (That check found a real gap while building this: Grafana first shared the `monitoring` network with RabbitMQ and could reach the broker — now fixed.)

**Platform overview** (`Platform / Platform overview`, uid `platform-overview`) answers "is the platform healthy, and if not, where": user-facing RED at the gateway (rate, 5xx share, p95), the **dead-lettered message count** (red above 0), scrape targets up; the same three signals per service; RabbitMQ queue depth, unacknowledged messages and consumers per queue; **database connection-pool utilisation** per service (Npgsql's `db_client_connections_usage` / `_max`, with amber and red bands at 70% and 90%), connections used and idle, and database command p95; thread-pool queue and in-flight requests. Every service dashboard links to it.

**Pool metrics need the Npgsql meter.** `BuildingBlocks.Observability` subscribes to the `Npgsql` meter (a unit test fails if that line is removed: without it the pool panels go silently empty). Npgsql 8.0.9 exports usage, maximum and create time but no pending-requests count, so saturation is `used / max`.

**Pool size is capped on purpose.** Each service's pool is limited to `DB_POOL_SIZE` (default 15) connections in its connection string. Npgsql's default maximum is 100 per pool, and five services could then ask Postgres (`max_connections` 100, 3 reserved) for 500 connections: the server would refuse them long before any pool looked full, so a "pool utilisation" panel would sit at 20% while requests failed. 5 x 15 = 75 leaves headroom for the migration job and operators. What is *not* monitored: Postgres's own connection count (there is no `postgres_exporter`), so a runaway client other than these five pools would not show.

## Logs (Phase 15)

Services log structured JSON to stdout and never write log files (`BuildingBlocks.Observability`). **Grafana Alloy** reads every Compose container's output through the Docker API and ships it to **Loki** (single-binary, filesystem storage, 7-day retention enforced by the compactor); Grafana queries Loki through a provisioned data source. Lines are stored **unparsed** and parsed at query time (`| json`), so no field has to be chosen in advance and no log is lost to a parsing rule. Labels are deliberately few and low-cardinality (`compose_project`, `compose_service`, `container`): a label per correlation id would make the index as big as the logs, so the id is found by filtering the line.

**Following one request.** The structured field is `Properties.CorrelationId`, which LogQL's `json` parser flattens to `Properties_CorrelationId` (the tutorial's `correlation_id` is illustrative). In Grafana *Explore* (Loki data source):

```logql
{compose_project="payment-platform"} |= "<id>" | json | Properties_CorrelationId = "<id>"
```

`|= "<id>"` is the cheap text filter that narrows the search; the `json` filter then keeps only lines whose CorrelationId really is the id. The id comes from the `X-Correlation-Id` response header (or any `CorrelationId` in a service dashboard's log panel).

**Proven, not assumed:** `scripts/verify-log-correlation.sh` sends one correlation id on every call of a full payment journey (register, sign in, open, fund, pay, capture) and runs that single query: it must return lines from **all six services — including Notification and Audit, which only see the request asynchronously through RabbitMQ** — and a made-up id must return nothing. It runs in CI (`compose` workflow). It needs the development logging profile: staging and prod log `Warning` and above for ASP.NET Core, which drops the per-request lines (application logs, including the consumers', are still correlated).

**Trade-off to know about:** Alloy needs the Docker socket to find and read containers. It is mounted read-only, but the Docker API is not a read-only API — anything that can talk to it can start containers — so Alloy is the most privileged container in the stack. Mitigations in place: it shares only the `logging` network, nothing but Grafana can reach Loki, and the isolation checks assert no service can reach Loki or Alloy. A production deployment should prefer a logging driver or the platform's own log collection (no socket in a container at all); this is the price of getting container metadata (`compose_service`) with zero change to the services. Loki also holds sensitive operational data (user ids, amounts in event payloads at Debug), hence the 7-day retention.

## Traces (Phase 15)

Every .NET service exports traces over **OTLP/gRPC** to **Tempo** (`OTEL_EXPORTER_OTLP_ENDPOINT=http://tempo:4317`, set once in the shared Compose anchor; the exporter is wired once in `BuildingBlocks.Observability`). Instrumentation: ASP.NET Core (incoming requests), HttpClient (so Payment's call to Wallet and the gateway's forwarded calls carry the W3C `traceparent` header), and Npgsql (SQL spans). Tempo is single-binary with local storage and 7-day retention (`infra/tempo/tempo-config.yml`); like Prometheus it joins each service's own `to-<service>` network so every service can export to it while still being unable to reach the others, and Grafana reaches it over `dashboards`.

**Health probes and the metrics scrape are not traced** (`IsInfrastructureRequest`, unit-tested including the segment boundary: `/healthcheck` *is* traced, `/health/live` is not). Every container is probed every 15 s; left in, those spans would be most of the traces and bury the real ones. Verified: after the change Tempo holds no span with `url.path =~ /health.*` or `/metrics`, and does hold real `/api/v1/...` requests.

**Grafana wiring (provisioned):** the Tempo data source links a span to the logs of its trace (`tracesToLogsV2` into Loki, filtering on the trace id the services stamp on every log line) and to the service's request rate (`tracesToMetrics`); the Loki data source turns a `TraceId` in a log line into a *View trace* link (`derivedFields`). Metrics, logs and traces therefore link both ways: a spike on a RED panel -> the slow trace -> its log lines.

**Trace context across the message bus.** HTTP propagates `traceparent` by itself, but an event sits in the outbox table and is published later by a background loop, then delivered to a consumer in another process: nothing carries the context across that gap unless it is stored and re-sent. `BuildingBlocks.Messaging.MessagingTelemetry` does it in three steps: (1) when an event is enqueued, the request's `traceparent` is stored on the outbox row (`OutboxMessages.TraceParent`, like the correlation id; a nullable column, so the migration is backward-compatible and a rollback to the previous release is safe); (2) when the dispatcher publishes it, a **producer span** (`publish <EventType>`) is started as a child of that stored context and its own context is sent as the AMQP `traceparent` header; (3) the consumer reads the header and runs the handler inside a **consumer span** (`process <EventType>`), child of the producer span, so the handler's own spans (database calls, further events) belong to the same trace. Span names and attributes follow the OpenTelemetry messaging conventions (`messaging.system`, `messaging.operation`, `messaging.destination.name`, `messaging.rabbitmq.destination.routing_key`, `messaging.message.id`).

**Proven two ways.** A Messaging integration test (real RabbitMQ in a container) shows the stored context arriving in the handler with the same trace id, in a consumer span whose parent is the producer span, whose parent is the stored context — a connected chain, not spans that merely share an id — and that a message with no context starts its own trace instead of inheriting another's. And `scripts/verify-trace.sh` runs on the real stack: it sends the capture request with a trace id it chose, then fetches **that one trace from Tempo by id** and requires spans from the gateway, Payment, Wallet, Notification and Audit, producer spans (`publish PaymentCaptured`, `publish WalletDebited`), consumer spans in both Notification and Audit, **exactly one entry span (the gateway) whose parent is the caller, and no orphans** (every other span's parent is in the trace); an unknown id is not found. It runs in CI. A typical capture produces ~24-34 spans across those five services.

**Sampling:** everything is sampled (`parentbased_always_on`, the exporter default) — right for a stack with one user, wrong for real traffic, where a head-sampling ratio or tail sampling in a collector would be set (`OTEL_TRACES_SAMPLER`). **Asynchronous hops** (RabbitMQ) carry the trace context explicitly — see below.

## Alerting (Phase 15)

Prometheus evaluates the rules in `infra/prometheus/alerts/` and sends what fires to **Alertmanager**, which groups, de-duplicates and routes it (`infra/alertmanager/alertmanager.yml`). The simulation delivers to a **webhook sink** (`infra/alertmanager/webhook_sink.py`, standard library only) that logs each notification as a JSON line (so it lands in Loki) and keeps the recent ones for the verification script to read; a real deployment swaps that receiver for e-mail, chat or paging and nothing upstream changes. Alertmanager's UI is published on `127.0.0.1:39093` in dev only.

| Alert | Fires when | For | Severity |
|---|---|---|---|
| `HighErrorRate` | more than 5% of a service's requests are 5xx over 5 min, **and** it is getting real traffic (> ~3 requests/min) | 2 min | critical |
| `HighLatencyP95` | p95 request latency above the 1 s SLO, with real traffic | 5 min | warning |
| `DatabasePoolNearlyExhausted` | more than 80% of a service's Npgsql pool in use | 5 min | warning |
| `ServiceDown` | a scrape target stops answering (`up == 0`) | 1 min | critical |
| `QueueHasNoConsumers` | a (non-dead-letter) queue has no consumers | 2 min | critical |
| `DeadLetterQueueNotEmpty` | a message is sitting in any dead-letter queue | 1 min | warning |

Two design choices worth knowing. **Traffic floor:** a single failed request on an otherwise idle service is 100% errors; without the floor it would page someone, and an alert that cries wolf gets muted. **Inhibition:** if `ServiceDown` is firing for a job, that job's other warning/critical alerts are suppressed — they are the same fact reported again. Alerts carry static-text annotations that say where to look next (the RED dashboard, then the correlation id in Loki and the trace in Tempo), so they work as a first runbook step until the Phase 17 runbooks exist.

**Proven at two levels, because each catches what the other cannot:**

- `scripts/test-alert-rules.sh` (promtool, **no stack needed, runs in CI**): synthetic metric series go in and every rule must fire with the exact labels and annotations, or stay silent. Each rule has a firing case and a silent case; the error-rate rule also has the idle-service case (one failure, no traffic) and the probes-and-4xx-are-ignored case. Shown able to fail: loosening a threshold makes it exit non-zero.
- `scripts/verify-alerting.sh` (live stack, dev config, ~6–8 minutes because the rules wait before firing): causes two real faults — a message placed in a dead-letter queue, and the Notification service stopped — and follows each through Prometheus (alert FIRING) and Alertmanager to the webhook (a *firing* notification), then removes the fault and requires the *resolved* notification. The service-down fault also fires `QueueHasNoConsumers` for its queue. It also asserts that the three rules nobody faulted stayed silent.

**Not covered:** latency, error-rate and pool-saturation alerts are verified by unit tests on synthetic data, not by faulting the live stack (provoking them live takes sustained load for several minutes). Delivery goes to a webhook, not a person: nothing here proves an e-mail or chat message arrives.

## Operability Model (Phase 13)

One table answers "how do we operate this, and what proves it works?" Every row is a script that can fail.

| Concern | Mechanism | Proof (run it) |
|---|---|---|
| Same topology in every environment | Base `docker-compose.yml` is topology only; `deploy/compose/{dev,staging,prod}.yml` change tag, limits, log level, log rotation, published ports | `scripts/check-environment-parity.sh` |
| Choosing an environment | `COMPOSE_FILE` in `.env` (dev by default) or `-f`; staging/prod refuse to render without `IMAGE_TAG` | `docker compose config --quiet` per environment |
| Start-up order is real | Health checks + `depends_on: condition: service_healthy`; services wait for the `migrate` job (`service_completed_successfully`) | `scripts/smoke-test.sh` from a wiped volume |
| Schema changes are deliberate | One-shot `migrate` job as the database owner; never at service start-up (ADR-0021) | forced failure leaves services down; re-run is idempotent |
| A compromised service is contained | Per-service database roles (no schema changes, own database only; Audit append-only); per-service networks | `scripts/verify-database-roles.sh`, `scripts/verify-network-isolation.sh` |
| Secrets stay out of the repo | `.env` (gitignored) + `.env.example`; Compose refuses to start with a value missing | `docker compose config -q` without `.env` fails |
| A crashed container comes back | `restart: unless-stopped`; an explicit `compose stop` stays stopped | `docker inspect` on the containers; probe container restart |
| One service cannot starve the rest | CPU/memory limits per service (reservations in prod) | `docker stats`, `docker inspect` |
| Images are traceable and safe | Tagged with the git SHA; size budgets; Trivy scan | `scripts/build-images.sh`, `check-image-sizes.sh`, `scan-images.sh` |
| Data can be recovered | `pg_dump` snapshots with exact row counts; restore into a scratch instance | `scripts/restore-verify.sh` (checksums, counts, audit hash chain) |
| Audit history cannot be quietly rewritten | Append-only role, triggers, SHA-256 hash chain, anchors | the restore check fails on a tampered entry even when row counts match |

**Runtime signals available today:** per-service `/health/live`; structured JSON logs to stdout with a correlation id that follows a request across HTTP and the message bus (rotated by the Docker log driver in staging and prod); Prometheus scraping RabbitMQ with a dead-letter-queue alert (`infra/prometheus/alerts/`). Application metrics, traces, dashboards and alerting on the services themselves arrive in Phase 15; runbooks that cite the scripts above arrive in Phase 17.

**What this is not:** there is one real environment, a developer machine. `staging` and `prod` are configuration variants of the same Compose file — a faithful rehearsal of the shape and limits, not separate infrastructure, a load balancer, TLS termination or high availability.

## Container Images (Phase 11)

Every deployable has an image, built by `scripts/build-images.sh` and tagged with the **git commit** (`payment-platform/wallet-service:<sha>`, plus `:local`), so a running container can always be traced to its source and a rollback is "run the previous SHA". A build from uncommitted changes is tagged `-dirty` so it cannot masquerade as a commit.

- **One Dockerfile for all six .NET services** (`deploy/docker/Dockerfile.dotnet`, parameterised by `PROJECT` and `APP_DLL`): they are built and run identically, so a shared file cannot drift between them. The build context is the repository root because services reference the shared `BuildingBlocks` projects (`.dockerignore` keeps the context small and keeps secrets and local settings out).
- **Multi-stage**: SDK image to build, the ASP.NET runtime on Alpine to run — no compiler or build tools in the final image. A separate stage holds only the `.csproj` files so the slow `dotnet restore` layer is reused until a project file or package reference changes, not on every code edit.
- **Non-root**: the process runs as the unprivileged `app` user (uid 1654), listens on 8080, and has `dotnet` as PID 1 so it receives SIGTERM for graceful shutdown. Verified running with a **read-only root filesystem, all capabilities dropped and `no-new-privileges`** — the hardened profile the Compose stack will use.
- **Health**: a Docker `HEALTHCHECK` against `/health/live`; readiness (`/health/ready`, includes the database) is what the Compose start-up ordering will wait on.
- **Size budget**: the ASP.NET runtime base is ~160 MB, so each .NET image is ~180 MB. Budgets are tracked by `scripts/check-image-sizes.sh` (200 MB for services — the base plus headroom; the tutorial's example 150 MB is not reachable without trimmed self-contained publishing, which is unsafe for reflection-heavy EF Core/Serilog/OpenTelemetry).
- **Frontend image** (`deploy/docker/Dockerfile.frontend`): Angular built with `npm ci` (lockfile-exact, `--ignore-scripts`), served by **nginx running as a non-root user (uid 101)** on 8080 from the slim base (no GeoIP/image-filter/njs/XSLT modules the app never uses), ~43 MB. nginx serves the SPA (deep links fall back to `index.html`; content-hashed assets are cached forever, `index.html` never) and **proxies `/api` to the gateway**, so the browser sees one origin — no CORS, no service address in browser code. `GATEWAY_URL` and `GATEWAY_RESOLVER` are configuration (defaults `http://gateway:8080` and Docker's embedded DNS, which exists on user-defined networks such as Compose's, not on the default bridge); the gateway is resolved per request so nginx starts even if it is not up yet. Hardened run needs scratch space owned by the nginx user: `--read-only --tmpfs /tmp:uid=101,gid=101 --tmpfs /var/cache/nginx:uid=101,gid=101 --tmpfs /etc/nginx/conf.d:uid=101,gid=101`.
- **Content-Security-Policy and headers** (`deploy/docker/nginx/security-headers.conf`): `script-src 'self'` (no inline script, no handler attributes, no eval — the Angular production build is configured with `inlineCritical: false` so it emits none), `connect-src 'self'` (the page can only call its own origin, i.e. the gateway), `frame-ancestors 'none'`, plus `nosniff`, `DENY`, `no-referrer`, a restrictive Permissions-Policy and COOP/CORP. This is the main mitigation for the accepted browser-token-storage trade-off (Security-Model §2). Proven by Playwright against the packaged image: a full journey raises no violation, injected scripts and event-handler attributes do not run, and `fetch` to another origin is blocked.
- **Vulnerability scanning** (`scripts/scan-images.sh`, Trivy run from its own container): fails on any fixable CRITICAL/HIGH finding or embedded secret in any image. All seven images currently scan clean. It caught real problems: the first nginx base shipped 68 fixable findings (3 critical), and after moving to a current base the remaining nginx CVEs persisted because the base image *pins* nginx to its build-time version — fixed by `apk add --upgrade nginx`, which the scan then confirmed. Do not loosen the scan to get a build through: update the base or the dependency.
- No HTTPS redirection in the services: TLS terminates at the edge, and in a container there is no HTTPS port to redirect to.

## Network Isolation (Phase 12)

Docker has no per-port rules inside a network: everything attached to one network can reach everything else on it. So isolation here is built by giving each container only the networks it needs, and never a network shared with something it has no business talking to (`docker-compose.yml`, `networks:`):

| Network | Members | What it allows |
|---|---|---|
| `edge` | frontend, gateway | the only path from outside to the API: the frontend's published port, then its `/api` proxy to the gateway |
| `to-identity`, `to-wallet`, `to-payment`, `to-notification`, `to-audit` (`internal`) | the gateway + that one service (`to-wallet` also has Payment) | the gateway reaching a service; Payment reaching Wallet — the one service-to-service call in the system |
| `data-identity`, `data-wallet`, `data-payment`, `data-notification`, `data-audit` | one service + Postgres (+ RabbitMQ for the four that use messaging) | a service reaching its datastores, and no other service |
| `monitoring` | Prometheus, RabbitMQ | what Prometheus scrapes |
| `cache` | Redis | nothing uses Redis yet, so nothing can reach it |

Consequences, each proven by `scripts/verify-network-isolation.sh`: the frontend cannot reach a service or a datastore; the gateway reaches every service but no datastore; Notification and Audit cannot call Wallet (or any other service); only Payment (besides the gateway) can reach Wallet; Identity cannot reach the broker. Only the frontend publishes a port. The infrastructure host ports (Postgres, RabbitMQ, Redis, Prometheus) exist so a service can be run from the IDE and are bound to `127.0.0.1`, so other machines cannot reach them.

The script makes 41 connection attempts from inside the running containers — every "must work" is paired with "must not work" checks on the same targets, so a script that cannot fail cannot pass — and inspects what is published on the host. `scripts/smoke-test.sh` runs it as its last step.

**Known limits** (both worth stating plainly rather than leaving to be discovered):

- **One Postgres instance.** Network isolation cannot stop a service connecting to another service's *database*, because they are all databases on the same server. Separation there is credentials: each service has its own restricted role that can connect only to its own database (see Migrations and Database Roles above; proven by `scripts/verify-database-roles.sh`).
- **Pair networks are bidirectional.** Payment and Wallet share `to-wallet`, so Wallet can open a connection to Payment as well as the reverse. The callee authenticates every call by its JWT, so reachability alone grants nothing.
- **Egress.** The `data-*` networks are not `internal` (the host-published infrastructure ports need that), so a service can still make outbound connections. Phase 13's per-environment overrides are the place to publish those ports only locally and make everything `internal` elsewhere.

## Migrations and Database Roles (Phase 13, ADR-0021)

Schema changes are applied by a **one-shot `migrate` job**, never by a service starting up, and services connect as **restricted per-service roles** that could not apply them anyway.

- **The job** (`deploy/docker/Dockerfile.migrate`, `deploy/docker/migrate/run-migrations.sh`): one EF migration bundle per database-owning service, run in turn as the database **owner**, stopping at the first failure. Re-running is safe (applied migrations are skipped). It sits on its own `data-migrate` network with Postgres and is the only container given the owner credentials (`POSTGRES_USER` / `POSTGRES_PASSWORD`).
- **Ordering:** every database-owning service has `depends_on: migrate: condition: service_completed_successfully`, so none starts against an unmigrated or half-migrated database. Proven by forcing a wrong owner password: the job exited 1, Compose reported `service "migrate" didn't complete successfully`, and the dependent service stayed down.
- **Roles** (`infra/postgres-init/01-create-databases.sh`, created when the Postgres volume is first initialised): `identity_app`, `wallet_app`, `payment_app`, `notification_app` and `audit_writer`. Each can `CONNECT` only to its own database, cannot `CREATE`/`ALTER`/`DROP`/`TRUNCATE`, and gets DML on tables the owner creates later (`ALTER DEFAULT PRIVILEGES`); `audit_writer` is `SELECT`/`INSERT` only. Passwords: `*_DB_PASSWORD` and `AUDIT_WRITER_PASSWORD` in `.env`.
- **Proof:** `scripts/verify-database-roles.sh` attempts what each role must not do (and what it must) and checks from `pg_stat_activity` that each service is connected as its own role and none as the owner. This closes the shared-owner-role gap noted under Network Isolation below.
- **Existing volumes** from before this change have no `*_app` roles: use `docker compose down -v` locally. The migration image is built by `scripts/build-images.sh`, covered by the size budget (400 MB) and the Trivy scan, and in staging/prod is pinned to `IMAGE_TAG` like the services.

```bash
docker compose run --rm migrate      # re-run the migrations by hand (idempotent)
```

## Full-Stack Smoke Test (Phase 12)

```bash
cp .env.example .env
docker compose up -d --build          # builds, migrates (migrate job), then starts everything
scripts/smoke-test.sh
```

On an empty volume the `migrate` job creates the tables and exits before any service starts, so a plain `up` is enough. `smoke-test.sh` asserts: every service healthy; register, sign-in, open account, fund 100, pay 30, capture (replay is idempotent), balance exactly 70; unauthenticated calls and the Wallet debit endpoint are refused at the gateway; Notification sent and Audit recorded the events; nothing in any dead-letter queue; and the network checks above. It was also run against a stopped Notification service to prove it fails when it should.

## Backup and Restore (Phase 13)

An unverified backup is not a backup, so there are two scripts and the second is the point of the first.

```bash
scripts/backup-postgres.sh                      # -> backups/<UTC timestamp>/  (gitignored: it holds real data)
scripts/restore-verify.sh backups/<timestamp>   # restore into a scratch Postgres and prove it
```

**Backup** (`scripts/backup-postgres.sh`) writes, per service database, a `pg_dump --format=custom` file and a `.counts` file (`<table>|<rows>` for every table), plus `SHA256SUMS`. The dump and the counts are taken inside one repeatable-read transaction using an exported snapshot (`pg_dump --snapshot`), so they describe exactly the same instant even while the system is serving traffic and the counts can be compared exactly.

**Restore verification** (`scripts/restore-verify.sh`) never touches the live database. In throwaway containers on a private network with no published ports (removed on exit; `KEEP_SCRATCH=1` keeps them for inspection) it:

1. checks `SHA256SUMS` — a corrupted or truncated file is rejected before it is trusted;
2. restores every dump with `pg_restore --exit-on-error` into a fresh Postgres, after creating the roles the dumps reference;
3. recomputes the row count of every table and requires it to equal the count recorded at backup time;
4. starts the **real Audit service** against the restored audit database, connected as its real runtime role `audit_writer` (so the restored grants are exercised too), and calls `GET /api/v1/audit/verify`: the SHA-256 hash chain must be intact over exactly the number of entries the backup recorded.

Step 4 is deliberately a separate check from step 3: **row counts cannot detect tampering, only loss.** Proven by editing one audit entry's payload in a copy of a backup (as the database owner, with the guard trigger disabled — something the running service cannot do): all five databases' row counts still matched, and the hash-chain check failed at the altered entry (`brokenAtSequence: 4`, "Stored hash does not match the entry's content"). The other two negative cases also fail as they should: a one-byte corruption of a dump fails the checksum, and a wrong count in the manifest fails the count comparison.

Notes and limits:

- **Scope:** logical, point-in-time backups of the five service databases. No WAL archiving, so no point-in-time recovery between backups, and RabbitMQ and Redis state is not backed up (queues hold only in-flight events — the outbox in each database is what makes a lost broker recoverable; Redis holds nothing durable yet).
- **Sensitive:** the dumps contain password hashes and balances. `backups/` is gitignored; copy them somewhere access-controlled. Encryption of backups at rest is not implemented.
- **Roles in the scratch instance:** only `audit_writer` needs a login there; the other runtime roles are created `NOLOGIN` purely so the restored `GRANT`s have somewhere to land.
- **Writes during a backup:** safe (the snapshot is consistent), but a restore verified against a backup taken during heavy traffic still verifies exactly, because counts and dump share the snapshot.
- The Phase 17 runbooks cite `restore-verify.sh` as the proof a backup is usable.

## Rollout Strategy

- **Recreate / rolling restart per service** (`docker compose up -d <service>`) is the deployment mechanism. With a single host there is no zero-downtime guarantee, and none is claimed.
- **Blue/green is not used** — running two full copies of the stack isn't justified at this scale. This is a deliberate simplification, noted here so it's a documented decision rather than a silent gap when Phase 17 refreshes this doc.
- Database migrations (EF Core) run as an explicit step (a one-shot Compose service or CI step, finalized in Phase 14), never inside application startup — a service that crash-loops on startup shouldn't be able to leave a migration half-applied.
- Start-up ordering relies on health checks and `depends_on: condition: service_healthy`; each service's readiness endpoint (Phase 4, `BuildingBlocks.Observability`'s health-check base) includes a real check against its database connection.

## Required Environment Variables & Secrets

Every secret the Compose stack uses lives in a gitignored `.env` at the repo root; the committed `.env.example` lists every variable with a local-development value. A fresh clone runs `cp .env.example .env`. `docker-compose.yml` holds **no** secret: it refers to `${VARIABLE:?message}`, so Compose refuses to start with a clear error if a value is missing rather than running with a blank. The values in `.env.example` are local-dev-only plaintext, per `Security-Model.md` §3 — they protect nothing and none of them is meant to survive past a throwaway local stack; a real environment takes its values from a secret store.

Services receive them as environment variables that override the matching `appsettings.json` keys (`Jwt__SigningKey` → `Jwt:SigningKey`, `ConnectionStrings__WalletDb`, `RabbitMq__Password`, ...). `appsettings.json` keeps the same local values for running a service from the IDE, where Compose is not involved; hostnames and routes (not secrets) stay there.

| Variable | Used by |
|---|---|
| `POSTGRES_USER`, `POSTGRES_PASSWORD` | Postgres; every service's connection string except Audit's |
| `AUDIT_WRITER_PASSWORD` | the `audit_writer` role (created by `infra/postgres-init/`) and Audit's connection string |
| `RABBITMQ_USER`, `RABBITMQ_PASSWORD` | RabbitMQ; Wallet, Payment, Notification and Audit |
| `REDIS_PASSWORD` | Redis |
| `JWT_SIGNING_KEY` | Identity signs with it; the gateway and every service verify with it — must match everywhere |
| `*_HOST_PORT` | host-side published ports (defaults match the table above) |

The init script only runs on a new Postgres volume, so changing `AUDIT_WRITER_PASSWORD` later needs `ALTER ROLE audit_writer PASSWORD '...'` or `docker compose down -v`.

### Postgres

- **Host/port:** `localhost:34567` from the host; `postgres:5432` from inside the Compose network.
- **Users:** `payment_platform` owns every per-service database and runs migrations. `audit_writer` (password `local-dev-audit-writer`, local only) is the Audit Service's *runtime* role: it can only `SELECT` and `INSERT` into `AuditEntries`, so audit history cannot be updated or deleted by the running service. Existing volumes need the role/database created by hand — see the comment in the init script.
- **Password:** `local-dev-payment-platform` (local only).
- **Database-per-service** (per `Microservice-Responsibilities.md`): one shared Postgres instance, a separate database per service. Connection strings live under `ConnectionStrings:<Service>Db` in each service's `appsettings.json`, with the local host/port in the gitignored `appsettings.Development.json`.

### RabbitMQ

- **Host/port:** `localhost:35672` (AMQP), `localhost:35673` (management UI); `rabbitmq:5672` inside the network.
- **User/password:** `payment_platform` / `local-dev-rabbitmq` (local only).
- **Exchange:** `payment-platform.events` (topic). Each consumer queue has a dead-letter exchange `payment-platform.events.dlx` and dead-letter queue `{queue}.dlq`.

### Redis

- **Host/port:** `localhost:36379`; `redis:6379` inside the network.
- **Password:** `local-dev-redis` (local only).
- Standalone (not replicated) — see `Architecture.md`'s Container Diagram; only backs Gateway rate-limit counters as currently scoped.

### Not yet provisioned (later phases)

- **Identity/JWT** — token TTLs (the signing key is `JWT_SIGNING_KEY` in `.env`).
- **Observability** — OTLP exporter endpoint (Tempo); Prometheus is live today, Grafana/Loki/Tempo land in Phase 15.
- **Gateway** — per-service base URLs for YARP routing (Compose service names). Phase 10.

## Rollback

Rollback is redeploying the previous git-SHA-tagged image (`docker compose up -d` with the prior tag). No bespoke tooling. Rehearsed for real in Phase 14 (Day 72) and documented as a runbook in Phase 17 (Day 88).
