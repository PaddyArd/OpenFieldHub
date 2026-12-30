#!/usr/bin/env bash
# Tries the snapshots as the server guide describes them for Debian: on a second disk, an NFS share and an SMB share, and what happens
# when they are away. Changes /etc/fstab, /etc/exports and the Samba settings, so run it only on a computer for tests, as root.
# Needs the image device-file-repository.
#   packaging/test-snapshots.sh [disk|nfs|smb]...     all of them without a name
set -euo pipefail
cd "$(dirname "$0")/.."
((EUID == 0)) || { echo 'Run this as root.'; exit 1; }
work=$(mktemp -d) project=device-repo-snapshot-test port=${TEST_PORT:-18199} at=/mnt/device-repo-test
compose() { docker compose -p "$project" --env-file "$work/env" -f docker-compose.yml -f "$work/override.yml" "$@"; }
cp /etc/fstab "$work/fstab"
clean() {
  code=$?
  if ((code)); then compose logs --tail 40 || true; findmnt "$at" || true; dmesg 2>/dev/null | tail -5 || true; fi
  compose down -v --remove-orphans >/dev/null 2>&1 || true
  umount -l "$at" 2>/dev/null || true
  cat "$work/fstab" > /etc/fstab; systemctl daemon-reload || true
  rm -f /etc/exports.d/device-repo-test.exports; exportfs -ra 2>/dev/null || true
  rm -rf "$work"; exit $code
}
trap clean EXIT
say() { printf '\n== %s\n' "$*"; }
fail() { echo "$*"; exit 1; }

cat > "$work/env" <<ENV
ADMIN_PASSWORD=only-for-this-test
PORT=$port
HTTPS_PORT=$((port + 1))
COMPOSE_PROFILES=snapshots
SNAPSHOT_FOLDER=$at/device-files
ENV
cat > "$work/override.yml" <<YML
services:
  snapshots:
    environment: { SNAPSHOT_RETRY_MINUTES: 1 }
YML

wait_for() { for _ in $(seq 40); do curl -fsk "https://localhost:$((port + 1))/api/info" >/dev/null && return; sleep 1; done; fail 'The server does not answer.'; }
page() { curl -fsSk -b "$work/jar" -c "$work/jar" -H 'X-DeviceRepo: 1' "https://localhost:$((port + 1))/api/$1" "${@:2}"; }
sign_in() { page auth/login -H 'Content-Type: application/json' -d '{"userName":"admin","password":"only-for-this-test"}' >/dev/null; }
add() { printf '#Profibus_DP\nGSD_Revision = 3\nVendor_Name = "Example"\nModel_Name = "Device %s"\nIdent_Number = 0x000%s\n' "$1" "$1" > "$work/D$1.gsd"; page import -F "files=@$work/D$1.gsd" >/dev/null; }
devices() { page devices | jq .total; }

# The line for /etc/fstab, and how the folder is made.
try() {
  local line=$1 make=$2
  mkdir -p "$at"; cat "$work/fstab" > /etc/fstab; echo "$line" >> /etc/fstab
  systemctl daemon-reload; mount "$at"; findmnt "$at"
  $make "$at/device-files"

  compose up -d --no-build; wait_for; sign_in; add 1
  compose run --rm -T snapshots snapshot
  add 2; [[ $(devices) == 2 ]]
  compose stop server; compose run --rm -T snapshots restore latest; compose start server; wait_for; sign_in
  [[ $(devices) == 1 ]] || fail 'The restore did not bring back the library.'
  compose run --rm -T snapshots delete-old-library

  say 'The disk or share is away'
  compose stop snapshots; umount "$at"
  compose up -d --no-build snapshots
  if compose run --rm -T snapshots snapshot; then fail 'It made a snapshot without its disk.'; fi
  [[ -z $(find "$at" -type f) ]] || fail 'Something was written to the disk of the server.'
  [[ $(devices) == 1 ]] || fail 'The server does not work without the snapshots.'
  page snapshots | jq -e '.error != null' >/dev/null || fail 'The page does not say that it failed.'

  if [[ $kind != disk ]]; then
    say 'It is back'
    # The container may have made one by itself as well, so what counts is that there is a newer one.
    local newest; newest=$(page snapshots | jq -r .newest)
    mount "$at"; compose up -d --no-build --force-recreate snapshots; compose run --rm -T snapshots snapshot
    page snapshots | jq -e --arg newest "$newest" '.error == null and .count > 1 and .newest > $newest' >/dev/null || fail 'It did not go on.'
    compose down -v; umount "$at"; find "$at" -mindepth 1 -delete; return
  fi
  # Takes some minutes, and is the same for all three.
  say 'It is back, and the snapshots go on by themselves'
  # As if the last night was missed, so that one is due.
  docker run --rm -v "${project}_library:/data" --entrypoint sh device-file-repository -c 'sed -i "s/\"lastGood\": \"[^\"]*\"/\"lastGood\": \"2026-01-01T00:00:00+00:00\"/" /data/snapshots.json'
  sleep 100 # Now it fails in the container that has started without the disk.
  mount "$at"
  for i in $(seq 40); do
    page snapshots | jq -e '.error == null and .late == false' >/dev/null && break
    ((i < 40)) || fail 'It did not go on.'; sleep 5
  done
  compose down -v; umount "$at"; find "$at" -mindepth 1 -delete
}

[[ $# -gt 0 ]] || set -- disk nfs smb
# The package list of a computer that was set up a while ago names packages that are gone.
if [[ " $* " == *" nfs "* || " $* " == *" smb "* ]]; then apt-get update -qq; fi
for kind in "$@"; do
  say "Snapshots on: $kind"
  case $kind in
    disk)
      truncate -s 1G "$work/disk"; mkfs.ext4 -q "$work/disk"
      try "$work/disk $at ext4 loop,nofail,x-systemd.before=docker.service 0 0" 'install -d -o 1654 -g 1654 -m 700' ;;
    nfs)
      apt-get install -y -qq nfs-kernel-server nfs-common >/dev/null
      install -d -o 1654 -g 1654 /srv/device-repo-nfs; mkdir -p /etc/exports.d
      echo '/srv/device-repo-nfs localhost(rw,sync,no_subtree_check,all_squash,anonuid=1654,anongid=1654)' > /etc/exports.d/device-repo-test.exports
      systemctl start nfs-kernel-server; exportfs -ra
      try "localhost:/srv/device-repo-nfs $at nfs4 _netdev,nofail,hard,x-systemd.before=docker.service,x-systemd.mount-timeout=30s 0 0" 'install -d -m 700' ;;
    smb)
      apt-get install -y -qq samba cifs-utils "linux-modules-extra-$(uname -r)" >/dev/null || apt-get install -y -qq samba cifs-utils >/dev/null
      id backup-test >/dev/null 2>&1 || useradd -M backup-test
      install -d -o backup-test /srv/device-repo-smb
      printf 'only-for-this-test\nonly-for-this-test\n' | smbpasswd -s -a backup-test
      printf '[backup]\npath = /srv/device-repo-smb\nread only = no\nvalid users = backup-test\n' >> /etc/samba/smb.conf
      systemctl restart smbd
      printf 'username=backup-test\npassword=only-for-this-test\n' > "$work/share"; chmod 600 "$work/share"
      try "//localhost/backup $at cifs _netdev,nofail,credentials=$work/share,uid=1654,gid=1654,file_mode=0600,dir_mode=0700,x-systemd.before=docker.service,x-systemd.mount-timeout=30s 0 0" mkdir ;;
    *) fail "Unknown: $kind" ;;
  esac
done
say 'All of it works.'
