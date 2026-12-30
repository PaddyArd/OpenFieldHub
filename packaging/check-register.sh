#!/usr/bin/env bash
# Fails if the program changed between two commits and the change register did not.
#   packaging/check-register.sh origin/main HEAD
set -euo pipefail
cd "$(dirname "$0")/.."
changed=$(git diff --name-only "$1...$2")
program=$(grep -E '^(src/|packaging/|Dockerfile$|docker-compose\.yml$)' <<<"$changed" || true)
if [[ -n $program ]] && ! grep -qx 'CHANGELOG.md' <<<"$changed"; then
  echo "The program changed, but CHANGELOG.md did not. Add an entry under 'Not released yet', or label the pull request 'no-register'."
  echo "$program"
  exit 1
fi
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)
grep -q "^## ${version//./\\.}," CHANGELOG.md || { echo "CHANGELOG.md has no section for version $version, which is in Directory.Build.props."; exit 1; }
echo "The change register is up to date."
