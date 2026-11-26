# ADR-0020: Local Infrastructure — Docker Compose vs. Kubernetes (kind / Docker Desktop)

**Status:** Proposed — drafted by Claude, awaiting review
**Date:** 2026-11-27
**Deciders:** Platform Architect (solo capstone)

## Context

The original plan (Phases 3, 12, 13 and parts of 14–17) ran the platform on a local Kubernetes cluster: `kind`, then Helm-installed Postgres/RabbitMQ/Redis, NGINX Ingress, kube-prometheus-stack and Loki, with Kubernetes manifests, NetworkPolicies, HPAs, Helm charts and a Helm-based deploy job to follow.

What actually happened over the first 42 days:

- `kind` could not be installed in the build sandbox, so Phase 3 was built against **Docker Desktop's built-in Kubernetes** (documented at the time in `docs/Deployment-Strategy.md` as an unplanned deviation).
- The cluster proved fragile: a Docker Desktop restart left a fresh, empty cluster (no `platform` namespace, nothing provisioned), and re-enabling Kubernetes in Docker Desktop was a separate manual step. Bootstrapping meant roughly ten Helm installs (Postgres, RabbitMQ, Redis, ingress, Prometheus stack, Loki), including workarounds for deprecated Bitnami images and a Grafana duplicate-default-datasource conflict.
- Meanwhile every piece of *verification* that mattered — outbox publishing, consumer behavior, dead-lettering, idempotent handling, optimistic-concurrency retries — ran on **Testcontainers**, not on the cluster. The cluster delivered no verification the code didn't already have.
- Phases 12–13 (Days 57–66, ten of the remaining ~54 working days) existed only to produce Kubernetes manifests and Helm charts.

The project is a solo capstone whose learning goals are service design, correctness under concurrency and failure, messaging, security and observability. Operating a Kubernetes cluster is not among the stated goals of the services themselves, and the user concluded it was "too over the top for a pet project."

## Decision

Drop Kubernetes from the whole project and run everything on **Docker Compose**:

- `docker-compose.yml` at the repo root runs Postgres, RabbitMQ, Redis and Prometheus today (`infra/postgres-init/01-create-databases.sh` creates the per-service databases; `infra/prometheus/` holds scrape config and the dead-letter-queue alert rule). Host ports (Postgres `34567`, RabbitMQ `35672`) are unchanged from the K8s port-forwards, so no service configuration changed except the in-cluster hostnames in each `appsettings.json` (now the Compose service names `postgres`, `rabbitmq`, `wallet-service`).
- Phase 12 becomes **Compose Full Stack** (all services + gateway + frontend in one `docker compose up`, health-checked start-up ordering, `.env`-based configuration, restart policies/limits, and `edge` / `backend` / `data` network segmentation replacing NetworkPolicies).
- Phase 13 (Helm) is removed; Days 63–66 are left unallocated. Phase 14's Helm/kubeconform job becomes a Compose validation + smoke-test job, and the prod deploy job becomes an image-release job behind a manual approval gate. mTLS/service mesh (old ADR-0016) is a documented non-goal.
- Deleted: `scripts/bootstrap.*`, `scripts/teardown.*`, `infra/*-values.yaml`, and the skeleton ADRs/journals that only made sense with Kubernetes (ADR-0011 namespace strategy, ADR-0012 K8s secrets, ADR-0013 Helm vs Kustomize, ADR-0016 service mesh; journals for Days 62 and 66). Their numbers are not reused.

## Options Considered

### Option A: Keep Kubernetes (Docker Desktop Kubernetes)
| Dimension | Assessment |
|-----------|------------|
| Complexity | High — cluster lifecycle, Helm chart pinning, ingress, storage classes, image-registry quirks |
| Cost | Heavy on a 16 GB machine; plus ~10 working days of manifest/Helm authoring |
| Scalability | Real orchestration features (HPA, rolling updates) that a single-user local simulation never exercises meaningfully |
| Learning value | High for Kubernetes itself, but tangential to the project's distributed-systems and payments goals |

**Pros:** closest to common production topology; NetworkPolicy, HPA and rollout concepts become hands-on.
**Cons:** demonstrated fragility (cluster reset), large time sink, no extra verification of the services.

### Option B: Docker Compose (chosen)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Low — one file, `up` / `down`, health checks and networks |
| Cost | Light; reclaims the Phase 12–13 time |
| Scalability | Single host; no horizontal scaling or zero-downtime rollouts — and none is claimed |
| Learning value | Still teaches containerization, health-checked start-up ordering, network segmentation, config/secrets handling and CI image release |

**Pros:** survives Docker restarts, trivially reproducible (`docker compose up`), matches how the services are actually tested.
**Cons:** no HPA/PDB/rollout/NetworkPolicy experience; further from typical fintech production topology.

### Option C: Keep `kind` (or k3d) as a lighter local cluster
Rejected: it removes the Docker Desktop coupling but keeps all of the Helm/manifest/ingress overhead that is the real cost.

## Trade-off Analysis

The cluster's value is its production fidelity; its cost is time and fragility. For this project the fidelity was never being *used* — nothing verified against it — while the cost was already visible (a reset cluster blocked live verification and consumed a session). Compose gives up scaling and zero-downtime deployment, but those were claims the single-machine setup could only simulate, and the plan already described staging/prod as "configuration variants, not real infrastructure." Network segmentation recovers the one Kubernetes security control (default-deny reachability) that is worth demonstrating.

## Consequences

- The project can no longer claim Kubernetes/Helm experience; README and spec now say Docker Compose. That is an honest reflection of what is built.
- Zero-downtime rollout, autoscaling and pod-level chaos testing are out of scope; the Phase 17 chaos test becomes "kill the Wallet container under load, restart policy recovers it."
- Production-style deployment remains a documented simulation: images are built and pushed by CI behind an approval gate, but there is no real production target.
- ADR numbering has gaps (0011–0013, 0016) by design.
- Anything later that genuinely needs orchestration would reintroduce it deliberately, with a new ADR.

## Action Items

1. [x] Add `docker-compose.yml`, `infra/postgres-init/`, `infra/prometheus/` and verify Postgres/RabbitMQ/Redis/Prometheus healthy, databases created, alert rule loaded.
2. [x] Update in-service `appsettings.json` hostnames to Compose service names.
3. [x] Rewrite `docs/Deployment-Strategy.md`, `docs/Architecture.md` deployment diagram, Security Model, Roadmap, folder structure, and the Sprint Plan / Tutorial / Developer Instruction / Phase breakdown / Concept guide.
4. [x] Delete the Kubernetes scripts, Helm values and obsolete ADR/journal skeletons.
5. [ ] Phase 11: write Dockerfiles; Phase 12: add services to Compose, `.env.example`, networks, smoke test.
6. [ ] Review this ADR and set Status to Accepted (or amend).
