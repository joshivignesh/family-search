#!/usr/bin/env python3
"""Autonomous orchestrator for the simple-but-detailed Family Search UI plan.

Router -> 3 parallel Ollama specialists -> independent critic -> aggregator ->
versioned artifact. No mid-run questions. Read-only on Docker/VPN.
"""
from __future__ import annotations
import concurrent.futures
import json
import time
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
ART = ROOT / "artifacts" / "phase_26"
ART.mkdir(parents=True, exist_ok=True)
OLLAMA = "http://127.0.0.1:11434/v1/chat/completions"

CONTEXT = {
    "product": "Private family meta-search + Web Agent + agentic memory bundle on Ubuntu Server 24.04 LTS mini PC, Tailscale Serve",
    "current_ui_sections": ["search bar + bangs + lens selector + provider presets/checkboxes (Perplexity/Serper/Both) + AI toggle + curated 10-model picker (4 free first, 6 cheap paid)",
                            "direct answer / cited Markdown synthesis / Smart rerank / Agent with failover label + source chips",
                            "result cards with provider provenance, More context, Why this result, score breakdown",
                            "domain rules, history filters, grouped local browser request log, admin aggregates, OpenSearch guide",
                            "Agentic memory & exported data panel (/api/memory: 110 AGE memories, 11 files, searchable)"],
    "design_goal": "Simple but detailed: one calm screen for daily search, progressive disclosure for power/admin/memory details; no clutter, no mode confusion; every AI output shows actual answering model, attempts, and cited sources; zero keys in UI.",
    "user_preference": "Functional correctness over UI polish; efficient, verifiable progress; plain natural writing; no 'Day 1/Day 2' labels.",
}


def ollama(model: str, prompt: str, max_tokens: int = 8000) -> str:
    body = json.dumps({"model": model, "messages": [{"role": "user", "content": prompt}],
                       "temperature": 0.1, "max_tokens": max_tokens}).encode()
    req = urllib.request.Request(OLLAMA, data=body, headers={"Content-Type": "application/json"}, method="POST")
    with urllib.request.urlopen(req, timeout=180) as r:
        return (json.loads(r.read().decode())["choices"][0]["message"].get("content") or "").strip()


def main():
    specialists = {
        "A_information_architecture": ("deepseek-v4.1-flash:cloud",
            "Design the simple-but-detailed information architecture for this product: primary tabs/view hierarchy, what is visible by default vs progressive disclosure, and exactly where each existing section belongs. <=350 words, concrete section order."),
        "B_interaction_and_trust": ("kimi-k3:cloud",
            "Design the interaction + trust UX: how to make provider selection (Perplexity/Serper/Both), independent AI toggle, curated 10-model picker, Agent failover attribution, cited synthesis and model-only mode unmistakably clear without overwhelming a family user. <=350 words."),
        "C_memory_admin_and_deployment": ("glm-5.3-flash:cloud",
            "Design the UI presentation for agentic memory bundle (/api/memory), history, grouped browser request log, domain rules, admin aggregates, and mini-PC/OS status (Ubuntu Server + OPNsense + Tailscale Serve). Include privacy labels and verification indicators. <=350 words."),
    }
    scratch = {}
    def run(k):
        model, prompt = specialists[k]
        return k, {"model": model, "output": ollama(model, prompt + "\n\nCONTEXT: " + json.dumps(CONTEXT))}
    with concurrent.futures.ThreadPoolExecutor(max_workers=3) as ex:
        for k, v in ex.map(run, specialists):
            scratch[k] = v

    critique = ollama("kimi-k3:cloud",
        "CRITIC (read-only): find 4 concrete UX risks in these plans that would confuse a family user or hide important state "
        "(especially 'why are results identical across models', missing provider key, memory PII, failover honesty). Give ranked fixes. <=200 words.\n\n"
        + json.dumps(scratch)[:10000])

    final = ollama("deepseek-v4.1-flash:cloud",
        "AGGREGATOR: turn the 3 specialist briefs + critic fixes into a concise, actionable HIGH-LEVEL UI PLAN "
        "(<=450 words) with: (1) screen layout / section order, (2) progressive disclosure rules, (3) explicit state badges and labels, "
        "(4) implementation mapping to existing files (index.html, app.js, style.css, /api/*), (5) 3 verification checks. "
        "Use only the evidence below.\n\n" + json.dumps({"specialists": scratch, "critic": critique})[:12000])

    out = {"date": time.strftime("%Y-%m-%dT%H:%M:%S"), "mode": "autonomous_orchestrator", "questions_asked": 0,
           "context": CONTEXT, "specialists": scratch, "critic": critique, "final_plan": final}
    (ART / "ui_plan_v1.json").write_text(json.dumps(out, indent=2))
    print("CRITIC:", critique[:900])
    print("PLAN:", final[:2600])
    print("ARTIFACT:", ART / "ui_plan_v1.json")


if __name__ == "__main__":
    main()
