#!/usr/bin/env bash
# Checks the Prometheus alert rules without a running stack: syntax and structure (promtool check) and behaviour (promtool test
# rules - synthetic metric series go in, and every rule must fire with the right labels and annotations, or stay silent).
# promtool runs from the Prometheus image, so nothing needs installing.
#
#   scripts/test-alert-rules.sh
#
# Exit status is non-zero if a rule is malformed or a test case fails.
set -euo pipefail
cd "$(dirname "$0")/.."

# Keep Git Bash on Windows from rewriting the container paths below.
export MSYS_NO_PATHCONV=1
IMAGE="prom/prometheus:v2.55.1"

# Mounted at /etc/prometheus so the rule_files paths in prometheus.yml resolve exactly as they do in the real container.
run() { docker run --rm -v "$(pwd -W 2>/dev/null || pwd)/infra/prometheus:/etc/prometheus:ro" --entrypoint promtool "$IMAGE" "$@"; }

echo "==> promtool check config (prometheus.yml and every rule file it loads)"
run check config /etc/prometheus/prometheus.yml
echo
echo "==> promtool test rules (infra/prometheus/tests/alerts.test.yml)"
run test rules /etc/prometheus/tests/alerts.test.yml
