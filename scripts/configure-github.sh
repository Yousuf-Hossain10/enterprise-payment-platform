#!/usr/bin/env bash
# Applies the repository settings the CI/CD design depends on, as code, through the GitHub API:
#
#   * branch protection on `main`: a pull request is required; the four CI checks (dotnet, frontend, docker, compose) must
#     pass on an up-to-date branch; conversations resolved; linear history; no force-push; no deletion; applies to admins too
#   * a `production` environment whose required reviewer is you - the manual approval gate the release job waits at
#
# SAFE BY DEFAULT: it only PRINTS what it would send. Nothing changes on GitHub until you pass --apply.
#
#   scripts/configure-github.sh                  # dry run: print the requests
#   scripts/configure-github.sh --apply          # send them (needs the GitHub CLI, logged in as a repo admin: `gh auth login`)
#   REPO=owner/name scripts/configure-github.sh  # default: the repository `origin` points at
#
# Requires the four workflows to have run at least once on GitHub, so the check names exist to be selected - GitHub accepts
# a required check that has never reported, but the first PR then waits for it until it does.
set -euo pipefail
cd "$(dirname "$0")/.."

apply=false
[ "${1:-}" = "--apply" ] && apply=true

repo="${REPO:-$(git remote get-url origin | sed -E 's#(git@github.com:|https://github.com/)##; s#\.git$##')}"
branch="main"
# The job names in .github/workflows/*.yml - the aggregate job of each workflow, which only passes if everything in it did.
checks='["dotnet","frontend","docker","compose"]'

protection=$(cat <<JSON
{
  "required_status_checks": { "strict": true, "contexts": $checks },
  "enforce_admins": true,
  "required_pull_request_reviews": {
    "required_approving_review_count": 0,
    "dismiss_stale_reviews": true,
    "require_code_owner_reviews": false
  },
  "restrictions": null,
  "required_linear_history": true,
  "allow_force_pushes": false,
  "allow_deletions": false,
  "required_conversation_resolution": true
}
JSON
)

echo "repository: $repo"
echo
echo "PUT /repos/$repo/branches/$branch/protection"
echo "$protection"
echo

if ! $apply; then
  cat <<'NOTE'
Dry run - nothing was sent. Review the above, then re-run with --apply.

Why required_approving_review_count is 0: GitHub does not let you approve your own pull request, so requiring 1 approval
on a solo repository locks you out of merging. A pull request is still required (so the CI checks gate the merge and the
PR template's checklist is filled in); raise the count to 1 as soon as there is a second person.
NOTE
  exit 0
fi

command -v gh >/dev/null || { echo "the GitHub CLI (gh) is required for --apply" >&2; exit 2; }
gh auth status >/dev/null 2>&1 || { echo "run 'gh auth login' first" >&2; exit 2; }

echo "$protection" | gh api --method PUT "repos/$repo/branches/$branch/protection" --input - >/dev/null
echo "branch protection applied to $branch"

# The release job's manual approval gate: a GitHub Environment that waits for the required reviewer.
reviewer_id=$(gh api user --jq .id)
cat <<JSON | gh api --method PUT "repos/$repo/environments/production" --input - >/dev/null
{
  "wait_timer": 0,
  "prevent_self_review": false,
  "reviewers": [ { "type": "User", "id": $reviewer_id } ],
  "deployment_branch_policy": { "protected_branches": true, "custom_branch_policies": false }
}
JSON
echo "environment 'production' created: required reviewer = you; deployable only from protected branches"
