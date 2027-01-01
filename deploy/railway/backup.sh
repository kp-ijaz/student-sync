#!/bin/sh
# Nightly database backup on Railway (service "backup", run on a schedule: see DEPLOYMENT.md "Railway").
#
#  - A custom-format pg_dump of the live database over Railway's private network, checked with pg_restore --list.
#  - Uploaded off Railway to the Object Storage bucket behind BACKUP_PAR_URL (a write-only link ending in "/o/"):
#      railway-db-<Weekday>.dump     a rolling 7 days
#      railway-db-month-<MM>.dump    the first backup of each month, a rolling 12 months
#  - Nothing is kept on Railway: a lost project must not take its backups with it.
#
# Uploaded files are not in here: a Railway volume belongs to one service, so the API sends them itself
# (its nightly "files-backup" job, Backup__FilesUploadUrl).
# Restore: pg_restore --no-owner -d <database> <file>   (into an empty database).
set -eu
: "${DATABASE_URL:?DATABASE_URL is not set}"
: "${BACKUP_PAR_URL:?BACKUP_PAR_URL is not set}"
day=$(date -u +%a)
month=$(date -u +%m)
dump=/tmp/railway-db.dump

pg_dump -Fc --no-owner --no-acl -d "$DATABASE_URL" -f "$dump"
pg_restore --list "$dump" > /tmp/list.txt
tables=$(grep -c ' TABLE DATA ' /tmp/list.txt || true)
if [ "$tables" -lt 50 ]; then
  echo "$(date -u +%FT%TZ) backup FAILED: the copy holds only $tables tables" >&2
  exit 1
fi

put() { curl -fsS --retry 3 -o /dev/null -X PUT --upload-file "$dump" "${BACKUP_PAR_URL}$1"; }
put "railway-db-$day.dump"
# The month's copy is written on the 1st (BACKUP_FORCE_MONTH=1 writes it on any day).
if [ "$(date -u +%d)" = "01" ] || [ "${BACKUP_FORCE_MONTH:-}" = "1" ]; then put "railway-db-month-$month.dump"; fi

echo "$(date -u +%FT%TZ) backup ok: $(du -h "$dump" | cut -f1) database, $tables tables, stored as railway-db-$day.dump"
