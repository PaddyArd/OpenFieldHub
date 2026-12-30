#!/usr/bin/env bash
# Makes the key that signs releases. Run it once, on your own computer.
#   packaging/make-release-key.sh <file for the private key>
# The private key gets a password. Keep it and a copy of it off GitHub. The public key goes into the program, so commit that change.
set -euo pipefail
file=${1:?Say where to keep the private key, for example ~/openfieldhub-release.pem}
public=$(dirname "$0")/../src/DeviceRepo.Core/Updates/release-key.pem
[[ ! -e $file ]] || { echo "$file is there already." >&2; exit 1; }
case "$(cd "$(dirname "$file")" && pwd)/" in "$(cd "$(dirname "$0")/.." && pwd)"/*) echo "Keep the private key outside the repository." >&2; exit 1 ;; esac
umask 077
openssl genpkey -algorithm EC -pkeyopt ec_paramgen_curve:P-256 -aes-256-cbc ${RELEASE_KEY_PASSWORD:+-pass env:RELEASE_KEY_PASSWORD} -out "$file"
# Added below an earlier key, so that versions signed with that one are still accepted. Remove the old one after the next release.
openssl pkey -in "$file" ${RELEASE_KEY_PASSWORD:+-passin env:RELEASE_KEY_PASSWORD} -pubout >> "$public"
echo "The private key is in $file. Commit src/DeviceRepo.Core/Updates/release-key.pem."
