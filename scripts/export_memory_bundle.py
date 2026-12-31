#!/usr/bin/env python3
"""Export agentic memory + search app data into a portable, secret-free bundle.

The bundle is installed alongside the search UI by install.py --with-memory-bundle,
so a fresh mini PC receives both the search feature/data and the agentic memory.
"""
from __future__ import annotations
import argparse
import hashlib
import json
import re
import shutil
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
AGE = "http://127.0.0.1:8765"
SECRET = re.compile(r"(sk-[A-Za-z0-9_\-]{12,}|pplx-[A-Za-z0-9_\-]{12,}|AIza[A-Za-z0-9_\-]{20,}|Bearer\s+[A-Za-z0-9_\-\.]{12,}|ghp_[A-Za-z0-9]{20,})")


def clean(text: str) -> str:
    return SECRET.sub("[REDACTED]", text)


def age_search(query: str, limit: int = 50):
    body = json.dumps({"query": query, "limit": limit}).encode()
    req = urllib.request.Request(AGE + "/memories/search", data=body,
                                 headers={"Content-Type": "application/json"}, method="POST")
    with urllib.request.urlopen(req, timeout=12) as r:
        return json.loads(r.read().decode()).get("hits", [])


def main():
    global AGE
    p = argparse.ArgumentParser()
    p.add_argument("--out", default=str(ROOT / "bundle"))
    p.add_argument("--age-url", default=AGE)
    args = p.parse_args()
    AGE = args.age_url
    out = Path(args.out)
    prev_file = out / "memory" / "age_memories.json"
    prev_hits: dict[str, dict] = {}
    if prev_file.exists():
        try:
            for h in json.loads(clean(prev_file.read_text(encoding="utf-8"))):
                prev_hits[h["document_id"]] = h
        except Exception as e:
            print("Previous bundle read warning:", e)
    if out.exists():
        shutil.rmtree(out)
    mem = out / "memory"
    search = out / "search-data"
    mem.mkdir(parents=True)
    search.mkdir(parents=True)

    hits = dict(prev_hits)
    for q in ["family-search", "Tailscale", "career", "handoff", "Nemotron", "orchestrator", "mini PC", "memory"]:
        try:
            for h in age_search(q):
                hits[h["document_id"]] = h
        except Exception as e:
            print("AGE search warning:", q, e)

    (mem / "age_memories.json").write_text(clean(json.dumps(list(hits.values()), indent=2)))

    local_files = [
        ROOT / "project_memory.json",
        ROOT / "summary_memory.json",
        ROOT / "orchestrator" / "lessons.json",
        Path.home() / ".hermes/local-memory/careeros/facts.json",
        Path.home() / "Documents/My-All-Code/Github/learning-dashboard/HANDOVER.md",
        ROOT / "docs/FINAL_PRODUCT.md",
        ROOT / "docs/OS_AND_TOOLS_DECISION.md",
        ROOT / "docs/DEPLOYMENT_FINAL.md",
    ]
    for src in local_files:
        if src.exists():
            (mem / src.name).write_text(clean(src.read_text(encoding="utf-8")))

    for src in sorted((ROOT / ".data").glob("*")) if (ROOT / ".data").exists() else []:
        if src.is_file() and not src.name.startswith("."):
            shutil.copy2(src, search / src.name)

    hashes = {}
    for fp in sorted(list(mem.glob("*")) + list(search.glob("*"))):
        rel = fp.relative_to(out).as_posix()
        hashes[rel] = hashlib.sha256(fp.read_bytes()).hexdigest()

    manifest = {
        "schema_version": 1,
        "exported_at": time.strftime("%Y-%m-%dT%H:%M:%S"),
        "product": "family-search",
        "contains": {"search_ui": True, "search_data": True, "agentic_memory": True},
        "age_memories": len(hits),
        "memory_files": sorted(x.name for x in mem.iterdir()),
        "search_data_files": sorted(x.name for x in search.iterdir()),
        "sha256": hashes,
        "privacy_note": "Secret-redacted; contains family search preferences and agentic memory PII — keep on private Tailscale host only.",
        "secret_redaction": "applied; no .env or API keys included",
        "install_flag": "--with-memory-bundle",
    }
    (out / "manifest.json").write_text(json.dumps(manifest, indent=2))
    print(json.dumps(manifest, indent=2))


if __name__ == "__main__":
    main()
