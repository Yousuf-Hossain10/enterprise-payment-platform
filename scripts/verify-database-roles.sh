#!/usr/bin/env bash
# Proves the database privilege model (infra/postgres-init/, ADR-0021) by ATTEMPTING what each role must not be able to
# do, and what it must: a service's runtime role reads and writes its own rows and nothing more - no other database, no
# schema changes - and Audit's role cannot UPDATE or DELETE history. Also checks which role each running service is
# actually connected as, because a correct role that nothing uses protects nothing.
#
#   docker compose up -d && scripts/verify-database-roles.sh
#
# Exits non-zero if any expectation is violated. Every "must be refused" is paired with a "must work" on the same role,
# so a role that is simply broken (wrong password) cannot pass for a restricted one.
set -uo pipefail
cd "$(dirname "$0")/.."

env_value() { grep -E "^$1=" .env | head -1 | cut -d= -f2-; }
owner=$(env_value POSTGRES_USER)
failed=0

# psql_as <role> <password> <database> <sql>  -> prints output; exit status is psql's
psql_as() {
  docker compose exec -T -e PGPASSWORD="$2" postgres psql -h 127.0.0.1 -U "$1" -d "$3" -v ON_ERROR_STOP=1 -tAc "$4" 2>&1
}

allowed() { # <description> <role> <password> <database> <sql>
  if out=$(psql_as "$2" "$3" "$4" "$5"); then echo "  ok    $1"; else echo "  FAIL  $1 should work: $out" | head -2; failed=1; fi
}
refused() { # <description> <role> <password> <database> <sql>
  if out=$(psql_as "$2" "$3" "$4" "$5"); then echo "  FAIL  $1 should be refused"; failed=1; else echo "  ok    $1 refused"; fi
}

check_runtime_role() { # <service db> <role> <password> <own table> <table the role writes>
  local db="$1" role="$2" password="$3" table="$4"
  echo "$role"
  allowed "reads its own $db database" "$role" "$password" "$db" "SELECT count(*) FROM \"$table\""
  allowed "writes rows in its own database (no-op UPDATE)" "$role" "$password" "$db" "UPDATE \"$table\" SET \"Id\" = \"Id\" WHERE false"
  refused "CREATE TABLE (schema change)" "$role" "$password" "$db" "CREATE TABLE intruder (id int)"
  refused "ALTER TABLE (schema change)" "$role" "$password" "$db" "ALTER TABLE \"$table\" ADD COLUMN intruder int"
  refused "DROP TABLE (schema change)" "$role" "$password" "$db" "DROP TABLE \"$table\""
  refused "TRUNCATE" "$role" "$password" "$db" "TRUNCATE \"$table\""
  for other in identity wallet payment notification audit; do
    [ "$other" = "$db" ] && continue
    refused "connecting to the $other database" "$role" "$password" "$other" "SELECT 1"
  done
}

check_runtime_role identity identity_app "$(env_value IDENTITY_DB_PASSWORD)" Users
check_runtime_role wallet wallet_app "$(env_value WALLET_DB_PASSWORD)" Accounts
check_runtime_role payment payment_app "$(env_value PAYMENT_DB_PASSWORD)" Payments
check_runtime_role notification notification_app "$(env_value NOTIFICATION_DB_PASSWORD)" SentNotifications

echo "audit_writer (append-only)"
audit_password=$(env_value AUDIT_WRITER_PASSWORD)
allowed "reads the audit trail" audit_writer "$audit_password" audit 'SELECT count(*) FROM "AuditEntries"'
refused "UPDATE of an audit entry" audit_writer "$audit_password" audit 'UPDATE "AuditEntries" SET "EventType" = "EventType"'
refused "DELETE of an audit entry" audit_writer "$audit_password" audit 'DELETE FROM "AuditEntries"'
refused "TRUNCATE of the audit trail" audit_writer "$audit_password" audit 'TRUNCATE "AuditEntries"'
refused "DROP of the audit trail" audit_writer "$audit_password" audit 'DROP TABLE "AuditEntries"'
refused "connecting to the wallet database" audit_writer "$audit_password" wallet "SELECT 1"

echo "the owner role is not what any service uses"
connected=$(docker compose exec -T postgres psql -U "$owner" -d postgres -tAc \
  "SELECT datname || ' ' || usename FROM pg_stat_activity WHERE datname IN ('identity','wallet','payment','notification','audit') AND application_name <> 'psql' AND usename <> '$owner' GROUP BY 1 ORDER BY 1" 2>&1)
as_owner=$(docker compose exec -T postgres psql -U "$owner" -d postgres -tAc \
  "SELECT count(*) FROM pg_stat_activity WHERE usename = '$owner' AND application_name <> 'psql' AND datname IN ('identity','wallet','payment','notification','audit') AND backend_type = 'client backend'" | tr -d '[:space:]')
echo "$connected" | sed 's/^/        /'
if [ "$as_owner" = "0" ]; then echo "  ok    no service connection is using the owner role"; else echo "  FAIL  $as_owner connection(s) to a service database use the owner role"; failed=1; fi
for pair in "identity identity_app" "wallet wallet_app" "payment payment_app" "notification notification_app" "audit audit_writer"; do
  set -- $pair
  if echo "$connected" | grep -qx "$1 $2"; then echo "  ok    $1 service is connected as $2"; else echo "  FAIL  no live connection to $1 as $2"; failed=1; fi
done

exit $failed
