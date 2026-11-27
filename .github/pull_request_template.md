## What and why

<!-- One or two sentences: what changes, and the reason. Link the sprint day / ADR if there is one. -->

## Checklist

Enforced by CI (a red check blocks the merge - nothing to tick):

- [ ] **Tests pass** - unit and integration (`dotnet`), frontend unit and end-to-end (`frontend`)
- [ ] **No compiler warnings** (`dotnet` builds with `--warnaserror`)
- [ ] **Docker images build**, fit their size budgets and have no fixable CRITICAL/HIGH vulnerabilities (`docker`)
- [ ] **Compose stack starts healthy and the smoke test passes**, environments still differ only in tag, limits, log level and ports (`compose`)

Judgement calls only a reviewer can make - tick each one or say why it does not apply:

- [ ] **Documentation updated** (docs, ADR, API guidelines, README) where behaviour or design changed
- [ ] **Health endpoints, structured logging, metrics and traces** in place for anything new that runs
- [ ] **No secrets committed** - credentials come from `.env`; `.env.example` has only local-dev values
- [ ] **Environment-specific configuration** lives in `deploy/compose/*.yml` or `.env`, not in code
- [ ] **Failure scenarios handled** - what happens when a dependency is down, slow, or returns garbage?
- [ ] **Schema changes** are backward-compatible with the previous service version (expand/contract) and ship as migrations run by the `migrate` job

## How I verified it

<!-- Commands run and what you saw. "Tests pass" is not enough for a change that moves money or touches the audit trail. -->
