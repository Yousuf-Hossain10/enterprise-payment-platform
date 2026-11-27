#!/usr/bin/env bash
# Restores a backup (scripts/backup-postgres.sh) into a SCRATCH Postgres - never the live one - and proves it worked.
# An unverified backup is not a backup. Checks, in order:
#
#   1. checksums     the files are the ones that were written (SHA256SUMS)
#   2. restore       every dump loads with pg_restore, stopping at the first error
#   3. row counts    every table in every database has exactly the row count recorded at backup time
#   4. audit chain   the real Audit service is started against the restored database as its real runtime role
#                    (audit_writer) and its GET /api/v1/audit/verify must report the SHA-256 hash chain intact, over
#                    exactly the number of entries the backup recorded. This also proves the restored grants work.
#
#   scripts/restore-verify.sh backups/20261127T132056Z
#
# Everything runs in throwaway containers on a private network with no published ports, removed on exit (success or
# failure). The live stack is not touched and does not need to be running, except that the audit-service image
# (payment-platform/audit-service:${IMAGE_TAG:-local}) must exist - build it with `docker compose build audit-service`.
# Exit status is non-zero if any check fails.
set -uo pipefail
cd "$(dirname "$0")/.."

backup="${1:?usage: scripts/restore-verify.sh <backup directory>}"
[ -d "$backup" ] || { echo "no such backup directory: $backup" >&2; exit 2; }
backup=$(cd "$backup" && pwd)
[ -f .env ] || { echo ".env not found - copy .env.example to .env" >&2; exit 2; }

env_value() { grep -E "^$1=" .env | head -1 | cut -d= -f2-; }
owner=$(env_value POSTGRES_USER)
owner_password=$(env_value POSTGRES_PASSWORD)
audit_writer_password=$(env_value AUDIT_WRITER_PASSWORD)
rabbit_user=$(env_value RABBITMQ_USER)
rabbit_password=$(env_value RABBITMQ_PASSWORD)
jwt_key=$(env_value JWT_SIGNING_KEY)
image_tag="${IMAGE_TAG:-local}"

DATABASES=(identity wallet payment notification audit)
RUNTIME_ROLES=(identity_app wallet_app payment_app notification_app)

export MSYS_NO_PATHCONV=1   # keep Git Bash on Windows from rewriting container paths
suffix="$$"
network="pp-restore-$suffix"
pg="pp-restore-pg-$suffix"
mq="pp-restore-mq-$suffix"
audit="pp-restore-audit-$suffix"
failed=0

cleanup() { docker rm -f "$audit" "$mq" "$pg" >/dev/null 2>&1; docker network rm "$network" >/dev/null 2>&1; }
# KEEP_SCRATCH=1 leaves the scratch containers in place (to poke at the restored data); remove them with `docker rm -f` afterwards.
[ "${KEEP_SCRATCH:-0}" = 1 ] || trap cleanup EXIT

ok()   { echo "  ok    $1"; }
fail() { echo "  FAIL  $1"; failed=1; }

echo "1. checksums ($backup)"
if ( cd "$backup" && sha256sum --quiet -c SHA256SUMS ); then ok "all files match SHA256SUMS"; else fail "checksum mismatch - the backup is corrupt or incomplete"; exit 1; fi

echo "2. restore into a scratch Postgres"
docker network create "$network" >/dev/null
docker run -d --name "$pg" --network "$network" \
  -e POSTGRES_USER="$owner" -e POSTGRES_PASSWORD="$owner_password" -e POSTGRES_DB=postgres \
  postgres:16-alpine >/dev/null
for _ in $(seq 1 60); do docker exec "$pg" pg_isready -U "$owner" -d postgres >/dev/null 2>&1 && break; sleep 1; done
# pg_isready can answer during the image's one-off init restart; require a real query to succeed twice in a row.
for _ in $(seq 1 30); do
  docker exec "$pg" psql -U "$owner" -d postgres -tAc 'select 1' >/dev/null 2>&1 && sleep 2 && docker exec "$pg" psql -U "$owner" -d postgres -tAc 'select 1' >/dev/null 2>&1 && break
  sleep 1
done

psql_scratch() { docker exec -i "$pg" psql -U "$owner" -v ON_ERROR_STOP=1 -qAt "$@"; }

# The dumps reference the roles that owned and were granted on the objects, so those roles must exist before restoring.
# Only audit_writer needs a login (the Audit service connects as it in check 4); the rest need only exist.
for role in "${RUNTIME_ROLES[@]}"; do psql_scratch -d postgres -c "CREATE ROLE $role NOLOGIN" >/dev/null; done
psql_scratch -d postgres -c "CREATE ROLE audit_writer LOGIN PASSWORD '$audit_writer_password'" >/dev/null

docker exec "$pg" mkdir -p /restore
for db in "${DATABASES[@]}"; do
  # relative path from inside the directory: a Git Bash absolute path (/d/...) is not understood by docker.exe on Windows
  ( cd "$backup" && docker cp "$db.dump" "$pg:/restore/$db.dump" )
  psql_scratch -d postgres -c "CREATE DATABASE $db OWNER $owner" >/dev/null
  if docker exec "$pg" pg_restore -U "$owner" -d "$db" --exit-on-error "/restore/$db.dump" 2>/tmp/restore-$suffix.err; then
    ok "restored $db"
  else
    fail "restoring $db failed: $(head -3 /tmp/restore-$suffix.err)"
  fi
done
rm -f /tmp/restore-$suffix.err

echo "3. row counts equal those recorded at backup time"
for db in "${DATABASES[@]}"; do
  actual=$(psql_scratch -d "$db" < infra/ops/table-counts.sql | tr -d '\r')
  expected=$(tr -d '\r' < "$backup/$db.counts")
  if [ "$actual" = "$expected" ]; then
    ok "$db: $(echo "$expected" | wc -l | tr -d ' ') tables, $(echo "$expected" | awk -F'|' '{s+=$2} END {print s+0}') rows identical"
  else
    fail "$db: counts differ"
    diff <(echo "$expected") <(echo "$actual") | sed 's/^/          /'
  fi
done

echo "4. audit hash chain verifies on the restored data"
docker run -d --name "$mq" --network "$network" -e RABBITMQ_DEFAULT_USER="$rabbit_user" -e RABBITMQ_DEFAULT_PASS="$rabbit_password" \
  rabbitmq:3.13-management-alpine >/dev/null
# -u rabbitmq: a probe run as root before the broker has written its Erlang cookie creates the cookie root-owned and the broker then cannot start.
for _ in $(seq 1 60); do docker exec -u rabbitmq "$mq" rabbitmq-diagnostics -q check_port_connectivity >/dev/null 2>&1 && break; sleep 2; done

docker run -d --name "$audit" --network "$network" \
  -e ASPNETCORE_ENVIRONMENT=Production \
  -e "ConnectionStrings__AuditDb=Host=$pg;Port=5432;Database=audit;Username=audit_writer;Password=$audit_writer_password" \
  -e "RabbitMq__HostName=$mq" -e "RabbitMq__UserName=$rabbit_user" -e "RabbitMq__Password=$rabbit_password" \
  -e "Jwt__SigningKey=$jwt_key" \
  "payment-platform/audit-service:$image_tag" >/dev/null
for _ in $(seq 1 60); do docker exec "$audit" wget -qO- http://127.0.0.1:8080/health/live >/dev/null 2>&1 && break; sleep 2; done

# A token with the audit:read permission, signed with the platform key, for this throwaway service only.
b64url() { openssl base64 -A | tr '+/' '-_' | tr -d '='; }
now=$(date +%s)
header=$(printf '{"alg":"HS256","typ":"JWT"}' | b64url)
payload=$(printf '{"iss":"identity-service","aud":"payment-platform","sub":"restore-verify","permission":"audit:read","iat":%s,"exp":%s}' "$now" $((now + 600)) | b64url)
signature=$(printf '%s' "$header.$payload" | openssl dgst -sha256 -hmac "$jwt_key" -binary | b64url)
token="$header.$payload.$signature"

if [ "$(docker inspect -f '{{.State.Running}}' "$audit" 2>/dev/null)" != "true" ]; then
  fail "the scratch audit service did not stay up (scratch broker: $(docker inspect -f '{{.State.Status}}' "$mq" 2>&1)); last errors:"
  docker logs "$audit" 2>&1 | grep -E '"Level":"(Error|Fatal|Critical)"' | tail -3 | cut -c1-400 | sed 's/^/          /'
fi
report=$(docker exec "$audit" wget -qO- --header="Authorization: Bearer $token" http://127.0.0.1:8080/api/v1/audit/verify 2>&1)
expected_entries=$(grep '^AuditEntries|' "$backup/audit.counts" | cut -d'|' -f2 | tr -d '\r')
valid=$(echo "$report" | sed -nE 's/.*"isValid":(true|false).*/\1/p')
checked=$(echo "$report" | sed -nE 's/.*"entriesChecked":([0-9]+).*/\1/p')
if [ "$valid" = "true" ]; then ok "hash chain intact"; else fail "hash chain NOT valid: $report"; fi
if [ "$checked" = "$expected_entries" ]; then ok "verified exactly the $expected_entries entries the backup recorded"; else fail "verified $checked entries, backup recorded $expected_entries"; fi

echo
if [ "$failed" = 0 ]; then echo "RESTORE VERIFIED"; else echo "RESTORE VERIFICATION FAILED"; fi
exit $failed
