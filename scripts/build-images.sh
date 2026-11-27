#!/usr/bin/env bash
# Builds a container image for every deployable, tagged with the git commit (so a running container can always be
# traced to the exact source it came from and a rollback is "run the previous SHA") and with `local` for convenience.
#
#   scripts/build-images.sh            # all images
#   scripts/build-images.sh wallet     # only images whose name contains "wallet"
#   VERSION=v1.4.0 scripts/build-images.sh    # additionally tag every image with a human-readable release version
#   IMAGE_PREFIX=ghcr.io/owner/payment-platform scripts/build-images.sh   # name the images for a registry
#
# Run from anywhere; the build context is always the repository root.
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$ROOT"

SHA="$(git rev-parse --short=12 HEAD)"
# A build from uncommitted changes must not masquerade as a clean commit.
if [ -n "$(git status --porcelain -- src deploy global.json)" ]; then
  SHA="${SHA}-dirty"
fi

REGISTRY="${IMAGE_PREFIX:-payment-platform}"
VERSION="${VERSION:-}"
FILTER="${1:-}"

# name | project | assembly
SERVICES=(
  "identity-service|src/Services/Identity/Identity.Api/Identity.Api.csproj|Identity.Api.dll"
  "wallet-service|src/Services/Wallet/Wallet.Api/Wallet.Api.csproj|Wallet.Api.dll"
  "payment-service|src/Services/Payment/Payment.Api/Payment.Api.csproj|Payment.Api.dll"
  "notification-service|src/Services/Notification/Notification.Api/Notification.Api.csproj|Notification.Api.dll"
  "audit-service|src/Services/Audit/Audit.Api/Audit.Api.csproj|Audit.Api.dll"
  "gateway|src/Gateway/Gateway.Api/Gateway.Api.csproj|Gateway.Api.dll"
)

built=()
for entry in "${SERVICES[@]}"; do
  IFS='|' read -r name project dll <<<"$entry"
  [[ -n "$FILTER" && "$name" != *"$FILTER"* ]] && continue

  echo "==> $REGISTRY/$name:$SHA"
  docker build -f deploy/docker/Dockerfile.dotnet \
    --build-arg "PROJECT=$project" --build-arg "APP_DLL=$dll" --build-arg "GIT_SHA=$SHA" \
    -t "$REGISTRY/$name:$SHA" -t "$REGISTRY/$name:local" ${VERSION:+-t "$REGISTRY/$name:$VERSION"} .
  built+=("$name")
done

if [[ -z "$FILTER" || "migrate" == *"$FILTER"* ]]; then
  echo "==> $REGISTRY/migrate:$SHA"
  docker build -f deploy/docker/Dockerfile.migrate --build-arg "GIT_SHA=$SHA" \
    -t "$REGISTRY/migrate:$SHA" -t "$REGISTRY/migrate:local" ${VERSION:+-t "$REGISTRY/migrate:$VERSION"} .
  built+=("migrate")
fi

if [[ -z "$FILTER" || "frontend" == *"$FILTER"* ]] && [ -f deploy/docker/Dockerfile.frontend ]; then
  echo "==> $REGISTRY/frontend:$SHA"
  docker build -f deploy/docker/Dockerfile.frontend --build-arg "GIT_SHA=$SHA" \
    -t "$REGISTRY/frontend:$SHA" -t "$REGISTRY/frontend:local" ${VERSION:+-t "$REGISTRY/frontend:$VERSION"} .
  built+=("frontend")
fi

echo "==> built: ${built[*]:-none} (tag: $SHA${VERSION:+, $VERSION})"
# The SHA, for scripts that need to refer to what was just built.
if [ -n "${GITHUB_OUTPUT:-}" ]; then echo "sha=$SHA" >> "$GITHUB_OUTPUT"; fi
