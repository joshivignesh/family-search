#!/usr/bin/env python3
"""Autonomous final verification + self-learning cycle for family-search.

No interactive questions. Runs deterministic gates, an independent Ollama critic,
applies accepted lesson updates, and writes a versioned audit artifact + handoff.
Does NOT mutate Docker services or VPN state (guardrails: confirmation required).
"""
from __future__ import annotations
import json
import re
import subprocess
import sys
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ART = ROOT / "artifacts" / "phase_25"
ART.mkdir(parents=True, exist_ok=True)
LESSONS = ROOT / "orchestrator" / "lessons.json"
BASE = "http://127.0.0.1:5080"


def sh(cmd: str, timeout: int = 120):
    r = subprocess.run(cmd, shell=True, cwd=ROOT, capture_output=True, text=True, timeout=timeout)
    return {"cmd": cmd, "rc": r.returncode, "ok": r.returncode == 0,
            "out": (r.stdout + r.stderr).strip()[:600]}


def get(path: str):
    with urllib.request.urlopen(BASE + path, timeout=20) as r:
        return json.loads(r.read().decode())


def critic(evidence: str) -> str:
    body = json.dumps({"model": "kimi-k3:cloud", "messages": [{"role": "user", "content":
        "INDEPENDENT CRITIC (read-only): identify up to 5 concrete HIGH/MEDIUM gaps remaining before "
        "installing this product on a new always-on mini PC with Indian broadband + agentic memory bundle. "
        "Focus: installer correctness, secrets, offline behavior, failover honesty, memory portability. "
        "Be specific, <=200 words.\n\n" + evidence[:9000]}], "max_tokens": 8000}).encode()
    req = urllib.request.Request("http://127.0.0.1:11434/v1/chat/completions", data=body,
                                 headers={"Content-Type": "application/json"}, method="POST")
    with urllib.request.urlopen(req, timeout=180) as r:
        return (json.loads(r.read().decode())["choices"][0]["message"].get("content") or "").strip()


def main():
    gates = {}
    gates["dotnet_build"] = sh("/home/vignesh/.dotnet/dotnet build src/FamilySearch.csproj -c Release --nologo")
    gates["node_check"] = sh("node --check wwwroot/app.js")
    gates["py_compile"] = sh("python3 -m py_compile install.py scripts/export_memory_bundle.py orchestrator/self_learning_swarm.py")
    gates["bash_check"] = sh("bash -n install.sh scripts/setup-tailscale.sh")
    gates["compose_full"] = sh("docker compose -f docker-compose.yml -f docker-compose.nas.yml -f docker-compose.memory.yml config >/dev/null")
    gates["compose_min"] = sh("docker compose -f docker-compose.yml config >/dev/null")
    gates["installer_check"] = sh("python3 install.py --check")
    gates["host_dry_run"] = sh("python3 install.py --dry-run --non-interactive --with-nas --with-tailscale --with-memory-bundle")
    gates["edge_dry_run"] = sh("python3 install.py --dry-run --mode edge --edge-host-ip 192.168.1.50")
    gates["rollback_noop"] = sh("python3 install.py --rollback")
    gates["secret_scan"] = sh("grep -rEn 'sk-[A-Za-z0-9_-]{12,}|pplx-[A-Za-z0-9_-]{12,}|AIza[A-Za-z0-9_-]{20,}|ghp_[A-Za-z0-9]{20,}' bundle/ ; test $? -eq 1")
    gates["dockerfile_static"] = sh("grep -q 'HEALTHCHECK' Dockerfile && grep -q 'USER' Dockerfile && grep -q 'curl' Dockerfile")
    gates["installer_parity"] = sh("grep -q 'exec python3 install.py' install.sh && grep -q 'install.py' install.ps1")
    gates["bundle_integrity"] = sh("python3 -c \"import json,hashlib,pathlib; m=json.loads(pathlib.Path('bundle/manifest.json').read_text()); assert m['schema_version']==1; assert all(hashlib.sha256((pathlib.Path('bundle')/k).read_bytes()).hexdigest()==v for k,v in m['sha256'].items())\"")

    api = {}
    for name, path in [("health", "/api/health"), ("models", "/api/models"),
                       ("memory", "/api/memory"), ("history", "/api/history")]:
        try:
            d = get(path)
            summary: dict[str, object] = {"ok": True}
            if name == "models": summary["top10"] = len(d.get("top10", []))
            if name == "memory": summary["installed"] = d.get("installed"); summary["files"] = len(d.get("entries", [])); summary["ageMemories"] = d.get("ageMemories")
            if name == "history": summary["events"] = len(d.get("events", []))
            api[name] = summary
        except Exception as e:
            api[name] = {"ok": False, "error": str(e)}

    manifest = json.loads((ROOT / "bundle" / "manifest.json").read_text())
    verdict = {"all_gates_pass": all(g["ok"] for g in gates.values()),
               "all_api_pass": all(v.get("ok") for v in api.values()),
               "secret_free": gates["secret_scan"]["ok"],
               "bundle_has_search_ui_and_memory": manifest["contains"] == {"search_ui": True, "search_data": True, "agentic_memory": True}}

    evidence = json.dumps({"gates": {k: v["ok"] for k, v in gates.items()}, "api": api,
                           "manifest": manifest, "os_decision": "Ubuntu Server 24.04 LTS host + OPNsense x86 bare-metal router",
                           "installer": "install.py + install.sh + install.ps1 delegated; --with-memory-bundle"})[:9000]
    try:
        review = critic(evidence)
    except Exception as e:
        review = "critic unavailable: " + str(e)

    lessons = json.loads(LESSONS.read_text()) if LESSONS.exists() else []
    lesson = {"date": time.strftime("%Y-%m-%d"), "phase": 25,
              "lesson": "Unify OS-specific installers by delegating to one Python installer; export agentic memory + search data as a secret-free compose overlay so both travel with the search UI; keep Docker/VPN mutation confirmation-gated.",
              "verified_by": "phase_25 autonomous gates + critic",
              "gates_pass": verdict["all_gates_pass"]}
    lessons.append(lesson)
    LESSONS.write_text(json.dumps(lessons, indent=2))

    out = {"date": time.strftime("%Y-%m-%dT%H:%M:%S"), "mode": "autonomous", "questions_asked": 0,
           "gates": gates, "api": api, "manifest": manifest, "verdict": verdict,
           "critic": review, "self_learning_lessons": len(lessons)}
    (ART / "autonomous_final_audit.json").write_text(json.dumps(out, indent=2))
    print("VERDICT", json.dumps(verdict))
    print("GATES", {k: v["ok"] for k, v in gates.items()})
    print("API", api)
    print("CRITIC", review[:1200])
    print("ARTIFACT", ART / "autonomous_final_audit.json")
    if not (verdict["all_gates_pass"] and verdict["all_api_pass"] and verdict["secret_free"]):
        sys.exit(1)


if __name__ == "__main__":
    main()
