#!/usr/bin/env bash
# Signs a release. Download release.json from the draft on GitHub, run this, and add release.json.sig to the draft before you publish it.
#   packaging/sign-release.sh <release.json> <file with the private key>
set -euo pipefail
release=${1:?Give the path of release.json} key=${2:?Give the path of the private key}
public=$(dirname "$0")/../src/DeviceRepo.Core/Updates/release-key.pem
pass=(${RELEASE_KEY_PASSWORD:+-passin env:RELEASE_KEY_PASSWORD})
openssl dgst -sha256 -sign "$key" ${pass[@]+"${pass[@]}"} -out "$release.sig" "$release"
# The program has to accept it. The file can hold two keys for a while.
check=$(mktemp -d); trap 'rm -rf "$check"' EXIT
awk -v d="$check" '/BEGIN PUBLIC KEY/ { n++ } n { print > (d "/" n) }' "${RELEASE_PUBLIC_KEY:-$public}"
for k in "$check"/*; do
  if [[ -f $k ]] && openssl dgst -sha256 -verify "$k" -signature "$release.sig" "$release" >/dev/null 2>&1; then echo "Signed. Add $release.sig to the release."; exit 0; fi
done
rm -f "$release.sig"
echo "This key does not belong to the public key in the program, so servers would refuse the release." >&2; exit 1
