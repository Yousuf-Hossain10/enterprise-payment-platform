# ADR-0015: Tracing Backend — Tempo vs. Jaeger

**Status:** Proposed — drafted by Claude, awaiting review
**Date:** 2026-11-27
**Deciders:** Platform Architect (solo capstone)

## Context

Phase 15 adds distributed tracing so that one payment can be followed across the gateway, Payment, Wallet and — over RabbitMQ — Notification and Audit. The services already export OpenTelemetry traces over OTLP (`BuildingBlocks.Observability`); something must receive, store and serve them. The two realistic open-source choices are **Grafana Tempo** and **Jaeger**. The starter-log question: beyond "Grafana-native", what operational differences matter at this scale?

What the platform already runs and what it needs from a trace store:

- **Grafana, Prometheus and Loki are already in the stack** (Phase 15, Days 73–75), with logs carrying `TraceId` on every line and metrics labelled by service. The value of tracing here is mostly in the *links* between the three signals: a spike on a RED panel → a slow trace → that trace's log lines, and a log line → its trace.
- **One developer, one machine, Docker Compose.** Whatever runs must be cheap to run, easy to reason about, and light on memory (every container has a limit; the stack already has 18 services).
- **Retention is deliberately short** (7 days, like the logs): traces contain request paths and SQL statements.
- **A hard requirement from the Definition of Done:** fetch one trace by id and see the spans of five services, including the asynchronous hops, as one connected tree — and be able to *prove that in a script*, not just by looking at a screen.
- **Not needed here:** a trace store that scales out, multi-tenancy, or long retention.

## Decision

**Use Grafana Tempo, single-binary mode, with local filesystem storage and 7-day retention.**

- `grafana/tempo:2.6.1`, configured in `infra/tempo/tempo-config.yml`: OTLP gRPC (4317) and HTTP (4318) receivers, local block storage on a named volume, compactor retention 168 h.
- Every .NET service exports to it via `OTEL_EXPORTER_OTLP_ENDPOINT=http://tempo:4317`, set once in the shared Compose anchor; the exporter itself is wired once in `BuildingBlocks.Observability`. Nothing in a service's own code knows which backend it is.
- Tempo joins each service's own `to-<service>` network (the hub-and-spoke pattern used for Prometheus and the gateway) so every service can export to it while still being unable to reach the others, and joins the `dashboards` network so Grafana can query it.
- Grafana is provisioned with the Tempo data source linked both ways to the other signals: **trace → logs** (Loki, by trace id), **trace → metrics** (the service's request rate), and a Loki **derived field** that turns `TraceId` in a log line into a *View trace* link.
- Because the transport is standard OTLP, **the backend is replaceable without touching a service**: pointing `OTEL_EXPORTER_OTLP_ENDPOINT` at Jaeger (which accepts OTLP natively) would work with no code change.

## Options Considered

### Option A: Grafana Tempo (single binary)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Low: one container, one small config file, no separate query/UI component — Grafana is the UI |
| Cost | ~60–100 MB RAM at this volume (limit 384 MB); local disk only |
| Scalability | Far beyond need; the same design scales to object storage and microservices mode |
| Learning value | High: TraceQL, trace↔log↔metric correlation, the same stack used in real platforms |

**Pros:**
- Already in the Grafana family used for dashboards and logs, so trace→log and trace→metric links are *configuration* (a few lines of provisioning), not integration work.
- Indexes almost nothing: it stores traces by id and finds by attributes at query time (TraceQL), so storage and RAM stay small and there is no index to size or rebuild. Retrieval *by trace id* — the operation this platform's verification depends on — is its native, fastest path.
- One UI for all three signals; no second web application to secure and expose.
- Speaks OTLP natively on both gRPC and HTTP.

**Cons:**
- Search by arbitrary attributes is weaker and slower than an indexed store: finding "the traces where wallet returned 422 for account X" scans blocks rather than hitting an index (acceptable at this volume; at scale it is mitigated with TraceQL metrics and exemplars, not a bigger index).
- Younger project than Jaeger with a faster-moving API: the provisioned data-source options and the API surface changed across minor versions, and Grafana's own API health check for Tempo is not implemented (verification here goes through Tempo's API and the real UI instead).
- Its UI is Grafana's trace view, which is good but less specialised than Jaeger's (no dependency graph page of its own; the service graph needs the metrics-generator component, which is not enabled).

### Option B: Jaeger (all-in-one, or with a real storage backend)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Low as all-in-one with in-memory storage; moderate once persistent storage (Badger, Elasticsearch/OpenSearch, Cassandra) is added — and in-memory loses every trace on restart |
| Cost | The all-in-one image is a few tens of MB of RAM; a persistent, indexed store (Elasticsearch/OpenSearch) is the expensive part and out of proportion to this stack |
| Scalability | Mature and widely deployed; scales out with a real storage backend |
| Learning value | Moderate: valuable knowledge, but a second UI and a separate correlation story |

**Pros:**
- The most established open-source tracing UI, with strong attribute search, a dependency graph and a compare-traces view.
- Accepts OTLP natively, so it would work with the existing exporter.
- Long production track record.

**Cons:**
- **A second, separate UI** next to Grafana, with no first-class link from a RED panel or a Loki log line into it: the trace↔log↔metric correlation that is the point of the phase would have to be built from custom URLs.
- Its good search comes from an index in a real storage backend; at this scale that is either an operational burden (Elasticsearch/OpenSearch) or no persistence at all (in-memory/Badger single node).
- Another long-lived container to give a network, a volume, limits, health checks and isolation rules.

## Trade-off Analysis

At one developer's scale the differences that matter are not throughput or search speed — both options are far beyond need — but **how many things must be run and joined together to get the three signals correlated**. Jaeger is the better *trace* tool in isolation (richer search, a dependency graph); Tempo is the better *fit for a stack that already has Grafana, Prometheus and Loki*, because the value here is the links between signals and those come for free inside Grafana. Since both accept OTLP, the decision is cheap to reverse: the services never named a backend.

The weaker attribute search is a real cost, accepted because (a) at this volume a scan is instant, (b) the verification this platform depends on retrieves by trace id, and (c) the correlation id (Loki) and trace id (Tempo) are both stamped on every log line, so the usual path into an incident is a log line or a dashboard panel rather than an attribute search over traces.

## Consequences

- One trace per request spans gateway → Payment → Wallet → (RabbitMQ) → Notification and Audit, proven by `scripts/verify-trace.sh` fetching a trace *by id* from Tempo and asserting connectivity (exactly one entry span, no orphans) — an operation that is Tempo's native strength.
- Trace context is carried across the message bus explicitly (outbox row → AMQP `traceparent` header → producer and consumer spans, `BuildingBlocks.Messaging.MessagingTelemetry`); that work is backend-independent and would be needed with Jaeger too.
- Health probes and the metrics scrape are filtered out of tracing (tested) — otherwise probes every 15 s would dominate any trace store.
- **Everything is sampled** (`parentbased_always_on`) — right for one user, wrong for real traffic, where a head-sampling ratio or tail sampling in an OpenTelemetry Collector in front of Tempo would be used. There is no collector in the stack yet; adding one is the natural next step and does not change the services.
- **7-day retention, local volume:** traces are lost if the volume is, and Tempo is not highly available. Acceptable for a simulation; a real deployment uses object storage.
- Search is weaker than Jaeger's; if attribute-heavy trace search becomes the main use, revisit — the OTLP boundary makes that a configuration change plus a data-source swap.

## Action Items

1. [x] Deploy Tempo (single binary, local storage, 7-day retention) — `infra/tempo/tempo-config.yml`, `docker-compose.yml`
2. [x] Wire OTLP export from every service via one shared setting — `OTEL_EXPORTER_OTLP_ENDPOINT` in the Compose anchor
3. [x] Provision the Tempo data source with trace↔log↔metric links — `infra/grafana/provisioning/datasources/datasources.yml`
4. [x] Carry trace context across RabbitMQ — `BuildingBlocks.Messaging/MessagingTelemetry.cs`, `OutboxMessage.TraceParent`
5. [x] Prove one trace spans the whole payment flow — `scripts/verify-trace.sh` (also in CI)
6. [ ] Phase 16: put an OpenTelemetry Collector in front of Tempo and move sampling there (tail sampling: keep errors and slow traces)
7. [ ] If the stack ever needs the service graph, enable Tempo's metrics-generator and remote-write to Prometheus
8. [ ] Review: confirm Option A; flip Status to Accepted
