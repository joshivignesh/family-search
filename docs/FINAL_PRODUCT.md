# Family Search — Final Product Specification (2026-12-31)

## What it is
A private, one-installer family meta-search home-server: Perplexity Search API + Google via Serper, rank fusion, per-user domain rules, curated 10-model AI picker, tool-calling Web Agent with cited Markdown answers, local browser request log, Tailscale Serve access, optional NAS overlay, and OPNsense/pfSense firewall + DNS blueprint.

## Curated top-10 model lineup (cheap + high quality, free first)
Verified live on OpenRouter (2026-12-31); price cap `<= $1.0 input / $4.0 output per 1M`, quality-first ranking `0.45 capability + 0.35 cheapness + 0.20 recency + 0.10 proven bonus`, 4 free live-probed models first:

**FREE (4)** — all probed with the real app prompt, 30-day / 6h cache:
- `liquid/lfm-3-1.7b:free`
- `nvidia/nemotron-3.5-super-vl:free` (Agent verified: 11.0s, 10 sources)
- `nvidia/nemotron-3.5-lightning:free` (Agent verified: 14.5s, 8 sources)
- `openrouter/fusion` (knowledge-only verified)

**CHEAP PAID (6)** — all under $0.15/1M input:
- `accounts/fireworks/routers/deepseek-v4p1-flash-1214-flex-spot` ($0.0375 / $0.30)
- `thinkingmachines/inkling-2-mini` ($0.02475 / $0.099) — Agent verified 3.9s, 8 citations
- `tencent/hy4.1-flash` ($0.035 / $0.1405)
- `mistralai/mistral-5-nano` ($0.042 / $0.12)
- `deepseek/deepseek-v4.1-flash-1214` ($0.15 / $0.60)
- `nvidia/nemotron-3-super-120b-a12b` ($0.075 / $0.40) — **best paid Nemotron**, Agent verified 5.7s, 8 citations

Nemotron variants `nemotron-3.5-super-vl` (paid), `nemotron-3.5-lightning` (paid), `nemotron-3-ultra-550b-a55b` (paid) were tested and fell back in agent mode; their **free** variants are included instead.

## Automatic model failover (`src/ModelFailover.cs`)
If the selected model fails (HTTP 429/5xx, timeout, empty/reasoning-only answer, bad JSON, transport error), `/api/agent`, `/api/summarize` and `/api/rerank` automatically try the next cheap high-quality candidate, up to `MaxAttempts = 4`, under an aggregate 60–90s timeout budget. Response always reports the **actual answering model** (`modelId`, `attempts`, `Failover: N models tried; answered by ...`). Child-role allowlists are respected.

Chain: `inkling-2-mini` → `nemotron-3-super-120b-a12b` → `deepseek-v4.1-flash-1214` → `qwen4-35b-a3b` → `nemotron-3.5-super-vl:free` → `nemotron-3.5-lightning:free`.

Verified: selecting failing `liquid/lfm-3-1.7b:free` for Agent automatically answered via `thinkingmachines/inkling-2-mini` (attempts=2, 10 sources) and the UI label shows `failover (2 models tried)`.

## Installer & deployment
One entrypoint `python3 install.py` (Python 3 stdlib) for Linux, Windows, and OpenWrt edge:
`--check`, `--dry-run`, `--with-nas`, `--with-tailscale`, `--with-memory-bundle`, `--edge-host-ip`, `--egress-check`, `--rollback`.
- **Agentic memory + data export:** `python3 scripts/export_memory_bundle.py` exports 107 AGE memories, project/summary memory, lessons, handover/docs and search app data (catalog cache, model probes) into `bundle/` (336 KB, secret-redacted, no `.env`). `install.py --with-memory-bundle` enables `docker-compose.memory.yml` mounting `./bundle:/app/.data/memory-bundle:ro`. The search UI shows **Agentic memory & exported data** (`/api/memory`, searchable, identity-gated) so both the search feature/data and agentic memory travel together to the new mini PC.
- App stack: Docker Compose (.NET 10 loopback `127.0.0.1:5080` + pgvector Postgres), optional `docker-compose.nas.yml` (Samba + AdGuard Home bound to LAN IP only).
- OpenWrt edge: Tailscale + DNS only, no Docker/.NET on router.
- Tailscale Serve URL: `https://<host>.<tailnet>.ts.net` (no `:5080`), injects `Tailscale-User-Login` identity; add `https://<host>.<tailnet>.ts.net/?q=%s` as default search engine on desktop/Android or bookmark on iOS.
- Security: atomic `0600` `.env`, random DB password, journaled rollback, loopback bind guard, no `.env` backups, Windows `icacls`.
- Full NAS + OPNsense/pfSense VLAN/firewall/DNS blueprint: `docs/DEPLOYMENT_FINAL.md`.
- Indian-IP honesty: no tunnel-free method; India Tailscale exit node or India-hosted reverse proxy only (`python3 install.py --egress-check` reports actual country).

## Verification ledger
- `.NET build`: 0 warnings / 0 errors; `node --check app.js`: pass; `py_compile install.py`: pass.
- Installer dry-run host+NAS+Tailscale and edge, compose config, rollback: pass.
- Live API probes: all 4 free knowledge-only; Agent verified for Inkling, Nemotron-120B, Nemotron free variants, openrouter/fusion; failover verified end-to-end.
- Ollama cloud swarm + independent security/correctness critic loops closed: functional rollback, 0600 atomic env, loopback guard, aggregate failover budgets, honest attribution.
- Not yet verified on real hardware: Windows host run, OpenWrt device run, Docker daemon `up`, OPNsense/pfSense UI config, India exit node.

## Artifacts
- `artifacts/phase_20/ollama_swarm_spec.json`
- `artifacts/phase_21/cheap_high_quality_models.json`
- `artifacts/phase_22/final_product_and_failover.json`
