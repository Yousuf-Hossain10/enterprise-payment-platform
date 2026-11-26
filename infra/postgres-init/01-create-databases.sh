#!/bin/sh
# Database-per-service (docs/Microservice-Responsibilities.md). Runs only when
# the Postgres data volume is first initialised.
set -e
for db in identity wallet payment notification; do
  psql -v ON_ERROR_STOP=1 --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" \
    -c "CREATE DATABASE $db OWNER $POSTGRES_USER;"
done
