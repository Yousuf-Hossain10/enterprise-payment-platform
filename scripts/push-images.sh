#!/usr/bin/env bash
# Pushes the images built by scripts/build-images.sh to a registry, under their immutable git-SHA tag and (if VERSION is
# set) their human-readable release version. The `local` tag is never pushed: it names whatever was built last on one
# machine, which is exactly what a registry tag must not mean.
#
#   IMAGE_PREFIX=ghcr.io/owner/payment-platform SHA=0726771ab12c VERSION=v1.4.0 scripts/push-images.sh
#
# SHA defaults to the current commit's short SHA (matching build-images.sh, without the -dirty suffix: a dirty build
# must not be pushed, and this refuses to). The registry login is the caller's job (`docker login`).
set -euo pipefail
cd "$(dirname "$0")/.."

PREFIX="${IMAGE_PREFIX:?IMAGE_PREFIX is required, e.g. ghcr.io/owner/payment-platform}"
SHA="${SHA:-$(git rev-parse --short=12 HEAD)}"
VERSION="${VERSION:-}"
IMAGES=(identity-service wallet-service payment-service notification-service audit-service gateway frontend migrate)

case "$SHA" in *-dirty) echo "refusing to push a -dirty build ($SHA)" >&2; exit 1 ;; esac

# Every image must exist before anything is pushed: a half-published release is worse than none.
for name in "${IMAGES[@]}"; do
  docker image inspect "$PREFIX/$name:$SHA" >/dev/null 2>&1 \
    || { echo "missing image $PREFIX/$name:$SHA - run scripts/build-images.sh with the same IMAGE_PREFIX first" >&2; exit 1; }
done

for name in "${IMAGES[@]}"; do
  echo "==> $PREFIX/$name:$SHA"
  docker push --quiet "$PREFIX/$name:$SHA" >/dev/null
  if [ -n "$VERSION" ]; then
    docker tag "$PREFIX/$name:$SHA" "$PREFIX/$name:$VERSION"
    docker push --quiet "$PREFIX/$name:$VERSION" >/dev/null
  fi
done
echo "pushed ${#IMAGES[@]} images as :$SHA${VERSION:+ and :$VERSION}"
