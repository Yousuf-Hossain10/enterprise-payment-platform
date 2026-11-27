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

## What is not verified yet

The workflows have been linted (`actionlint`) and every command in them has been run locally, but they have **not yet run on GitHub**: the first real run happens when this repository is pushed (the workflows trigger on pushes to `main` as well as pull requests). Known first-run risks, in the order they are most likely to bite: the e2e job uses Playwright's Chromium where development uses the installed Edge; no layer cache is configured, so the Docker-heavy jobs rebuild every image each run; Trivy's vulnerability-database download can be rate-limited on shared runners. Branch protection and the runner are configuration on GitHub's side and cannot be applied or tested from the repository alone.
