#!/usr/bin/env bash
# Rehearses the release and rollback path end to end, locally, against a REAL bad deploy - so that the first time rollback
# is needed is not the first time it is run.
#
# It stands up a throwaway registry on localhost:5000 and a throwaway prod-configuration stack (project
# payment-platform-rehearsal, frontend on port 4301), then:
#
#   1. releases A: builds the images, pushes them to the registry, deploys by pulling them -> must pass the smoke test
#   2. releases B, a BAD release: every container is healthy, but the gateway routes the wallet to a host that does not
#      exist, so every account request fails. Health checks cannot see this; the smoke test can.
#      deploy.sh must detect it, put A back, and verify A again -> exit 1, A running
#   3. the manual path: deploys B with --no-rollback (leaving the broken release up), then redeploys A by hand with
#      `deploy.sh <A>` - which is the documented rollback procedure - and verifies it
#
# Everything is removed afterwards (also on failure). Takes several minutes; needs Docker and the repository's .env.
#
#   bash scripts/rehearse-rollback.sh
set -uo pipefail
cd "$(dirname "$0")/.."

[ -f .env ] || { echo ".env not found - copy .env.example to .env" >&2; exit 2; }
if [ -n "$(git status --porcelain -- src deploy global.json)" ]; then
  echo "the working tree has uncommitted changes under src/ or deploy/ - the build would be tagged -dirty and refuse to push" >&2
  exit 2
fi
export MSYS_NO_PATHCONV=1

registry_port=5000
export IMAGE_PREFIX="localhost:$registry_port/payment-platform"
export DEPLOY_PROJECT="payment-platform-rehearsal"
export FRONTEND_HOST_PORT=4301
export DEPLOY_STATE_DIR
DEPLOY_STATE_DIR="$(mktemp -d)"
# The smoke test signs in a few times a minute across these deploys; the stack's real limit (5/min) is for people.
export LOGIN_RATE_LIMIT_PER_MINUTE=100000

failed=0
ok()   { echo "  ok    $1"; }
fail() { echo "  FAIL  $1"; failed=1; }

cleanup() {
  echo "==> cleaning up"
  COMPOSE_PROJECT_NAME="$DEPLOY_PROJECT" COMPOSE_FILE="docker-compose.yml:deploy/compose/prod.yml" COMPOSE_PATH_SEPARATOR=":" \
    IMAGE_TAG=cleanup docker compose down -v --remove-orphans >/dev/null 2>&1
  docker rm -f pp-rehearsal-registry >/dev/null 2>&1
  rm -rf "$DEPLOY_STATE_DIR"
}
trap cleanup EXIT

running_tag() { # the image tag the gateway container is actually running
  docker inspect -f '{{.Config.Image}}' "$(COMPOSE_PROJECT_NAME="$DEPLOY_PROJECT" docker ps -q --filter "label=com.docker.compose.project=$DEPLOY_PROJECT" --filter "label=com.docker.compose.service=gateway")" 2>/dev/null | sed 's/.*://'
}

echo "==> a throwaway registry"
docker rm -f pp-rehearsal-registry >/dev/null 2>&1
docker run -d --name pp-rehearsal-registry -p "$registry_port:5000" registry:2 >/dev/null || { echo "could not start a registry on port $registry_port" >&2; exit 2; }

echo "==> release A (good)"
bash scripts/build-images.sh >/tmp/rehearse-build.txt 2>&1 || { tail -5 /tmp/rehearse-build.txt; exit 2; }
sha_a="$(git rev-parse --short=12 HEAD)"
SHA="$sha_a" VERSION=v0.1.0 bash scripts/push-images.sh >/dev/null || exit 2
bash scripts/deploy.sh "$sha_a" >/tmp/rehearse-a.txt 2>&1
rc=$?
if [ $rc -eq 0 ] && [ "$(running_tag)" = "$sha_a" ]; then ok "A ($sha_a) deployed and passed the smoke test"; else fail "A should deploy cleanly (exit $rc)"; tail -15 /tmp/rehearse-a.txt; exit 1; fi

echo "==> release B (bad: healthy containers, broken routing)"
bad=bad-release
for name in identity-service wallet-service payment-service notification-service audit-service frontend migrate; do
  docker tag "$IMAGE_PREFIX/$name:$sha_a" "$IMAGE_PREFIX/$name:$bad"
done
docker build -q -t "$IMAGE_PREFIX/gateway:$bad" - >/dev/null <<EOF
FROM $IMAGE_PREFIX/gateway:$sha_a
ENV ReverseProxy__Clusters__wallet__Destinations__primary__Address=http://nowhere.invalid:8080
EOF
for name in identity-service wallet-service payment-service notification-service audit-service gateway frontend migrate; do
  docker push --quiet "$IMAGE_PREFIX/$name:$bad" >/dev/null
done
ok "B ($bad) published"

bash scripts/deploy.sh "$bad" >/tmp/rehearse-b.txt 2>&1
rc=$?
grep -E "^==>" /tmp/rehearse-b.txt | sed 's/^/        /'
[ $rc -eq 1 ] && ok "deploying B failed overall (exit 1)" || fail "deploying B should exit 1, got $rc"
grep -q "release $bad FAILED" /tmp/rehearse-b.txt && ok "B was detected as bad (the smoke test failed, not just the health checks)" || fail "B was not detected as bad"
grep -q "ROLLED BACK to $sha_a" /tmp/rehearse-b.txt && ok "the previous release was restored and itself passed the smoke test" || fail "no verified rollback to A"
[ "$(running_tag)" = "$sha_a" ] && ok "the gateway is running A again" || fail "the gateway is running '$(running_tag)', expected $sha_a"
[ "$(cat "$DEPLOY_STATE_DIR/$DEPLOY_PROJECT")" = "$sha_a" ] && ok "A is still the recorded good release" || fail "recorded release is not A"

echo "==> the manual procedure: leave B broken in place, then redeploy A by hand"
bash scripts/deploy.sh "$bad" --no-rollback >/tmp/rehearse-b2.txt 2>&1
[ "$(running_tag)" = "$bad" ] && ok "B is deployed and broken (--no-rollback left it up)" || fail "B should be running, got '$(running_tag)'"
bash scripts/deploy.sh "$sha_a" >/tmp/rehearse-a2.txt 2>&1
rc=$?
[ $rc -eq 0 ] && [ "$(running_tag)" = "$sha_a" ] && ok "deploy.sh <previous tag> restored A and it passes the smoke test" || { fail "manual rollback failed (exit $rc)"; tail -10 /tmp/rehearse-a2.txt; }

echo
if [ "$failed" = 0 ]; then echo "ROLLBACK REHEARSAL PASSED"; else echo "ROLLBACK REHEARSAL FAILED"; fi
exit $failed
