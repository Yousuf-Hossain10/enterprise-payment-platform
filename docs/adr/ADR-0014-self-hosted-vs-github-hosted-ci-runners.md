# ADR-0014: Self-Hosted vs. GitHub-Hosted CI Runners

**Status:** Proposed — drafted by Claude, awaiting review
**Date:** 2026-11-27
**Deciders:** Platform Architect (solo capstone)

## Context

Phase 14 puts the pull-request checklist into GitHub Actions. Two kinds of job exist and they want different things:

- **Verification jobs** (`dotnet`, `frontend`, `docker`, `compose` — `.github/workflows/`) build, test, scan, and bring the whole stack up in containers. They run on every pull request and push, take 5–30 minutes, and need a clean machine each time so that "passes in CI" cannot depend on what a previous run left behind.
- **The release job** (`.github/workflows/release.yml`, `rollback.yml`) publishes images to GHCR and deploys them. The deployment target in this project is the developer's own machine running Docker Compose, so something on that machine has to execute the deploy.

The question from `ADR-Template-and-Starter-Log.md`: what are you actually gaining from self-hosting for a solo project, versus what it is costing in maintenance? The facts that bear on it:

- GitHub-hosted runners are free for public repositories and have a generous allowance for private ones; they are ephemeral (a fresh VM per job), have Docker, and need no maintenance.
- The verification workloads need Docker (Testcontainers; `docker compose up`) and are timing-sensitive under load — on one shared machine, 4 of ~400 tests failed when all suites ran together and passed alone; each test project now gets its own hosted runner for that reason.
- A self-hosted runner executes workflow code on a machine you own, with access to its Docker daemon — effectively root on the host. On a machine that also holds your own credentials and data, that is a standing risk, and for a public repository a pull request from anyone could try to reach it unless the workflows are written so it cannot.
- The release must run *somewhere that can reach the deployment target*. A hosted runner cannot reach a Docker daemon on a developer laptop without exposing it to the internet.

## Decision

**Use GitHub-hosted runners for everything that verifies code, and a self-hosted runner only for the release and rollback jobs.**

- All four verification workflows run on `ubuntu-latest`. They are the only jobs that run on `pull_request`, so no pull request can ever execute code on the self-hosted machine.
- `release.yml` and `rollback.yml` use `runs-on: [self-hosted, payment-platform]`, trigger only on a version tag or a manual dispatch (never `pull_request`), and run behind the `production` GitHub Environment, which requires a human approval. Before it can start, a hosted `verify-ci` job confirms the tagged commit is on `main` and that all four required checks succeeded on that exact commit.
- Secrets for the deployment (`.env`) live on the runner's machine, outside the repository and outside the workspace (`$HOME/payment-platform.env`), so they are never in a workflow file or an Actions secret; `actions/checkout` runs with `clean: false` so a checkout does not erase them or the deploy state.
- The runner is registered by hand once (the registration token is single-use) and can be switched off between releases; `docs/CI-CD.md` has the steps and the security model.

## Options Considered

### Option A: GitHub-hosted for verification, self-hosted for release only (chosen)
| Dimension | Assessment |
|-----------|------------|
| Complexity | Moderate: two runner types, but the self-hosted one is confined to two small workflows |
| Cost | Hosted minutes (free for a public repository); self-hosted costs the machine you already have |
| Scalability | Hosted jobs scale out freely (a matrix of 10 test projects at once); the release is serial by design |
| Learning value | High: environments and approval gates, runner trust boundaries, registry publishing, rollback |

**Pros:**
- The risky capability (Docker-socket access on your machine) is exercised only by code that has already passed review and CI, on a tag or manual trigger, after a human approval.
- Verification is reproducible: a fresh VM per job, no state leaking between runs.
- The release can actually reach the deployment target, which a hosted runner cannot.
- Matches how the tutorial frames it ("set up the self-hosted runner only once Phases 4–13 exist … don't provision it speculatively").

**Cons:**
- Two kinds of runner to understand and document.
- The self-hosted runner is a machine to look after (updates, disk, being switched on) and a standing — if confined — trust risk.
- The release path cannot be exercised without registering the runner, so it is only partially testable from the repository: the scripts it calls are rehearsed locally (`scripts/rehearse-rollback.sh`), but the workflow itself has not run on GitHub.

### Option B: Everything self-hosted
| Dimension | Assessment |
|-----------|------------|
| Complexity | Lower on paper (one runner type), higher in practice (every job needs isolation you must build) |
| Cost | The machine's CPU, memory and disk; no per-minute cost |
| Scalability | Poor: one machine runs one job at a time unless you run several runners; the timing-sensitive suites would fight each other again |
| Learning value | Moderate |

**Pros:**
- No dependence on hosted-runner availability or minutes; warm caches (images, NuGet, npm) make repeat runs faster.
- One environment to reason about.

**Cons:**
- Pull-request code runs on your machine with Docker-socket access — the exact exposure the decision avoids.
- State accumulates between runs (images, volumes, ports, leftover containers); "works in CI" can come to mean "works on that machine in its current state". Observed even locally: two Compose stacks cannot coexist on a default Docker daemon because each uses 17 networks and the default address pools allow about 31.
- You become responsible for patching and capacity of CI itself.

### Option C: Everything GitHub-hosted, deploy by pulling manually
| Dimension | Assessment |
|-----------|------------|
| Complexity | Lowest |
| Cost | Hosted minutes only |
| Scalability | Good |
| Learning value | Low for the deployment half: no gated deploy, no rollback automation to rehearse |

**Pros:** nothing self-hosted to secure or maintain.

**Cons:** the "release" is a human typing `docker compose pull` — no approval gate, no automatic smoke-test-and-rollback, and nothing in the pipeline demonstrates the Phase 14 definition of done (a release that waits for approval and a rollback executed against a real bad deploy).

## Trade-off Analysis

The decisive question is not "hosted or self-hosted" but **which code is allowed to run on a machine you care about**. Option A answers it with a rule that is simple to state and to check: only the release and rollback workflows target the self-hosted label, and neither can be triggered by a pull request. That rule is what makes a Docker-socket-equivalent-to-root runner acceptable on a developer machine, and `.github/actionlint.yaml` plus review of `runs-on:` lines is enough to hold it.

What self-hosting genuinely buys a solo project is narrow: reachability of the deployment target and, secondarily, warm caches. The caches are not worth the isolation loss for verification — the hosted jobs' slow part is image builds, which a BuildKit cache backend would address without self-hosting. So self-hosting is justified for the release job alone, and for the learning value of running a real approval-gated deploy.

## Consequences

- Branch protection requires the four aggregate checks (`dotnet`, `frontend`, `docker`, `compose`), configured by `scripts/configure-github.sh` (dry run unless `--apply`); the `production` environment's required reviewer is the approval gate. **Both are GitHub-side settings that have not been applied** — they need repository admin and cannot be done from the repository.
- A deploy is not "done" when containers are healthy: `scripts/deploy.sh` runs the end-to-end smoke test against the new release and, on failure, redeploys the previous recorded release and verifies it too. The rehearsal (`scripts/rehearse-rollback.sh`) used a release whose containers were all healthy but whose gateway routing was wrong; the health checks passed it, the smoke test caught it, and the previous release was restored and re-verified. The manual path (`deploy.sh <previous tag>`) was rehearsed as well.
- Releases are pinned by immutable `:<git sha>` tags (and a human-readable `:<version>`), pushed only by the release job; `local` is never pushed. Rollback redeploys images that already exist in the registry and does not require rebuilding old code.
- **Rollback is only as safe as the schema allows**: the migration job only moves forward, so a release must be backward-compatible with the previous service version (expand/contract migrations) for a rollback to be safe. This is stated in `docs/CI-CD.md` and the PR template, and is a discipline, not something the pipeline can verify.
- A self-hosted runner holds real deployment configuration on its machine and needs patching; switching it off between releases is a valid operating mode. For a public repository, "Require approval for all outside collaborators" for fork workflows should be on.
- **Docker address-pool limit:** the Compose stack uses 17 networks (the price of the per-service network isolation in `docker-compose.yml`), and Docker's default pools allow about 31, so the dev stack and a second stack cannot run side by side on one default daemon (hit during the rollback rehearsal). A daemon setting (`default-address-pools`) lifts this; the rehearsal otherwise runs with the dev stack stopped.
- Not verified: the workflows have been linted (`actionlint`) and every script they call has been run locally, but none has run on GitHub; the first real run will be the first push to `main` containing them.

## Action Items

1. [x] Verification workflows on hosted runners — `.github/workflows/{dotnet,frontend,docker,compose}.yml`
2. [x] Release and rollback workflows on the self-hosted label, never on `pull_request` — `.github/workflows/{release,rollback}.yml`
3. [x] Deploy script with smoke-test verification and automatic rollback — `scripts/deploy.sh`; image publishing — `scripts/push-images.sh`
4. [x] Rehearse release, bad deploy, automatic rollback and manual rollback — `scripts/rehearse-rollback.sh`
5. [x] Branch protection and approval environment as code — `scripts/configure-github.sh` (dry run by default)
6. [ ] **You:** register the runner (`docs/CI-CD.md`), create `$HOME/payment-platform.env` on it, run `scripts/configure-github.sh --apply`
7. [ ] Push, and read the first real workflow runs; fix whatever only GitHub can reveal
8. [ ] Phase 16: pin third-party actions to commit SHAs; add a BuildKit cache backend to the image jobs
9. [ ] Review: confirm Option A; flip Status to Accepted
