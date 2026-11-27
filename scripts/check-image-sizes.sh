#!/usr/bin/env bash
# Fails if any image has grown past its budget. Size creep is a slow leak - a dependency added "just for a helper"
# shows up here the day it lands rather than months later.
#
# Budgets (MB) and why:
#   .NET services  200  The ASP.NET runtime on Alpine is itself ~160 MB, so that is the floor; the services add
#                       15-20 MB. 200 leaves ~20 MB of headroom: a real dependency fits, a bloated one does not.
#                       (The tutorial's example "150 MB" is not reachable without trimming/self-contained
#                       publishing, which is unsafe for reflection-heavy EF Core / Serilog / OpenTelemetry.)
#   frontend       100  nginx (unprivileged, Alpine) plus a ~1 MB static bundle.
#   migrate        400  The same ASP.NET runtime (~180 MB) plus five EF migration bundles of ~30 MB each. A one-shot job,
#                       not a running service, so nothing a request can reach; the budget still catches a bundle that
#                       suddenly doubles.
#
#   scripts/check-image-sizes.sh            # checks the :local tag
#   IMAGE_TAG=abc123 scripts/check-image-sizes.sh
set -euo pipefail

PREFIX="${IMAGE_PREFIX:-payment-platform}"
TAG="${IMAGE_TAG:-local}"
DOTNET_BUDGET_MB=200
FRONTEND_BUDGET_MB=100
MIGRATE_BUDGET_MB=400

declare -A BUDGETS=(
  [identity-service]=$DOTNET_BUDGET_MB
  [wallet-service]=$DOTNET_BUDGET_MB
  [payment-service]=$DOTNET_BUDGET_MB
  [notification-service]=$DOTNET_BUDGET_MB
  [audit-service]=$DOTNET_BUDGET_MB
  [gateway]=$DOTNET_BUDGET_MB
  [frontend]=$FRONTEND_BUDGET_MB
  [migrate]=$MIGRATE_BUDGET_MB
)

failed=0
printf '%-24s %10s %10s  %s\n' IMAGE SIZE_MB BUDGET_MB RESULT
for name in identity-service wallet-service payment-service notification-service audit-service gateway frontend migrate; do
  image="$PREFIX/$name:$TAG"
  # `docker images` reports the unpacked on-disk size, which is what the budgets below are expressed in.
  # (`docker image inspect .Size` reports the much smaller COMPRESSED size on newer image stores - the wrong measure.)
  if ! human=$(docker images "$image" --format '{{.Size}}' 2>/dev/null) || [ -z "$human" ]; then
    printf '%-24s %10s %10s  %s
' "$name" - "${BUDGETS[$name]}" "not built (skipped)"
    continue
  fi
  mb=$(awk -v s="$human" 'BEGIN {
    n = s + 0; u = s; gsub(/[0-9.]/, "", u)
    if (u == "GB") n *= 1000; else if (u == "kB" || u == "KB") n /= 1000; else if (u == "B") n /= 1000000
    printf "%d", (n == int(n)) ? n : int(n) + 1
  }')
  if [ "$mb" -le "${BUDGETS[$name]}" ]; then result=ok; else result="OVER BUDGET"; failed=1; fi
  printf '%-24s %10s %10s  %s\n' "$name" "$mb" "${BUDGETS[$name]}" "$result"
done

exit $failed
