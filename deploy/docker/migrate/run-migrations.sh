#!/bin/sh
# Applies each service's migrations, in turn, as the database owner. Stops at the first failure with a non-zero exit
# status, which is what keeps every service that depends on this job (condition: service_completed_successfully) from
# starting against a half-migrated database. Re-running is safe: applied migrations are skipped.
#
# Required environment (from .env via docker-compose.yml): POSTGRES_USER, POSTGRES_PASSWORD. Optional: POSTGRES_HOST
# (default "postgres"), POSTGRES_PORT (default 5432).
set -eu

: "${POSTGRES_USER:?POSTGRES_USER is required}"
: "${POSTGRES_PASSWORD:?POSTGRES_PASSWORD is required}"
host="${POSTGRES_HOST:-postgres}"
port="${POSTGRES_PORT:-5432}"

for service in identity wallet payment notification audit; do
  echo "==> migrating $service"
  "./bundles/$service" --connection "Host=$host;Port=$port;Database=$service;Username=$POSTGRES_USER;Password=$POSTGRES_PASSWORD"
done
echo "all migrations applied"
