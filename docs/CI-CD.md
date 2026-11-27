# CI/CD

GitHub Actions enforces the pull-request checklist so it does not depend on remembering it. Every workflow runs the **same scripts a developer runs locally**, so "passes on my machine" and "passes in CI" are the same claim.

## The pipeline

| Workflow | Required check | What it proves | Run it locally |
|---|---|---|---|
| `.github/workflows/dotnet.yml` | `dotnet` | A clean compile with **warnings as errors**; every test project passes, each on its own runner (the Testcontainers suites are timing-sensitive under shared load) | `dotnet build PaymentPlatform.sln --no-incremental --warnaserror` then `dotnet test <project>` |
| `.github/workflows/frontend.yml` | `frontend` | Angular unit tests, production build within its size budgets, and the whole Playwright suite against the **real, fully containerised stack** with the packaged nginx image and its CSP | `npx ng test --watch=false`, `npm run build`, then `E2E_EXTERNAL_STACK=1 npx playwright test` against a running stack (`src/Frontend/payment-platform-ui/README.md`) |
| `.github/workflows/docker.yml` | `docker` | All 8 images build, fit their size budgets, and Trivy finds no fixable CRITICAL/HIGH vulnerability or embedded secret. Also runs **weekly** — a CVE can appear in a base image with no code change | `bash scripts/build-images.sh && bash scripts/check-image-sizes.sh && bash scripts/scan-images.sh` |
| `.github/workflows/compose.yml` | `compose` | Every environment renders; a missing `.env` or image tag is refused; environments differ only in tag, limits, log level and ports; a clean `docker compose up` produces a working stack; the smoke test, database privilege model, and a backup restored into a scratch instance (row counts + audit hash chain) all pass | `bash scripts/check-environment-parity.sh`, `docker compose up -d --build --wait`, `bash scripts/smoke-test.sh`, `bash scripts/verify-database-roles.sh`, `bash scripts/backup-postgres.sh && bash scripts/restore-verify.sh <dir>` |

Each workflow ends in a single aggregate job named after the workflow (`dotnet`, `frontend`, `docker`, `compose`) that runs `if: always()` and fails unless everything upstream succeeded. **Those four are the status checks branch protection requires** — a skipped or cancelled job cannot be mistaken for a pass, and matrix job names can change without touching the protection rule.

Conventions across the workflows: least-privilege `permissions: contents: read`; superseded runs on the same ref are cancelled; actions are pinned to a major version; artifacts (test results, Playwright report and traces, container logs on failure) are kept 14 days.

## Branch protection and the approval gate

Configured by `scripts/configure-github.sh` — a dry run unless you pass `--apply`, so you can read the exact requests first:

- **`main` requires a pull request** and the four checks above, on a branch that is up to date with `main`; conversations resolved; linear history; no force-push; no deletion; **applies to administrators too**.
- **Approvals required: 0.** GitHub will not let you approve your own pull request, so requiring one on a solo repository blocks every merge. The PR is still mandatory — it is what makes the checks gate the merge and the `.github/pull_request_template.md` checklist get filled in. Raise this to 1 when there is a second person.
- **`production` environment** with you as the required reviewer, deployable only from protected branches — the manual approval the release job waits at. Self-review is allowed (it is a solo project); the point is a deliberate pause, not a second pair of eyes.

**Consequence for how work lands:** once protection is applied, direct pushes to `main` are rejected. Changes go through a branch and a pull request (the project rule "commit straight to `main`" ended with Phase 13 for exactly this reason).

## Self-hosted runner (the release job)

The PR workflows run on GitHub-hosted runners. Only the **release job** (Day 72) runs on a self-hosted runner labelled `payment-platform`, because it deploys to this machine's Docker. Register it once Phases 4–13 exist to build and test — they do:

1. Repository → **Settings → Actions → Runners → New self-hosted runner**. Choose **Linux x64** and follow the download and `./config.sh --url … --token …` commands GitHub shows (the token is single-use and expires within the hour, so it cannot be scripted ahead of time). When asked for labels, add `payment-platform`.
2. Prefer a **Linux environment with Docker**: WSL 2 (Ubuntu) with Docker Desktop's WSL integration, or a small VM. The workflows use `bash` and Docker; a Windows-native runner would need every step rewritten.
3. Install it as a service (`sudo ./svc.sh install && sudo ./svc.sh start`) so it survives a reboot; check **Settings → Actions → Runners** shows it **Idle** with the `payment-platform` label.

**Security — read before registering.** A self-hosted runner executes workflow code on your machine with access to its Docker socket, which is effectively root on the host. Therefore:

- Pull-request workflows **must never** target it (`runs-on: [self-hosted, …]` appears only in the release workflow, which triggers on `main` and a manual approval — never on `pull_request`). Anyone who can open a PR could otherwise run code on your machine. For a public repository also set **Settings → Actions → General → Fork pull request workflows → Require approval for all outside collaborators**.
- Use a machine or VM that holds nothing you would mind losing, and never register the runner on the same account/session that holds your other credentials.
- The runner is only needed while a release is running; stopping the service is a valid "off switch".

## Release and rollback

Releases are separate from the pull-request pipeline: `release.yml` and `rollback.yml` never run on `pull_request`, and they are the only workflows that use the self-hosted runner.

**Releasing** (push a tag — `git tag v1.4.0 && git push origin v1.4.0` — or run the workflow by hand with a version):

1. `verify-ci` (hosted): the tagged commit must be reachable from `main` **and** all four CI checks must have succeeded on that exact commit. A commit that never went green cannot be released.
2. `release` (self-hosted, environment `production`): **waits for the required reviewer to approve.** Then `scripts/build-images.sh` builds all 8 images, `scripts/push-images.sh` pushes them to GHCR as `:<git sha>` (immutable) and `:<version>` (readable; `local` is never pushed), and `scripts/deploy.sh <sha>` deploys the immutable tag with the prod configuration (`docker-compose.yml` + `deploy/compose/prod.yml`, no building on the host).
3. `deploy.sh` does not trust health checks alone: after `up --wait` it runs the full end-to-end smoke test against the new release. **If that fails it redeploys the previously recorded release and verifies that one too**, then exits non-zero so the job is red. The last release that passed is recorded in `$DEPLOY_STATE_DIR` (outside the workspace, so a fresh checkout does not erase it).

The runner needs its deployment configuration on its own disk, never in a workflow: `$HOME/payment-platform.env` (a copy of `.env.example` with real values). The deployment runs as Compose project `payment-platform-prod` with the frontend on port `4300`, so it does not collide with a development stack on `4200`.

**Rolling back by hand:** run the **rollback** workflow with a previously released version (`v1.3.0`). It checks out that release's own Compose files (topology can change between releases), pulls that release's images from GHCR — it does not rebuild old code — behind the same approval gate, and redeploys with `--no-rollback` (if the earlier release fails too there is nothing older to fall back to, so it stays put for inspection and fails loudly). On a machine, the same thing is `scripts/deploy.sh <previous tag>`.

**Rollback and the database.** The migration job only moves forward. A rollback is safe only if the release being left was **backward-compatible with the one being restored**: add columns/tables first and ship code that tolerates both shapes (expand), only later remove the old shape (contract). A migration that drops or renames something a previous version still reads makes a rollback break the very service it restores. The pipeline cannot verify this; the PR template asks the question.

**Rehearsed, not just written.** `scripts/rehearse-rollback.sh` stands up a throwaway registry and a throwaway prod stack and runs the whole path against a *real* bad release: release A deploys and passes; release B has every container healthy but the gateway routing the wallet to a host that does not exist, so every account request fails — the health checks pass it, the smoke test catches it, `deploy.sh` restores A and verifies A again; then B is deployed with `--no-rollback` (left broken on purpose) and A is restored by hand with `deploy.sh <A>`. Result: **ROLLBACK REHEARSAL PASSED**. What this does *not* cover: the GitHub side (the approval click, the self-hosted runner, GHCR authentication) — those need the runner registered and cannot be exercised from the repository.

**Docker address pools.** The stack uses 14 Docker networks (per-service isolation) and Docker's default address pools allow about 31, so two stacks cannot run side by side on one default daemon — the rehearsal stops the development stack first, and the release job on a runner that also hosts a development stack would hit the same error ("all predefined address pools have been fully subnetted"). Fix it once on the daemon (`"default-address-pools": [{"base": "10.200.0.0/16", "size": 24}]` in Docker's engine settings) or keep the runner's Docker separate.

## What is not verified yet

The workflows have been linted (`actionlint`) and every command and script in them has been run locally (the release path through `scripts/rehearse-rollback.sh`), but they have **not yet run on GitHub**: the first real run happens when this repository is pushed (the workflows trigger on pushes to `main` as well as pull requests). Known first-run risks, in the order they are most likely to bite: the e2e job uses Playwright's Chromium where development uses the installed Edge; no layer cache is configured, so the Docker-heavy jobs rebuild every image each run; Trivy's vulnerability-database download can be rate-limited on shared runners. Branch protection and the runner are configuration on GitHub's side and cannot be applied or tested from the repository alone.
