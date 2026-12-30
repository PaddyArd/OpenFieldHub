#!/usr/bin/env bash
# Prints the section of a version from CHANGELOG.md.
set -euo pipefail
awk -v head="## $1," 'index($0, head) == 1 { on = 1; next } /^## / { on = 0 } on' "$(dirname "$0")/../CHANGELOG.md" | sed '/./,$!d'
