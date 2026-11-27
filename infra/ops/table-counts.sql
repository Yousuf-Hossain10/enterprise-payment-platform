-- One line per user table: "<table>|<exact row count>", sorted by name. Used by scripts/backup-postgres.sh (to record
-- what a backup SHOULD contain) and scripts/restore-verify.sh (to compare what a restore DID produce).
-- count(*) is computed per table, not estimated from statistics: an estimate could not prove a restore.
SELECT table_name || '|' ||
       (xpath('/row/c/text()', query_to_xml(format('select count(*) as c from %I.%I', table_schema, table_name), false, true, '')))[1]::text
FROM information_schema.tables
WHERE table_schema = 'public' AND table_type = 'BASE TABLE'
ORDER BY table_name;
