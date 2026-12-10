#!/usr/bin/env python3
"""Compara dos SBOM CycloneDX y muestra dependencias añadidas, eliminadas y actualizadas (Markdown).
Uso: sbom-diff.py base.cdx.json head.cdx.json  → exit 0 siempre; escribe sbom-diff.json"""
import json, sys

def load(path):
    comps = json.load(open(path)).get("components", [])
    out = {}
    for c in comps:
        purl = c.get("purl", "")
        if not purl.startswith(("pkg:nuget", "pkg:npm")):
            continue
        key = purl.split("@")[0]
        out[key] = c.get("version", "")
    return out

base, head = load(sys.argv[1]), load(sys.argv[2])
added = sorted(k for k in head if k not in base)
removed = sorted(k for k in base if k not in head)
updated = sorted(k for k in head if k in base and head[k] != base[k])

print("### 📦 Cambios de dependencias (SBOM base vs PR)")
print(f"\nComponentes: {len(base)} → **{len(head)}**\n")
if not (added or removed or updated):
    print("Sin cambios de dependencias.")
for title, keys, fmt in (
    ("➕ Añadidas", added, lambda k: f"`{k}` {head[k]}"),
    ("➖ Eliminadas", removed, lambda k: f"`{k}` {base[k]}"),
    ("⬆️ Actualizadas", updated, lambda k: f"`{k}` {base[k]} → {head[k]}"),
):
    if keys:
        print(f"\n**{title} ({len(keys)})**\n")
        for k in keys:
            print(f"- {fmt(k)}")

json.dump({"added": {k: head[k] for k in added}, "removed": {k: base[k] for k in removed},
           "updated": {k: [base[k], head[k]] for k in updated}}, open("sbom-diff.json", "w"), indent=2)
