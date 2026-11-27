#!/usr/bin/env bash
# Scans every image with Trivy for known vulnerabilities and for secrets baked into the image, and fails if it finds
# any CRITICAL or HIGH finding that has a fix available. Trivy runs from its own container image, so nothing needs
# installing on the machine; its vulnerability database is kept in a named volume so it is downloaded once.
#
#   scripts/scan-images.sh               # scans the :local tag of every image
#   IMAGE_TAG=abc123 scripts/scan-images.sh
#
# --ignore-unfixed: a vulnerability with no available fix cannot be acted on today, so it must not block a build
# (it is still visible in the full report: run Trivy without the flag to see it). The scan is only worth
# anything if it can fail - fix findings by updating the base image or the dependency, not by loosening this.
set -euo pipefail

PREFIX="${IMAGE_PREFIX:-payment-platform}"
TAG="${IMAGE_TAG:-local}"
IMAGES=(identity-service wallet-service payment-service notification-service audit-service gateway frontend migrate)

# Stops Git Bash on Windows from rewriting the docker.sock mount path.
export MSYS_NO_PATHCONV=1

failed=0
for name in "${IMAGES[@]}"; do
  image="$PREFIX/$name:$TAG"
  if ! docker image inspect "$image" >/dev/null 2>&1; then
    echo "==> $image: not built (skipped)"
    continue
  fi

  echo "==> scanning $image"
  if ! docker run --rm \
      -v //var/run/docker.sock:/var/run/docker.sock \
      -v trivy-cache:/root/.cache \
      aquasec/trivy:latest image \
      --scanners vuln,secret \
      --severity CRITICAL,HIGH --ignore-unfixed \
      --exit-code 1 --no-progress --quiet \
      "$image"; then
    echo "!! $image has fixable CRITICAL/HIGH findings or embedded secrets"
    failed=1
  fi
done

exit $failed
