#!/bin/sh
# Database-per-service (docs/Microservice-Responsibilities.md), with a restricted runtime role per database.
# Runs only when the Postgres data volume is first initialised. To apply to an existing volume, run the same statements
# by hand (or `docker compose down -v` for a fresh start).
#
# Two kinds of role, so the process that serves requests can never change the schema:
#
#   $POSTGRES_USER   the OWNER. Owns every database, creates the tables, and is used ONLY by the one-shot migration job
#                    (deploy/docker/Dockerfile.migrate). No service connects as it.
#   <service>_app    the RUNTIME role of one service. May connect to its own database only, and may read and write the
#                    rows in the tables the owner created - nothing else: no CREATE, ALTER or DROP, no other database.
#   audit_writer     Audit's runtime role is stricter still: SELECT and INSERT only (the Audit migration grants it, and
#                    triggers reject UPDATE/DELETE/TRUNCATE for everyone), so audit history cannot be rewritten.
#
# Passwords come from the environment (.env); this script refuses to run without them.
set -e

: "${IDENTITY_DB_PASSWORD:?IDENTITY_DB_PASSWORD is required}"
: "${WALLET_DB_PASSWORD:?WALLET_DB_PASSWORD is required}"
: "${PAYMENT_DB_PASSWORD:?PAYMENT_DB_PASSWORD is required}"
: "${NOTIFICATION_DB_PASSWORD:?NOTIFICATION_DB_PASSWORD is required}"
: "${AUDIT_WRITER_PASSWORD:?AUDIT_WRITER_PASSWORD is required}"

run() { psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" "$@"; }

# provision <database> <role> <password> <privileges on the tables the owner creates later>
provision() {
  db="$1"; role="$2"; password="$3"; table_privileges="$4"
  run --dbname "$POSTGRES_DB" -c "CREATE DATABASE $db OWNER $POSTGRES_USER;"
  run --dbname "$POSTGRES_DB" -c "CREATE ROLE $role LOGIN PASSWORD '$password';"
  # Nobody connects to a database unless granted: the default would let any role into any database.
  run --dbname "$POSTGRES_DB" -c "REVOKE CONNECT ON DATABASE $db FROM PUBLIC;"
  run --dbname "$POSTGRES_DB" -c "GRANT CONNECT ON DATABASE $db TO $role;"
  # Tables the owner creates LATER (by migrating) are what the role gets privileges on: default privileges are how a
  # grant can exist before the tables do. Roles have USAGE (not CREATE) on the schema, so they cannot add objects.
  run --dbname "$db" <<-SQL
	GRANT USAGE ON SCHEMA public TO $role;
	ALTER DEFAULT PRIVILEGES FOR ROLE $POSTGRES_USER IN SCHEMA public GRANT $table_privileges ON TABLES TO $role;
	ALTER DEFAULT PRIVILEGES FOR ROLE $POSTGRES_USER IN SCHEMA public GRANT USAGE, SELECT ON SEQUENCES TO $role;
SQL
}

provision identity     identity_app     "$IDENTITY_DB_PASSWORD"     "SELECT, INSERT, UPDATE, DELETE"
provision wallet       wallet_app       "$WALLET_DB_PASSWORD"       "SELECT, INSERT, UPDATE, DELETE"
provision payment      payment_app      "$PAYMENT_DB_PASSWORD"      "SELECT, INSERT, UPDATE, DELETE"
provision notification notification_app "$NOTIFICATION_DB_PASSWORD" "SELECT, INSERT, UPDATE, DELETE"
# Audit: SELECT and INSERT only, never UPDATE or DELETE (the Audit migration also grants this explicitly on AuditEntries).
provision audit        audit_writer     "$AUDIT_WRITER_PASSWORD"    "SELECT, INSERT"
