#!/usr/bin/env bash
# Builds the DocFX API reference into docs/_site, then (optionally) imports it into tf-corra-docs:
#   docs/build.sh                                   # build only
#   docs/build.sh ../tf-corra-docs latest           # build + scripts/import_reference.sh net latest docs/_site
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
cd "$here/.."
dotnet tool restore >/dev/null
rm -rf docs/_site docs/api/*.yml docs/api/.manifest
dotnet docfx docs/docfx.json
# Parent namespaces with no types of their own (Corra.Extensions, Corra.Extensions.NETCore) are linked from
# the namespace breadcrumb but have no page: write a small page that points to their child namespaces.
python3 - "$here/_site/api" <<'PY'
import re, sys, pathlib
api = pathlib.Path(sys.argv[1])
pages = {p.name for p in api.glob("*.html")}
missing = set()
for p in api.glob("*.html"):
    for href in re.findall(r'href="(Corra[\w.]*\.html)"', p.read_text(encoding="utf-8")):
        if href not in pages:
            missing.add(href)
for name in sorted(missing):
    ns = name[:-5]
    children = sorted(c for c in pages if c.startswith(ns + ".") and c[len(ns) + 1:-5].count(".") == 0 or c == ns + ".NETCore.Setup.html")
    links = "".join(f'<li><a href="{c}">{c[:-5]}</a></li>' for c in children if c.startswith(ns + "."))
    (api / name).write_text(f'<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>Namespace {ns}</title></head>'
                            f'<body><h1>Namespace {ns}</h1><ul>{links}</ul></body></html>', encoding="utf-8")
    print("namespace page", name)
PY
if [ $# -ge 1 ]; then
  "$1/scripts/import_reference.sh" net "${2:-latest}" "$here/_site"
fi
