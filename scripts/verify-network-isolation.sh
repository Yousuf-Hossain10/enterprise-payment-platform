#!/usr/bin/env bash
# Proves the Compose network design (docker-compose.yml, "networks") by trying connections from inside running
# containers: what a container is meant to reach must work, and everything else must fail. A check that cannot fail
# proves nothing, so every "must work" line is paired with "must NOT work" lines on the same target.
#
#   docker compose up -d
#   scripts/verify-network-isolation.sh
#
# Uses the busybox `nc` already in the Alpine-based images; nothing is installed. Exit status is non-zero if any
# expectation is violated.
set -uo pipefail

failed=0

# reach <from-service> <host> <port>  -> 0 if a TCP connection opens within 3 s
reach() {
  docker compose exec -T "$1" sh -c "nc -z -w 3 $2 $3" >/dev/null 2>&1
}

expect_reachable() {
  if reach "$1" "$2" "$3"; then
    echo "  ok    $1 -> $2:$3 reachable"
  else
    echo "  FAIL  $1 -> $2:$3 should be reachable"; failed=1
  fi
}

expect_blocked() {
  if reach "$1" "$2" "$3"; then
    echo "  FAIL  $1 -> $2:$3 should be BLOCKED"; failed=1
  else
    echo "  ok    $1 -> $2:$3 blocked"
  fi
}

echo "frontend (edge only): may reach the gateway and nothing else"
expect_reachable frontend gateway 8080
for target in "identity-service 8080" "wallet-service 8080" "payment-service 8080" "notification-service 8080" \
              "audit-service 8080" "postgres 5432" "rabbitmq 5672" "redis 6379"; do
  expect_blocked frontend $target
done

echo "gateway (edge + every to-<service> network): may reach the services, never a datastore"
for svc in identity-service wallet-service payment-service notification-service audit-service; do
  expect_reachable gateway "$svc" 8080
done
expect_blocked gateway postgres 5432
expect_blocked gateway rabbitmq 5672
expect_blocked gateway redis 6379

echo "services: reach their datastores; reach no other service except Payment -> Wallet"
# (Payment and Wallet share a pair network and Docker networks are bidirectional, so Wallet -> Payment is not asserted
# blocked: the callee authenticates every call by its JWT instead. See docs/Deployment-Strategy.md.)
expect_reachable identity-service postgres 5432
expect_reachable wallet-service postgres 5432
expect_reachable wallet-service rabbitmq 5672
expect_reachable payment-service wallet-service 8080
expect_blocked identity-service frontend 8080
expect_blocked notification-service wallet-service 8080
expect_blocked audit-service wallet-service 8080
expect_blocked identity-service wallet-service 8080
expect_blocked notification-service audit-service 8080
expect_blocked audit-service identity-service 8080
expect_blocked payment-service identity-service 8080
expect_blocked identity-service rabbitmq 5672   # Identity has no messaging, so no route to the broker
expect_blocked audit-service redis 6379

echo "observability: Prometheus scrapes every service; Grafana reaches only Prometheus"
for svc in identity-service wallet-service payment-service notification-service audit-service gateway; do
  expect_reachable prometheus "$svc" 8080
done
expect_reachable prometheus rabbitmq 15692
expect_blocked prometheus postgres 5432
expect_blocked prometheus frontend 8080
expect_reachable grafana prometheus 9090
expect_blocked grafana postgres 5432
expect_blocked grafana rabbitmq 5672
for svc in identity-service wallet-service payment-service notification-service audit-service gateway; do
  expect_blocked grafana "$svc" 8080
done
expect_blocked frontend prometheus 9090
expect_blocked frontend grafana 3000

echo "logging: Grafana reaches Loki; nothing else does (Alloy, which holds the Docker socket, is checked from the outside)"
expect_reachable grafana loki 3100
for svc in identity-service wallet-service payment-service notification-service audit-service gateway; do
  expect_blocked "$svc" loki 3100
  expect_blocked "$svc" alloy 12345
done
expect_blocked frontend loki 3100
expect_blocked prometheus loki 3100
expect_blocked prometheus alloy 12345

echo "alerting: only Prometheus talks to Alertmanager; nothing else can reach it or the webhook receiver"
expect_reachable prometheus alertmanager 9093
for svc in identity-service wallet-service payment-service notification-service audit-service gateway; do
  expect_blocked "$svc" alertmanager 9093
  expect_blocked "$svc" webhook-sink 8080
done
expect_blocked grafana alertmanager 9093
expect_blocked grafana webhook-sink 8080
expect_blocked frontend alertmanager 9093

echo "host: only the frontend serves traffic; infrastructure ports are loopback-only"
# Output is discarded with a shell redirect, not `curl -o /dev/null`: with MSYS_NO_PATHCONV=1 (needed for docker paths on
# Windows) Git Bash does not translate /dev/null for the native curl.exe, which then exits 23 and fails a healthy check.
if curl -fsS "http://localhost:${FRONTEND_HOST_PORT:-4200}/healthz" >/dev/null; then
  echo "  ok    frontend published on the host"
else
  echo "  FAIL  frontend not reachable on the host"; failed=1
fi
for service in gateway identity-service wallet-service payment-service notification-service audit-service loki alloy tempo webhook-sink; do
  if docker compose ps --format '{{.Ports}}' "$service" | grep -q -- '->'; then
    echo "  FAIL  $service publishes a port to the host"; failed=1
  else
    echo "  ok    $service publishes no host port"
  fi
done
for service in postgres rabbitmq redis prometheus grafana alertmanager; do
  bindings=$(docker compose ps --format '{{.Ports}}' "$service" | tr ',' '\n' | grep -- '->' | sed -E 's/^ +//' || true)
  if echo "$bindings" | grep -vq '^127\.0\.0\.1:' && [ -n "$bindings" ]; then
    echo "  FAIL  $service publishes a port beyond loopback: $bindings"; failed=1
  else
    echo "  ok    $service host ports are loopback-only"
  fi
done

exit $failed
