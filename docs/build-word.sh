#!/usr/bin/env bash
# Makes docs/word/*.docx from the Markdown guides. Needs pandoc, and Python with python-docx.
set -euo pipefail
cd "$(dirname "$0")"
work=$(mktemp -d)
trap 'rm -r "$work"' EXIT
pandoc -o "$work/reference.docx" --print-default-data-file reference.docx
python3 word-style.py reference "$work/reference.docx"
# Links between the guides lead to the Word files.
cat > "$work/links.lua" <<'LUA'
function Link(link) link.target = link.target:gsub("%.md$", ".docx"); return link end
LUA
mkdir -p word
for guide in project-overview server-guide user-guide developer-guide; do
  pandoc "$guide.md" -o "word/$guide.docx" --reference-doc="$work/reference.docx" --lua-filter="$work/links.lua" --toc --toc-depth=2 --syntax-highlighting=none 2>/dev/null \
    || pandoc "$guide.md" -o "word/$guide.docx" --reference-doc="$work/reference.docx" --lua-filter="$work/links.lua" --toc --toc-depth=2 --no-highlight
  python3 word-style.py finish "word/$guide.docx"
done
