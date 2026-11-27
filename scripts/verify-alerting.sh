#!/usr/bin/env bash
# Proves the alert chain end to end on the live stack - rule fires -> Alertmanager -> receiver -> and resolves - by causing two
# real faults and following each one through. A rule that has never been seen to fire is a guess.
#
#   docker compose up -d --wait && scripts/verify-alerting.sh        # takes ~6-8 minutes: the rules wait before firing
#
#   fault 1  a message put into a dead-letter queue          -> DeadLetterQueueNotEmpty (for: 1m)
#   fault 2  the Notification service stopped                -> ServiceDown (for: 1m), and QueueHasNoConsumers for its queue (for: 2m)
#
# For each: Prometheus must report the alert FIRING, the webhook sink must have received a "firing" notification for it, and -
# once the fault is removed - a "resolved" notification must follow. It leaves the stack as it found it (queue empty, service
# running). Needs the development configuration (it uses the RabbitMQ management API on its published port).
#
# The rule LOGIC (thresholds, label sets, not firing on noise) is unit-tested separately without a stack: scripts/test-alert-rules.sh.
set -uo pipefail
cd "$(dirname "$0")/.."

env_value() { grep -E "^$1=" .env | head -1 | cut -d= -f2-; }
[ -f .env ] || { echo ".env not found" >&2; exit 2; }
PY=""
for candidate in python3 python py; do
  if command -v "$candidate" >/dev/null 2>&1 && "$candidate" -c 'import sys; sys.exit(0 if sys.version_info[0] == 3 else 1)' >/dev/null 2>&1; then PY="$candidate"; break; fi
done
[ -n "$PY" ] || { echo "python3 is required" >&2; exit 2; }

PROM="http://127.0.0.1:$(env_value PROMETHEUS_HOST_PORT)"
MGMT="http://127.0.0.1:$(env_value RABBITMQ_UI_HOST_PORT)"
RABBIT_AUTH="$(env_value RABBITMQ_USER):$(env_value RABBITMQ_PASSWORD)"
failed=0
ok()   { echo "  ok    $1"; }
fail() { echo "  FAIL  $1"; failed=1; }

# Prometheus: is this alert firing right now?   firing <alertname> [label=value]
firing() {
  curl -s "$PROM/api/v1/alerts" | "$PY" -c "
import json, sys
name, want = sys.argv[1], dict(a.split('=', 1) for a in sys.argv[2:])
alerts = json.load(sys.stdin)['data']['alerts']
hit = [a for a in alerts if a['labels'].get('alertname') == name and a['state'] == 'firing'
       and all(a['labels'].get(k) == v for k, v in want.items())]
sys.exit(0 if hit else 1)" "$@"
}

# Webhook sink: has a notification with this status been received for this alert?   notified <status> <alertname> [label=value]
notified() {
  docker compose exec -T alertmanager wget -qO- http://webhook-sink:8080/alerts 2>/dev/null | "$PY" -c "
import json, sys
status, name, want = sys.argv[1], sys.argv[2], dict(a.split('=', 1) for a in sys.argv[3:])
received = json.load(sys.stdin)
hit = [r for r in received if r.get('status') == status and r.get('alertname') == name
       and all(r.get(k) == v for k, v in want.items())]
sys.exit(0 if hit else 1)" "$@"
}

wait_for() { # <seconds> <description> <command...>
  local limit="$1" description="$2"; shift 2
  local waited=0
  while [ "$waited" -lt "$limit" ]; do
    if "$@"; then ok "$description (after ~${waited}s)"; return 0; fi
    sleep 5; waited=$((waited + 5))
  done
  fail "$description - not seen within ${limit}s"; return 1
}

echo "starting state"
firing DeadLetterQueueNotEmpty && fail "DeadLetterQueueNotEmpty is already firing - clear it first" || ok "no dead-letter alert firing"
firing ServiceDown && fail "ServiceDown is already firing" || ok "no service-down alert firing"

echo
echo "fault 1: a message in a dead-letter queue"
curl -s -u "$RABBIT_AUTH" -H 'content-type: application/json' -X POST "$MGMT/api/exchanges/%2F/amq.default/publish" \
  -d '{"properties":{},"routing_key":"audit.events.dlq","payload":"alert-chain-verification","payload_encoding":"string"}' | grep -q '"routed":true' \
  && ok "message placed in audit.events.dlq" || { fail "could not place a message in the dead-letter queue"; exit 1; }
wait_for 240 "Prometheus reports DeadLetterQueueNotEmpty FIRING" firing DeadLetterQueueNotEmpty queue=audit.events.dlq
wait_for 120 "the webhook received a FIRING notification for it" notified firing DeadLetterQueueNotEmpty queue=audit.events.dlq
curl -s -u "$RABBIT_AUTH" -X DELETE "$MGMT/api/queues/%2F/audit.events.dlq/contents" -o /dev/null
ok "fault removed (queue purged)"
wait_for 240 "the webhook received a RESOLVED notification" notified resolved DeadLetterQueueNotEmpty queue=audit.events.dlq

echo
echo "fault 2: the Notification service stopped"
docker compose stop notification-service >/dev/null 2>&1 && ok "notification-service stopped" || { fail "could not stop notification-service"; exit 1; }
wait_for 240 "Prometheus reports ServiceDown FIRING for notification-service" firing ServiceDown job=notification-service
wait_for 120 "the webhook received a FIRING ServiceDown notification" notified firing ServiceDown job=notification-service
wait_for 240 "Prometheus reports QueueHasNoConsumers FIRING for notification.events" firing QueueHasNoConsumers queue=notification.events
docker compose start notification-service >/dev/null 2>&1 && ok "fault removed (notification-service started)"
wait_for 240 "the webhook received a RESOLVED ServiceDown notification" notified resolved ServiceDown job=notification-service

echo
echo "the rules that must NOT have fired on this traffic"
for quiet in HighErrorRate HighLatencyP95 DatabasePoolNearlyExhausted; do
  firing "$quiet" && fail "$quiet is firing though nothing it watches was faulted" || ok "$quiet stayed silent"
done

echo
if [ "$failed" = 0 ]; then echo "ALERTING VERIFIED"; else echo "ALERTING VERIFICATION FAILED"; fi
exit $failed
