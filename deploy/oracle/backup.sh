#!/usr/bin/env bash
# Nightly backup for the API VM (installed as /opt/studentsync/backup.sh, run by /etc/cron.d/studentsync-backup).
#
#  - PostgreSQL: custom-format pg_dump of the StudentSync database, checked with pg_restore --list.
#  - Uploaded files: tar of the API "storage" volume (photos, school reports, attachments).
#  - Keeps 14 days of database copies and the 3 newest file archives on the VM (the archives are the large part, and
#    this disk also holds the database). The file archive is skipped, loudly, when it would not leave 3 GB free. When /opt/studentsync/backup.env sets BACKUP_PAR_URL (a write-only Oracle Object
#    Storage pre-authenticated request ending in "/o/"), also uploads both files there under the weekday name, so the
#    bucket holds a rolling 7 days off the VM.
#
# Restore: see DEPLOYMENT.md, "Free demo environment" -> "Backups and restore".
set -euo pipefail

dir=/opt/studentsync/backups
stamp=$(date -u +%Y%m%dT%H%M%SZ)
day=$(date -u +%a)
db="$dir/studentsync-db-$stamp.dump"
files="$dir/studentsync-files-$stamp.tar.gz"
mkdir -p "$dir"
chmod 700 "$dir"

docker exec studentsync-postgres-1 pg_dump -U postgres -d StudentSync -Fc > "$db.tmp"
docker exec -i studentsync-postgres-1 pg_restore --list < "$db.tmp" > /dev/null
mv "$db.tmp" "$db"

chmod 600 "$db"
storage=$(docker volume inspect studentsync_storage --format '{{.Mountpoint}}')
# Old archives go first, so tonight's has the room they took.
# (No archive yet makes ls fail, which is fine; a half-written archive from a failed night is removed too.)
rm -f "$dir"/studentsync-files-*.tar.gz.tmp
{ ls -1t "$dir"/studentsync-files-*.tar.gz 2>/dev/null || true; } | tail -n +3 | xargs -r rm -f
need_kb=$(du -sk "$storage" | cut -f1)
free_kb=$(df -Pk "$dir" | awk 'NR==2 {print $4}')
files_ok=1
if [ "$free_kb" -lt $((need_kb + 3 * 1024 * 1024)) ]; then
  files_ok=0
  echo "$(date -u +%FT%TZ) backup WARNING: files archive skipped, only $((free_kb / 1024)) MB free for $((need_kb / 1024)) MB of files" >&2
else
  tar -C "$storage" -czf "$files.tmp" .
  mv "$files.tmp" "$files"
  chmod 600 "$files"
fi

find "$dir" -name 'studentsync-db-*' -mtime +14 -delete

if [ -f /opt/studentsync/backup.env ]; then
  # shellcheck disable=SC1091
  . /opt/studentsync/backup.env
  curl -fsS --retry 3 -X PUT --upload-file "$db" "${BACKUP_PAR_URL}studentsync-db-$day.dump"
  if [ "$files_ok" = 1 ]; then curl -fsS --retry 3 -X PUT --upload-file "$files" "${BACKUP_PAR_URL}studentsync-files-$day.tar.gz"; fi
fi

if [ "$files_ok" = 1 ]; then
  echo "$(date -u +%FT%TZ) backup ok: $(du -h "$db" | cut -f1) database, $(du -h "$files" | cut -f1) files"
else
  echo "$(date -u +%FT%TZ) backup PARTIAL: $(du -h "$db" | cut -f1) database, files skipped (disk nearly full)"
  exit 1
fi
