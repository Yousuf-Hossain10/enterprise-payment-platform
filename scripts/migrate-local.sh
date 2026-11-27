#!/usr/bin/env bash
# Applies every service's EF Core migrations to the Compose Postgres, from the host, through its published port.
#
# The services do not migrate themselves at startup (a service with schema-changing rights on every boot, racing its own
# replicas, is not something to ship); Phase 13 adds a one-shot migration job to the Compose file. Until then this is the
# way to give a fresh `docker compose up` its tables. Safe to re-run: applied migrations are skipped.
#
#   docker compose up -d postgres
#   scripts/migrate-local.sh
#
# Migrations run as the owner role from .env (POSTGRES_USER / POSTGRES_PASSWORD), never as audit_writer.
set -euo pipefail
cd "$(dirname "$0")/.."

# Reads .env without sourcing it (values may contain characters the shell would interpret).
env_value() { grep -E "^$1=" .env | head -1 | cut -d= -f2-; }
[ -f .env ] || { echo ".env not found - copy .env.example to .env" >&2; exit 1; }

user=$(env_value POSTGRES_USER)
password=$(env_value POSTGRES_PASSWORD)
port=$(env_value POSTGRES_HOST_PORT); port=${port:-34567}

conn() { echo "Host=localhost;Port=$port;Database=$1;Username=$user;Password=$password"; }

# Build single-node and without node reuse, then run EF with --no-build: the tool's own nested build spawns reusable
# MSBuild worker nodes that can wedge (and then hold the project's files locked) on Windows.
export MSBUILDDISABLENODEREUSE=1

migrate() { # <Service> <database> <ENV_VAR_PREFIX>
  echo "==> $1"
  local project="src/Services/$1/$1.Infrastructure"
  dotnet build "$project" -m:1 -nodeReuse:false -p:UseSharedCompilation=false -v q --nologo
  env "$3_DB_CONNECTION=$(conn "$2")" dotnet ef database update --no-build --project "$project" --startup-project "$project"
}

migrate Identity identity IDENTITY
migrate Wallet wallet WALLET
migrate Payment payment PAYMENT
migrate Notification notification NOTIFICATION
migrate Audit audit AUDIT
echo "migrations applied"
