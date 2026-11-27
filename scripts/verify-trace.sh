#!/usr/bin/env bash
# Proves ONE trace spans a whole payment: the gateway, Payment, Wallet and - across RabbitMQ - Notification and Audit, as a
# single connected tree of spans.
#
#   docker compose up -d --wait && scripts/verify-trace.sh
#
# How: the capture request (the call that debits the wallet and publishes PaymentCaptured / WalletDebited) is sent with a
# trace id the script chose (a W3C `traceparent` header), so the trace can be fetched from Tempo by id afterwards - no
# searching. It then requires, of that one trace:
#
#   * spans from gateway, payment-service, wallet-service, notification-service and audit-service
#   * producer spans ("publish ...") and consumer spans ("process ...") - the asynchronous hops - including the consumer
#     span in BOTH Notification and Audit
#   * connectivity: every span's parent is itself in the trace, except the single entry span whose parent is the caller
#     (here: the id the script made up). A trace whose spans merely share an id but hang off nothing is not a trace.
#   * the query is specific: an id nothing used is not found.
#
# If a hop is missing, trace context is not crossing it (HTTP carries `traceparent` by itself; across the message bus it is
# stored on the outbox row and sent as an AMQP header - BuildingBlocks.Messaging.MessagingTelemetry).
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
JSON='Content-Type: application/json'
hex() { "$PY" -c "import secrets,sys; print(secrets.token_hex(int(sys.argv[1])))" "$1"; }
TRACE_ID=$(hex 16)
CALLER_SPAN=$(hex 8)
EMAIL="trace-$RANDOM$RANDOM@example.com"
failed=0
ok()   { echo "  ok    $1"; }
fail() { echo "  FAIL  $1"; failed=1; }
field() { sed -E "s/.*\"$1\":\"?([^\",}]+)\"?.*/\1/"; }

echo "trace id: $TRACE_ID"
echo "1. a payment, with the capture request carrying that trace id"
curl -s -o /dev/null -H "$JSON" -d "{\"email\":\"$EMAIL\",\"password\":\"a-long-enough-password\"}" "$BASE/auth/register"
token=$(curl -s -H "$JSON" -d "{\"email\":\"$EMAIL\",\"password\":\"a-long-enough-password\"}" "$BASE/auth/login" | field accessToken)
AUTH="Authorization: Bearer $token"
account=$(curl -s -H "$JSON" -H "$AUTH" -d '{"currency":"USD"}' "$BASE/accounts" | field id)
curl -s -o /dev/null -H "$JSON" -H "$AUTH" -H "Idempotency-Key: trace-fund-$TRACE_ID" -d '{"amount":100}' "$BASE/accounts/$account/fund"
payment=$(curl -s -H "$JSON" -H "$AUTH" -H "Idempotency-Key: trace-pay-$TRACE_ID" -d "{\"accountId\":\"$account\",\"amount\":30,\"reference\":\"trace check\"}" "$BASE/payments" | field id)
status=$(curl -s -o /dev/null -w '%{http_code}' -H "$AUTH" -H "traceparent: 00-$TRACE_ID-$CALLER_SPAN-01" -H "Idempotency-Key: trace-capture-$TRACE_ID" -X POST "$BASE/payments/$payment/capture")
[ "$status" = 200 ] && ok "capture returned 200" || { fail "capture returned $status"; exit 1; }

echo "2. fetch that one trace from Tempo"
fetch_trace() { # <trace id> -> JSON on stdout, empty if not found
  docker compose exec -T grafana wget -qO- --header 'Accept: application/json' "http://tempo:3200/api/traces/$1" 2>/dev/null
}

# Every service exports its spans on its own batch timer (every ~5 s), so they reach Tempo at different moments. Wait until all
# five services and both producer spans are present (or give up after a minute) and only then judge the trace - judging earlier
# would report a slow exporter as a missing hop.
TRACE_JSON=""
for _ in $(seq 1 30); do
  TRACE_JSON=$(fetch_trace "$TRACE_ID" || true)
  complete=true
  for needle in gateway payment-service wallet-service notification-service audit-service "publish PaymentCaptured" "publish WalletDebited"; do
    echo "$TRACE_JSON" | grep -q "$needle" || { complete=false; break; }
  done
  $complete && break
  sleep 2
done
[ -n "$TRACE_JSON" ] && ok "Tempo has the trace" || { fail "Tempo has no trace $TRACE_ID"; exit 1; }

echo "3. what the trace contains"
echo "$TRACE_JSON" | "$PY" -c "
import base64, json, sys
caller = sys.argv[1]

def norm(value):
    # Tempo's JSON may carry ids as hex or as base64 depending on version.
    if value is None or value == '':
        return ''
    if all(c in '0123456789abcdefABCDEF' for c in value) and len(value) in (16, 32):
        return value.lower()
    return base64.b64decode(value).hex()

doc = json.load(sys.stdin)
batches = doc.get('batches') or doc.get('resourceSpans') or []
spans = []
for batch in batches:
    attrs = {a['key']: next(iter(a['value'].values())) for a in batch.get('resource', {}).get('attributes', [])}
    service = attrs.get('service.name', '?')
    for scope in batch.get('scopeSpans') or batch.get('instrumentationLibrarySpans') or []:
        for span in scope.get('spans', []):
            spans.append({'service': service, 'name': span['name'], 'kind': span.get('kind', ''),
                          'id': norm(span['spanId']), 'parent': norm(span.get('parentSpanId'))})

ids = {s['id'] for s in spans}
roots = [s for s in spans if s['parent'] not in ids]
orphans = [s for s in roots if s['parent'] != caller]
services = sorted({s['service'] for s in spans})
failed = False

def check(ok, text):
    global failed
    print(('  ok    ' if ok else '  FAIL  ') + text)
    failed = failed or not ok

print('  %d spans across: %s' % (len(spans), ', '.join(services)))
for needed in ['gateway', 'payment-service', 'wallet-service', 'notification-service', 'audit-service']:
    check(needed in services, f'spans from {needed}')
publish = sorted({s['name'] for s in spans if s['name'].startswith('publish ')})
process = [(s['service'], s['name']) for s in spans if s['name'].startswith('process ')]
check(bool(publish), 'producer spans (the publish side of the bus): ' + ', '.join(publish))
check(any(sv == 'notification-service' for sv, _ in process), 'a consumer span in Notification')
check(any(sv == 'audit-service' for sv, _ in process), 'a consumer span in Audit')
check(len(roots) == 1 and roots[0]['parent'] == caller and roots[0]['service'] == 'gateway',
      'exactly one entry span (the gateway), whose parent is the caller that supplied the trace id')
check(not orphans, 'no orphan spans: every other span has its parent in the trace' +
      ('' if not orphans else ' - orphans: ' + ', '.join(f\"{s['service']}:{s['name']}\" for s in orphans[:5])))
sys.exit(1 if failed else 0)
" "$CALLER_SPAN" || failed=1

echo "4. the lookup is specific"
unknown=$(hex 16)
other=$(fetch_trace "$unknown" || true)
if [ -z "$other" ] || echo "$other" | grep -qiE 'not found|"batches":\[\]|resourceSpans":\[\]'; then ok "a made-up trace id is not found"; else fail "a made-up trace id returned data"; fi

echo
if [ "$failed" = 0 ]; then echo "TRACE VERIFIED"; else echo "TRACE VERIFICATION FAILED"; fi
exit $failed
