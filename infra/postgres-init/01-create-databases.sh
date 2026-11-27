#!/bin/sh
# Database-per-service (docs/Microservice-Responsibilities.md). Runs only when
# the Postgres data volume is first initialised. To apply to an existing volume,
# run the same statements by hand (or `docker compose down -v` for a fresh start).
set -e
for db in identity wallet payment notification audit; do
  psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
    -c "CREATE DATABASE $db OWNER $POSTGRES_USER;"
done

# The Audit Service's runtime role: it can only SELECT and INSERT into AuditEntries
# (the grant is applied by the Audit migration). Migrations run as the owner
# ($POSTGRES_USER); the running service connects as audit_writer, which has no way to
# UPDATE or DELETE audit history. The password comes from .env (AUDIT_WRITER_PASSWORD).
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" <<-SQL
	CREATE ROLE audit_writer LOGIN PASSWORD '${AUDIT_WRITER_PASSWORD:?AUDIT_WRITER_PASSWORD is required}';
	GRANT CONNECT ON DATABASE audit TO audit_writer;
SQL
psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname audit \
  -c "GRANT USAGE ON SCHEMA public TO audit_writer;"
