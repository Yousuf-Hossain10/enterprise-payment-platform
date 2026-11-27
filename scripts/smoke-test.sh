#!/usr/bin/env bash
# End-to-end smoke test of the running Compose stack, through the only door a real client has (the frontend's /api
# proxy -> gateway): register -> sign in -> open account -> fund -> pay -> capture, then proof that the asynchronous half
# worked (Notification sent, Audit recorded, nothing dead-lettered) and that the network isolation holds.
#
#   docker compose up -d --build      # the migrate job creates the schema before any service starts
#   scripts/smoke-test.sh
#
# Exits non-zero on the first failed expectation. Leaves its test user and payment behind (they are tagged "smoke").
set -uo pipefail
cd "$(dirname "$0")/.."

BASE="http://localhost:${FRONTEND_HOST_PORT:-4200}/api/v1"
JSON='Content-Type: application/json'
PASSWORD='a-long-enough-password'
EMAIL="smoke-$RANDOM$RANDOM@example.com"
failed=0

pass() { echo "  ok    $1"; }
fail() { echo "  FAIL  $1"; failed=1; }
check() { if [ "$2" = "$3" ]; then pass "$1"; else fail "$1 (expected '$3', got '$2')"; fi; }
sql() { docker compose exec -T postgres psql -U "$(grep -E '^POSTGRES_USER=' .env | cut -d= -f2-)" -d "$1" -tAc "$2" | tr -d '[:space:]'; }
field() { sed -E "s/.*\"$1\":\"?([^\",}]+)\"?.*/\1/"; }

echo "1. every service healthy"
# Every service has a health check, so every one must report healthy (none is exempt).
unhealthy=$(docker compose ps --format '{{.Service}} {{.Health}}' | grep -v -E 'healthy$' || true)
if [ -z "$unhealthy" ]; then pass "all services report healthy"; else fail "not healthy: $unhealthy"; fi
check "frontend serves the app" "$(curl -s -o /dev/null -w '%{http_code}' "http://localhost:${FRONTEND_HOST_PORT:-4200}/")" 200

notifications_before=$(sql notification 'select count(*) from "SentNotifications"')
audit_before=$(sql audit 'select count(*) from "AuditEntries"')

echo "2. the user journey through the gateway"
check "register" "$(curl -s -o /dev/null -w '%{http_code}' -H "$JSON" -d "{\"email\":\"$EMAIL\",\"password\":\"$PASSWORD\"}" "$BASE/auth/register")" 201
token=$(curl -s -H "$JSON" -d "{\"email\":\"$EMAIL\",\"password\":\"$PASSWORD\"}" "$BASE/auth/login" | field accessToken)
[ -n "$token" ] && [ "$token" != "null" ] && pass "sign in returns a token" || { fail "sign in returned no token"; exit 1; }
AUTH="Authorization: Bearer $token"

check "unauthenticated request is rejected at the gateway" "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/accounts")" 401
account=$(curl -s -H "$JSON" -H "$AUTH" -d '{"currency":"USD"}' "$BASE/accounts" | field id)
[ -n "$account" ] && pass "open account" || { fail "open account"; exit 1; }
check "fund 100" "$(curl -s -o /dev/null -w '%{http_code}' -H "$JSON" -H "$AUTH" -H "Idempotency-Key: smoke-fund-$account" -d '{"amount":100}' "$BASE/accounts/$account/fund")" 200
payment=$(curl -s -H "$JSON" -H "$AUTH" -H "Idempotency-Key: smoke-pay-$account" -d "{\"accountId\":\"$account\",\"amount\":30,\"reference\":\"smoke\"}" "$BASE/payments" | field id)
[ -n "$payment" ] && pass "create payment 30" || { fail "create payment"; exit 1; }
check "capture" "$(curl -s -o /dev/null -w '%{http_code}' -H "$AUTH" -H "Idempotency-Key: smoke-capture-$payment" -X POST "$BASE/payments/$payment/capture")" 200
check "capture replay is idempotent" "$(curl -s -o /dev/null -w '%{http_code}' -H "$AUTH" -H "Idempotency-Key: smoke-capture-$payment" -X POST "$BASE/payments/$payment/capture")" 200
check "balance is 70 (debited exactly once)" "$(curl -s -H "$AUTH" "$BASE/accounts/$account" | field balance)" 70.00
check "Wallet debit is not routable from outside" "$(curl -s -o /dev/null -w '%{http_code}' -H "$JSON" -H "$AUTH" -d '{"amount":1}' "$BASE/accounts/$account/debit")" 404

echo "3. the asynchronous half (events -> Notification, Audit)"
wait_for() { # <description> <command that prints a number> <minimum>
  for _ in $(seq 1 30); do
    value=$(eval "$2"); [ "${value:-0}" -ge "$3" ] && { pass "$1 ($value)"; return; }
    sleep 1
  done
  fail "$1 (got ${value:-0}, wanted at least $3 within 30 s)"
}
wait_for "Notification sent for the payment events" "echo \$(( \$(sql notification 'select count(*) from \"SentNotifications\"') - notifications_before ))" 2
wait_for "Audit recorded the events" "echo \$(( \$(sql audit 'select count(*) from \"AuditEntries\"') - audit_before ))" 2
dlq=$(docker compose exec -T rabbitmq rabbitmqctl list_queues name messages --quiet 2>/dev/null | awk '$1 ~ /\.dlq$/ {sum += $2} END {print sum + 0}')
check "nothing in any dead-letter queue" "$dlq" 0

echo "4. network isolation"
bash scripts/verify-network-isolation.sh >/tmp/isolation.txt 2>&1 && pass "$(grep -c '  ok ' /tmp/isolation.txt) isolation checks passed" || { fail "network isolation violated"; grep FAIL /tmp/isolation.txt; }

echo
if [ "$failed" = 0 ]; then echo "SMOKE TEST PASSED"; else echo "SMOKE TEST FAILED"; fi
exit $failed
