#!/usr/bin/env bash
# Writes release.json, which tells servers what a release holds.
#   packaging/release-manifest.sh <folder with the files> <version>
set -euo pipefail
folder=$(cd "$1" && pwd); version=$2
cd "$(dirname "$0")/.."
number() { sed -n "s/.*public const int $1 = \([0-9]*\);.*/\1/p" "$2"; }
updater=$(number Protocol src/DeviceRepo.Core/Updates/UpdateFiles.cs)
minimum=$(number MinimumProtocol src/DeviceRepo.Core/Sync/SyncClient.cs)
name=openfieldhub
files='[]'
add() {
  [[ -f $folder/$1 ]] || { echo "$1 is missing in $folder." >&2; exit 1; }
  files=$(jq --arg n "$1" --arg k "$2" --argjson s "$(stat -c %s "$folder/$1")" --arg h "$(sha256sum "$folder/$1" | cut -d' ' -f1)" '. + [{name: $n, kind: $k, size: $s, sha256: $h}]' <<<"$files")
}
add "$name-$version-server-linux-x64.tar.gz" server
add "$name-$version-windows-x64-setup.exe" windows-setup
add "$name-$version-windows-x64-portable.zip" windows-portable
add "${name}_${version}_amd64.deb" linux-deb
add "$name-readers_${version}_amd64.deb" linux-readers
add "$name-$version-linux-x64.tar.gz" linux-tar
jq -n --arg v "$version" --argjson u "$updater" --argjson m "$minimum" --argjson f "$files" '{version: $v, updater: $u, minimumProtocol: $m, files: $f}' > "$folder/release.json"
