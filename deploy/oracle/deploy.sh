#!/usr/bin/env bash
# Redeploys Student Sync to the free demo environment (see DEPLOYMENT.md, "Free demo environment").
#
#   deploy/oracle/deploy.sh [api|web|all]      default: all
#
# The 1 GB VMs cannot run the .NET SDK, so each app is published here for linux-x64 and only the output is
# copied over; the VM then builds a small runtime image and restarts the service. Database migrations run when
# the API starts. Needs the .NET SDK locally and $STUDENTSYNC_DEPLOY_DIR/ssh_config (default
# ~/.studentsync-deploy) with the hosts "ss-api" and "ss-web". api.env / web.env already live on the VMs and are
# never copied from the repository.
set -euo pipefail

target="${1:-all}"
root="$(cd "$(dirname "$0")/../.." && pwd)"
cfg="${STUDENTSYNC_DEPLOY_DIR:-$HOME/.studentsync-deploy}/ssh_config"
out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT

ship() { # ship <name> <Project> <host> <extra files to copy next to the compose file...>
  local name="$1" project="$2" host="$3"; shift 3
  echo "==> $name: publishing"
  dotnet publish "$root/src/StudentSync.$project/StudentSync.$project.csproj" -c Release -r linux-x64 \
    --self-contained false -o "$out/$name" --nologo -v q
  echo "==> $name: copying to $host"
  ssh -F "$cfg" "$host" 'rm -rf /opt/studentsync/build/publish && mkdir -p /opt/studentsync/build/publish'
  COPYFILE_DISABLE=1 tar --no-xattrs -C "$out/$name" -czf - . | ssh -F "$cfg" "$host" 'tar -C /opt/studentsync/build/publish -xzf -'
  scp -q -F "$cfg" "$root/deploy/oracle/Dockerfile.runtime" "$host:/opt/studentsync/build/Dockerfile.runtime"
  scp -q -F "$cfg" "$root/deploy/oracle/compose.$name.yml" "$@" "$host:/opt/studentsync/"
  echo "==> $name: building image and restarting"
  ssh -F "$cfg" "$host" "cd /opt/studentsync \
    && docker build -q -f build/Dockerfile.runtime --build-arg APP_DLL=StudentSync.$project.dll -t studentsync-$name:demo build \
    && docker compose -f compose.$name.yml up -d \
    && docker image prune -f >/dev/null \
    && docker compose -f compose.$name.yml ps --format '{{.Service}}: {{.Status}}'"
}

# The web VM's Caddy reads its Caddyfile once, at start. On a new VM the file is put in place before the first start
# (compose mounts it). Afterwards a changed file is checked in a throwaway container first (a broken one would take
# the whole site down at the next restart), then installed and loaded without dropping connections. Caddy is asked
# to load the file on every deploy, changed or not, so what runs is always what is on disk; if it refuses, the
# previous file is put back and the deploy stops with Caddy's own words.
seed_caddyfile() {
  if ! ssh -F "$cfg" ss-web 'test -f /opt/studentsync/Caddyfile'; then
    ssh -F "$cfg" ss-web 'mkdir -p /opt/studentsync && rmdir /opt/studentsync/Caddyfile 2>/dev/null || true'
    scp -q -F "$cfg" "$root/deploy/oracle/Caddyfile" "ss-web:/opt/studentsync/Caddyfile"
  fi
}

caddy() {
  echo "==> caddy: checking the Caddyfile"
  scp -q -F "$cfg" "$root/deploy/oracle/Caddyfile" "ss-web:/opt/studentsync/Caddyfile.new"
  ssh -F "$cfg" ss-web 'set -u; cd /opt/studentsync || { echo "caddy: /opt/studentsync is missing"; exit 1; }
    installed=no
    if ! cmp -s Caddyfile.new Caddyfile; then
      if ! docker run --rm --env-file web.env -v /opt/studentsync/Caddyfile.new:/etc/caddy/Caddyfile:ro caddy:2-alpine \
             caddy validate --config /etc/caddy/Caddyfile >caddy-check.log 2>&1; then
        echo "caddy: the new Caddyfile was refused and NOT installed:"; tail -5 caddy-check.log; rm -f Caddyfile.new; exit 1
      fi
      cp Caddyfile Caddyfile.prev && cat Caddyfile.new > Caddyfile && installed=yes
      echo "caddy: new Caddyfile installed"
    fi
    rm -f Caddyfile.new
    if docker compose -f compose.web.yml exec -T caddy caddy reload --config /etc/caddy/Caddyfile >caddy-check.log 2>&1; then
      rm -f caddy-check.log; echo "caddy: running the Caddyfile on disk"
    else
      echo "caddy: reload FAILED:"; tail -5 caddy-check.log
      if [ "$installed" = yes ]; then cat Caddyfile.prev > Caddyfile; echo "caddy: the previous Caddyfile was put back (Caddy kept running it)"; fi
      exit 1
    fi'
}

api_files=("$root/deploy/oracle/postgres-init.sh" "$root/deploy/oracle/backup.sh" "$root/deploy/oracle/restore-check.sh")

case "$target" in
  api) ship api Api ss-api "${api_files[@]}" ;;
  web) seed_caddyfile; ship web Web ss-web; caddy ;;
  all) ship api Api ss-api "${api_files[@]}"; seed_caddyfile; ship web Web ss-web; caddy ;;
  *) echo "usage: $0 [api|web|all]" >&2; exit 2 ;;
esac
