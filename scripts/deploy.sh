#!/usr/bin/env bash
# Deploys one release of the platform and PROVES it works - and if it does not, puts the previous release back.
#
#   scripts/deploy.sh <tag>              deploy <tag> (an immutable git-SHA image tag, or a release version)
#   scripts/deploy.sh <previous-tag>     that is also how you roll back by hand: redeploy the previous tag
#   scripts/deploy.sh <tag> --no-rollback   leave a failed release in place (to inspect it)
#
# What a deploy is: the prod Compose configuration (docker-compose.yml + deploy/compose/prod.yml) brought up with
# IMAGE_TAG=<tag> and NO building on this machine - the images already exist, either pulled from a registry (set
# IMAGE_PREFIX, e.g. ghcr.io/owner/payment-platform, and the images are pulled) or already in the local image store.
# The migration job runs first as part of `up`; services start only against a migrated database.
#
# What makes it a safe deploy rather than a hopeful one: after `up --wait` (every health check green) it runs the full
# end-to-end smoke test against the new release. Health checks only say a process is up; the smoke test says the platform
# still moves money correctly. A release that is healthy but broken (wrong routing, a bad config) fails the smoke test, and
# the script redeploys the tag that was running before and verifies THAT too.
#
# The last release that passed is recorded in $DEPLOY_STATE_DIR/<project> (default deploy/.state, gitignored), which is what
# "previous" means. A CI runner sets DEPLOY_STATE_DIR outside the workspace so a fresh checkout does not erase it.
#
# Environment (all optional): DEPLOY_PROJECT (default payment-platform-prod), FRONTEND_HOST_PORT (default 4300, so a prod
# rehearsal does not collide with the dev stack on 4200), IMAGE_PREFIX (default payment-platform), DEPLOY_ENV (prod|staging,
# default prod). Secrets come from .env in the repository root, as for every environment.
#
# Rolling back a release that changed the schema: the migration job only moves forward, so a release must be backward-
# compatible with the previous service version (expand/contract) for this rollback to be safe - see docs/CI-CD.md.
set -uo pipefail
cd "$(dirname "$0")/.."

tag="${1:?usage: scripts/deploy.sh <image tag> [--no-rollback]}"
rollback_enabled=true
[ "${2:-}" = "--no-rollback" ] && rollback_enabled=false

env_name="${DEPLOY_ENV:-prod}"
export COMPOSE_PROJECT_NAME="${DEPLOY_PROJECT:-payment-platform-prod}"
export COMPOSE_PATH_SEPARATOR=":"
# Explicit, and overriding whatever COMPOSE_FILE .env holds for development.
export COMPOSE_FILE="docker-compose.yml:deploy/compose/$env_name.yml"
export FRONTEND_HOST_PORT="${FRONTEND_HOST_PORT:-4300}"
export IMAGE_PREFIX="${IMAGE_PREFIX:-payment-platform}"

state_dir="${DEPLOY_STATE_DIR:-deploy/.state}"
state_file="$state_dir/$COMPOSE_PROJECT_NAME"
mkdir -p "$state_dir"
previous="$(cat "$state_file" 2>/dev/null || true)"

up() { # <tag>: bring the stack to this release; non-zero if it cannot become healthy
  export IMAGE_TAG="$1"
  # Pull only when the images come from a registry; a bare local prefix has nothing to pull.
  case "$IMAGE_PREFIX" in */*) docker compose pull --quiet || return 1 ;; esac
  docker compose up -d --no-build --remove-orphans --wait --wait-timeout 300 || return 1
}

verify() { # smoke test against the stack that is up
  bash scripts/smoke-test.sh
}

echo "==> deploying $IMAGE_PREFIX/*:$tag as project $COMPOSE_PROJECT_NAME (previous release: ${previous:-none})"
if up "$tag" && verify; then
  echo "$tag" > "$state_file"
  echo "==> DEPLOYED $tag"
  exit 0
fi

echo "==> release $tag FAILED (did not become healthy, or failed the smoke test)" >&2
if ! $rollback_enabled; then
  echo "==> --no-rollback: leaving $tag in place" >&2
  exit 1
fi
if [ -z "$previous" ] || [ "$previous" = "$tag" ]; then
  echo "==> no different previous release recorded, so there is nothing to roll back to" >&2
  exit 1
fi

echo "==> rolling back to $previous" >&2
if up "$previous" && verify; then
  echo "==> ROLLED BACK to $previous (it passes the smoke test); $tag was NOT deployed" >&2
  exit 1
fi
echo "==> ROLLBACK TO $previous ALSO FAILED - manual intervention required" >&2
exit 2
