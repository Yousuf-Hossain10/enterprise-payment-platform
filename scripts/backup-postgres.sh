#!/usr/bin/env bash
# Backs up every service database from the running Compose Postgres into a timestamped directory:
#
#   backups/<UTC timestamp>/
#     <database>.dump     pg_dump --format=custom (compressed, restorable selectively with pg_restore)
#     <database>.counts   "<table>|<rows>" for every table, as of the SAME snapshot as the dump
#     SHA256SUMS          checksums, so a corrupted or truncated copy is detected before it is trusted
#
#   scripts/backup-postgres.sh                 # -> backups/<timestamp>/
#   scripts/backup-postgres.sh /some/dir       # -> /some/dir/
#
# The row counts and the dump are taken inside ONE repeatable-read transaction using an exported snapshot
# (pg_dump --snapshot), so they describe exactly the same moment even while the system is serving traffic. That is what
# lets scripts/restore-verify.sh compare them exactly.
#
# A backup is only a backup once it has been restored and checked: run scripts/restore-verify.sh on the result.
# The dumps contain real data (password hashes, balances); backups/ is gitignored - keep copies somewhere access-controlled.
set -euo pipefail
cd "$(dirname "$0")/.."

[ -f .env ] || { echo ".env not found - copy .env.example to .env" >&2; exit 1; }
owner=$(grep -E '^POSTGRES_USER=' .env | head -1 | cut -d= -f2-)
DATABASES=(identity wallet payment notification audit)

dest="${1:-backups/$(date -u +%Y%m%dT%H%M%SZ)}"
mkdir -p "$dest"
dest=$(cd "$dest" && pwd)

# Created in the container (where pg_dump and the server share a socket) and copied out afterwards.
docker compose exec -T postgres sh -c 'rm -rf /tmp/backup && mkdir -p /tmp/backup'

for db in "${DATABASES[@]}"; do
  echo "==> $db"
  {
    echo 'BEGIN ISOLATION LEVEL REPEATABLE READ;'
    echo 'SELECT pg_export_snapshot() AS snap \gset'
    echo '\setenv PG_SNAP :snap'
    echo "\\o /tmp/backup/$db.counts"
    cat infra/ops/table-counts.sql
    echo '\o'
    echo "\\! pg_dump -U $owner -d $db --format=custom --snapshot=\"\$PG_SNAP\" -f /tmp/backup/$db.dump"
    echo 'COMMIT;'
  } | docker compose exec -T postgres psql -U "$owner" -d "$db" -v ON_ERROR_STOP=1 -qAt >/dev/null
done

docker compose cp postgres:/tmp/backup/. "$dest" >/dev/null
docker compose exec -T postgres rm -rf /tmp/backup

( cd "$dest" && sha256sum -- *.dump *.counts > SHA256SUMS )

echo "backup written to $dest"
for db in "${DATABASES[@]}"; do
  printf '  %-13s %9s bytes   %s tables, %s rows\n' "$db" "$(wc -c < "$dest/$db.dump" | tr -d ' ')" \
    "$(wc -l < "$dest/$db.counts" | tr -d ' ')" "$(awk -F'|' '{s+=$2} END {print s+0}' "$dest/$db.counts")"
done
