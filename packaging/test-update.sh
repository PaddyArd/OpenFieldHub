#!/usr/bin/env bash
# Tries the Update button with real containers: an update that works, two that do not, and going back by hand.
# All of it over HTTPS with the self-signed certificate of the server, and with HTTP turned off.
# Needs Docker, Python and jq. Uses a compose project of its own and a made-up GitHub, and removes both at the end.
#   packaging/test-update.sh [folder]     reads server images from there, or else builds them
set -euo pipefail
cd "$(dirname "$0")/.."
root=$PWD work=$(mktemp -d) project=device-repo-update-test port=${TEST_PORT:-18099}
current=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
compose() { docker compose -p "$project" --env-file "$work/env" -f docker-compose.yml -f "$work/override.yml" "$@"; }
clean() {
  code=$?
  if ((code)); then compose logs --tail 60 || true; fi
  compose --profile updater down -v --remove-orphans >/dev/null 2>&1 || true
  docker rmi -f "$project" "$project:previous" "$project:undo" "$project:good" "$project:dead" "$project:harmful" "$project-updater" >/dev/null 2>&1 || true
  [[ -z ${github:-} ]] || kill "$github" 2>/dev/null || true
  rm -rf "$work"; exit $code
}
trap clean EXIT
say() { printf '\n== %s\n' "$*"; }

cat > "$work/env" <<ENV
ADMIN_USERNAME=admin
ADMIN_PASSWORD=only-for-this-test
PORT=$port
HTTPS_PORT=$((port + 2))
UPDATE_TOKEN=test-token
UPDATE_REPOSITORY=me/repo
COMPOSE_PROFILES=updater
BACKUPS_KEEP=2
ENV
cat > "$work/override.yml" <<YML
services:
  server:
    image: $project
    environment: { UPDATE_API: "http://host.docker.internal:$((port + 1))" }
    extra_hosts: ["host.docker.internal:host-gateway"]
  updater:
    image: $project-updater
YML

say "Build version $current, a newer one, and two broken ones"
# A key for this test alone, so that it also tries whether signatures are checked.
openssl ecparam -name prime256v1 -genkey -noout -out "$work/key.pem"; openssl ec -in "$work/key.pem" -pubout -out "$work/public.pem" 2>/dev/null
build() { docker build -q ${BUILD_OPTIONS:-} --build-arg RELEASE_KEY="$(cat "$work/public.pem")" "$@" . >/dev/null; }
build --target server -t "$project"
build --target updater -t "$project-updater"
build --target server --build-arg VERSION=77.0.3 -t "$project:good"
printf 'FROM %s\nENTRYPOINT ["false"]\n' "$project:good" | docker build -q -t "$project:dead" - >/dev/null
printf 'FROM %s\nENTRYPOINT ["bash", "-c", "rm -rf /data/library/*; echo x > /data/left-behind; sleep 1; exit 1"]\n' "$project:good" | docker build -q -t "$project:harmful" - >/dev/null

mkdir "$work/releases"
release() { # version, image
  local folder=$work/releases/$1 name=openfieldhub
  mkdir "$folder"
  docker save "$2" | gzip -1 > "$folder/$name-$1-server-linux-x64.tar.gz"
  for f in "$name-$1-windows-x64-setup.exe" "$name-$1-windows-x64-portable.zip" "${name}_$1_amd64.deb" "$name-readers_$1_amd64.deb" "$name-$1-linux-x64.tar.gz"; do echo "$f" > "$folder/$f"; done
  packaging/release-manifest.sh "$folder" "$1"
  RELEASE_PUBLIC_KEY=$work/public.pem packaging/sign-release.sh "$folder/release.json" "$work/key.pem" >/dev/null
  echo "$1" > "$work/releases/latest"
}
cat > "$work/github.py" <<'PY'
import http.server, json, os, sys
root = sys.argv[1]
class Handler(http.server.SimpleHTTPRequestHandler):
    def log_message(self, *a): pass
    def do_GET(self):
        if self.headers.get('Authorization') != 'Bearer test-token': self.send_error(401); return
        part = self.path.strip('/').split('/')
        if part[0] == 'repos':
            version = open(root + '/latest').read().strip() if part[-1] == 'latest' else part[-1][1:]
            folder = f'{root}/{version}'
            if not os.path.isdir(folder): self.send_error(404); return
            data = json.dumps({'body': 'Test', 'published_at': '2026-12-30T10:00:00Z', 'assets': [{'name': n, 'url': f"http://{self.headers['Host']}/asset/{version}/{n}"} for n in os.listdir(folder)]}).encode()
            self.send_response(200); self.send_header('Content-Length', str(len(data))); self.end_headers(); self.wfile.write(data); return
        path = f'{root}/{part[1]}/{part[2]}'
        self.send_response(200); self.send_header('Content-Length', str(os.path.getsize(path))); self.end_headers()
        with open(path, 'rb') as f: self.copyfile(f, self.wfile)
http.server.ThreadingHTTPServer(('0.0.0.0', int(sys.argv[2])), Handler).serve_forever()
PY
python3 "$work/github.py" "$work/releases" $((port + 1)) & github=$!

url=https://localhost:$((port + 2))
call() { curl -sk --max-time 20 --noproxy localhost -b "$work/cookies" -c "$work/cookies" -H 'X-DeviceRepo: 1' -H 'Content-Type: application/json' "$@"; }
wait_for() { for _ in $(seq 60); do call -f "$url/api/info" >/dev/null && return; sleep 1; done; echo "The server does not answer."; exit 1; }
sign_in() { call -f "$url/api/auth/login" -d '{"userName":"admin","password":"only-for-this-test"}' >/dev/null; }
version() { call "$url/api/info" | jq -r .version; }
expect() { [[ $2 == "$3" ]] || { echo "$1: expected '$3', got '$2'."; exit 1; }; echo "ok: $1"; }
contains() { [[ $2 == *"$3"* ]] || { echo "$1: '$2' does not have '$3'."; exit 1; }; echo "ok: $1"; }
devices() { call "$url/api/devices" | jq .total; }
add_device() { printf '[File]\nDescText="x"\n[Device]\nVendCode=%s\nVendName="Example"\nProdType=12\nProdCode=%s\nMajRev=1\nMinRev=1\nProdName="Test %s"\n' "$1" "$1" "$1" > "$work/$1.eds"; curl -skf --noproxy localhost -b "$work/cookies" -H 'X-DeviceRepo: 1' -F "files=@$work/$1.eds" "$url/api/import" >/dev/null; }
certificate() { openssl s_client -connect "localhost:$((port + 2))" </dev/null 2>/dev/null | openssl x509 -noout -fingerprint -sha256; }
http_answers() { curl -s --max-time 5 --noproxy localhost -o /dev/null "http://localhost:$port/" && echo yes || echo no; }
update() { # version; leaves the outcome in $last
  call -X POST "$url/api/updates/check" >/dev/null
  local answer; answer=$(call "$url/api/updates/start" -d "{\"version\":\"$1\"}")
  [[ $(jq -r .error <<<"$answer") == null ]] || { echo "$answer"; exit 1; }
  for _ in $(seq 300); do
    last=$(call "$url/api/updates" | jq -c "select(.last.version == \"$1\" and .last.busy == false) | .last" 2>/dev/null || true)
    [[ -z $last ]] || { echo "$last"; return; }
    sleep 1
  done
  echo "The update did not end."; exit 1
}

say "Start"
compose up -d --no-build; wait_for; sign_in; add_device 101; add_device 102
expect "version" "$(version)" "$current"
call -f -X PUT "$url/api/https/http" -d '{"off":true}' >/dev/null
for _ in $(seq 20); do [[ $(http_answers) == no ]] && break; sleep 1; done
expect "HTTP is on" "$(http_answers)" no
own=$(certificate); contains "the certificate" "$own" "Fingerprint="
for _ in $(seq 30); do [[ $(call "$url/api/updates" | jq .helper) == true ]] && break; sleep 1; done
before=$(compose ps -q server)
expect "the helper has no network" "$(docker inspect "$(compose ps -q updater)" --format '{{.HostConfig.NetworkMode}}')" none

say "A release that nobody signed"
release 77.0.0 "$project:good"; rm "$work/releases/77.0.0/release.json.sig"
contains "it is refused" "$(call -X POST "$url/api/updates/check" | jq -r .problem)" "not signed"

say "A version that does not start"
release 77.0.1 "$project:dead"; update 77.0.1
expect "it failed" "$(jq -r .step <<<"$last")" Failed
expect "the old container runs" "$(compose ps -q server)" "$before"
expect "the library is whole" "$(devices)" 2

say "A version that destroys the library"
release 77.0.2 "$project:harmful"; update 77.0.2
expect "it failed" "$(jq -r .step <<<"$last")" Failed
expect "the library is back" "$(devices)" 2
expect "the certificate is back" "$(certificate)" "$own"
expect "HTTP is on" "$(http_answers)" no
compose exec -T server test ! -e /data/left-behind
add_device 103; expect "the library can be written to" "$(devices)" 3

say "A version that works"
release 77.0.3 "$project:good"; update 77.0.3
expect "it is done" "$(jq -r .step <<<"$last")" Done
expect "the new version runs" "$(version)" 77.0.3
expect "the library is there" "$(devices)" 3
expect "the certificate is the same" "$(certificate)" "$own"
expect "HTTP is on" "$(http_answers)" no
now=$(compose ps -q server)
expect "it does not run as root" "$(compose exec -T server id -u)" "$(docker run --rm --entrypoint id "$project" -u)"
expect "only one server is left" "$(docker ps -aq --filter "label=com.docker.compose.project=$project" --filter label=com.docker.compose.service=server | wc -l)" 1
expect "two backups are kept" "$(compose exec -T updater ls /backups | grep -c '^before-')" 2
for _ in $(seq 30); do [[ $(call "$url/api/apps" | jq '.files | length') == 5 ]] && break; sleep 1; done
expect "the apps match the server" "$(call "$url/api/apps" | jq -r '.version + " " + (.files | length | tostring)')" "77.0.3 5"
setup=openfieldhub-77.0.3-windows-x64-setup.exe
expect "an installer comes over HTTPS" "$(call "$url/api/apps/$setup" | sha256sum)" "$(sha256sum < "$work/releases/77.0.3/$setup")"
compose up -d --no-build
expect "docker compose leaves the new container alone" "$(compose ps -q server)" "$now"
call "$url/api/updates" | grep -q test-token && { echo "The token is shown."; exit 1; }

say "An update that is broken off"
release 77.0.4 "$project:dead"
call -X POST "$url/api/updates/check" >/dev/null; call "$url/api/updates/start" -d '{"version":"77.0.4"}' >/dev/null
for _ in $(seq 600); do compose exec -T updater grep -q '"BackingUp"\|"Installing"\|"Starting"' /backups/status.json && break; sleep 0.1; done
# The worst way to put it right: docker compose sees two servers now, and removes one of them.
docker kill "$(compose ps -q updater)" >/dev/null; compose up -d --no-build >/dev/null 2>&1 || true
for _ in $(seq 60); do [[ $(call "$url/api/updates" | jq -r .last.step) == Failed ]] && break; sleep 1; done
contains "it went back" "$(call "$url/api/updates" | jq -r .last.message)" "Version 77.0.3 runs again"
expect "the library is whole" "$(devices)" 3

say "Going back by hand, as in the server guide"
backup=$(compose exec -T updater sh -c 'ls -t /backups/before-77.0.3-*' | head -1 | xargs basename)
compose stop
docker run --rm -v "${project}_library:/data" -v "${project}_backups:/backups" --entrypoint bash -u 0 "$project" -c "find /data -mindepth 1 -delete && tar xzpf /backups/$backup -C /data"
docker tag "$project:previous" "$project"
compose up -d --no-build; wait_for
expect "the version from before runs" "$(version)" "$current"
expect "its library is there" "$(devices)" 3
say "All is well"
