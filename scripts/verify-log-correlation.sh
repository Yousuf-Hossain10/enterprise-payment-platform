#!/usr/bin/env bash
# Proves one correlation id finds the logs of every service a request touched - including the two that only see it
# ASYNCHRONOUSLY, through the message bus - with a single Loki query.
#
#   docker compose up -d --wait && scripts/verify-log-correlation.sh
#
# How: it picks a fresh correlation id and sends it (X-Correlation-Id) on every call of a full payment journey through the
# only public door: register and sign in (Identity), open account and fund (Wallet), create a payment and capture it
# (Payment -> Wallet over HTTP, then the PaymentCaptured / WalletDebited events -> Notification and Audit over RabbitMQ).
# It then asks Loki, once, for every log line of the project carrying that id, and requires all six services to appear:
#
#   {compose_project="..."} |= "<id>" | json | Properties_CorrelationId = "<id>"
#
# `|= "<id>"` is the cheap text filter that narrows the search; `| json | Properties_CorrelationId = ...` then keeps only
# lines whose parsed CorrelationId field IS the id, so a line that merely mentions it does not count. A made-up id must
# return nothing, or the check would prove nothing.
#
# Needs the development configuration (Information-or-lower logging: the production profile logs Warning and above, which
# drops the per-request lines this relies on) and Grafana reachable on GRAFANA_HOST_PORT; the query goes through Grafana's
# Loki data source. If this ever returns fewer services, correlation propagation has a gap - fix it there, not here.
set -uo pipefail
cd "$(dirname "$0")/.."

env_value() { grep -E "^$1=" .env | head -1 | cut -d= -f2-; }
[ -f .env ] || { echo ".env not found" >&2; exit 2; }

PY=""
for candidate in python3 python py; do
  if command -v "$candidate" >/dev/null 2>&1 && "$candidate" -c 'import sys; sys.exit(0 if sys.version_info[0] == 3 else 1)' >/dev/null 2>&1; then PY="$candidate"; break; fi
done
[ -n "$PY" ] || { echo "python3 is required" >&2; exit 2; }

BASE="http://localhost:$(env_value FRONTEND_HOST_PORT)/api/v1"
GRAFANA="http://127.0.0.1:$(env_value GRAFANA_HOST_PORT)"
GRAFANA_AUTH="admin:$(env_value GRAFANA_ADMIN_PASSWORD)"
PROJECT="${COMPOSE_PROJECT_NAME:-payment-platform}"
JSON='Content-Type: application/json'
CID="corr-$(date +%s)-$RANDOM"
EMAIL="corr-$RANDOM$RANDOM@example.com"
failed=0

ok()   { echo "  ok    $1"; }
fail() { echo "  FAIL  $1"; failed=1; }
field() { sed -E "s/.*\"$1\":\"?([^\",}]+)\"?.*/\1/"; }
call() { curl -s -H "X-Correlation-Id: $CID" "$@"; }

echo "correlation id: $CID"
echo "1. one journey, one correlation id on every request"
call -o /dev/null -H "$JSON" -d "{\"email\":\"$EMAIL\",\"password\":\"a-long-enough-password\"}" "$BASE/auth/register"
token=$(call -H "$JSON" -d "{\"email\":\"$EMAIL\",\"password\":\"a-long-enough-password\"}" "$BASE/auth/login" | field accessToken)
AUTH="Authorization: Bearer $token"
account=$(call -H "$JSON" -H "$AUTH" -d '{"currency":"USD"}' "$BASE/accounts" | field id)
call -o /dev/null -H "$JSON" -H "$AUTH" -H "Idempotency-Key: corr-fund-$CID" -d '{"amount":100}' "$BASE/accounts/$account/fund"
payment=$(call -H "$JSON" -H "$AUTH" -H "Idempotency-Key: corr-pay-$CID" -d "{\"accountId\":\"$account\",\"amount\":30,\"reference\":\"correlation check\"}" "$BASE/payments" | field id)
status=$(call -o /dev/null -w '%{http_code}' -H "$AUTH" -H "Idempotency-Key: corr-capture-$CID" -X POST "$BASE/payments/$payment/capture")
[ "$status" = 200 ] && ok "journey completed (capture returned 200)" || { fail "journey failed (capture returned $status)"; exit 1; }

echo "2. one Loki query for that id"
EXPECTED="gateway identity-service wallet-service payment-service notification-service audit-service"
LOKI_PROXY="$GRAFANA/api/datasources/proxy/uid/loki/loki/api/v1/query"

services_for() { # <correlation id> -> the distinct compose_service values that logged it, space separated
  "$PY" - "$LOKI_PROXY" "$GRAFANA_AUTH" "$PROJECT" "$1" <<'PYEOF'
import base64, json, sys, time, urllib.parse, urllib.request
proxy, auth, project, cid = sys.argv[1:5]
logql = ('sum by (compose_service) (count_over_time({compose_project="%s"} |= "%s" | json | Properties_CorrelationId = "%s" [30m]))'
         % (project, cid, cid))
url = proxy + "?" + urllib.parse.urlencode({"query": logql, "time": str(int(time.time()))})
request = urllib.request.Request(url, headers={"Authorization": "Basic " + base64.b64encode(auth.encode()).decode()})
data = json.load(urllib.request.urlopen(request, timeout=30))
print(" ".join(sorted(r["metric"].get("compose_service", "?") for r in data["data"]["result"])))
PYEOF
}

# Logs travel container -> Alloy -> Loki; allow a little time for the last lines (the asynchronous consumers) to land.
found=""
for _ in $(seq 1 20); do
  found=$(services_for "$CID") || found=""
  missing=""
  for service in $EXPECTED; do case " $found " in *" $service "*) ;; *) missing="$missing $service" ;; esac; done
  [ -z "$missing" ] && break
  sleep 3
done

echo "  services that logged it: ${found:-none}"
for service in $EXPECTED; do
  case " $found " in
    *" $service "*) ok "$service" ;;
    *) fail "$service has no log line carrying the correlation id" ;;
  esac
done

echo "3. the query is specific (an id nothing used must return nothing)"
unknown="corr-never-used-$RANDOM$RANDOM"
other=$(services_for "$unknown") || other="?"
[ -z "$other" ] && ok "a made-up id matches no log line" || fail "a made-up id matched logs from: $other"

echo
if [ "$failed" = 0 ]; then echo "LOG CORRELATION VERIFIED"; else echo "LOG CORRELATION FAILED"; fi
exit $failed
