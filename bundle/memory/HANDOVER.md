### 2026-12-31 phase 26 — orchestrated high-level UI plan
- Ran `orchestrator/ui_plan_swarm.py` (3 Ollama specialists + critic + aggregator) -> `docs/UI_PLAN.md`, `artifacts/phase_26/ui_plan_v1.json`.
- Layout: Search (default) + Insights, Power drawer (history/local request log/domain rules), System drawer (agentic memory first, admin aggregates, OS/OpenSearch). Progressive disclosure + honesty badges (actual answering model, failover/no-charge, same-answer chip, unavailable provider lock). Implementation queued as phase 27.

### 2026-12-31 pre-restart state (system update + reboot)
- Repos clean: family-search `31a61a0`, learning-dashboard `8d39378`. Dev app on `127.0.0.1:5080` (proc_f0b611967848) dies on reboot; restart via `python3 install.py` wrapper or dotnet Release dll with `.env`.
- Docker untouched (snapshot `~/.hermes/backups/2026-12-31/docker-rehearsal/`); isolated rehearsal awaiting explicit confirmation, commands in `artifacts/phase_25/autonomous_final_audit.json`.
- Bundle `bundle/` = 109 AGE memories + 11 files, SHA256-verified, secret-free. Next after reboot: verify `/api/health` + `/api/memory`; real mini PC install pending hardware.

### 2026-12-31 phase 25 — autonomous final audit (no interruptions)
- Unified `install.sh` and `install.ps1` to delegate to `install.py`; added `--export-memory`, SHA256 bundle integrity (`schema_version: 1`), installer parity gate.
- Built `orchestrator/autonomous_run.py` (autonomous gates + Ollama critic + self-learning lesson). 14/14 gates pass, 4/4 API pass, secret-free bundle; artifact `artifacts/phase_25/autonomous_final_audit.json`.
- Documented secrets bootstrap + flaky broadband resilience in `docs/DEPLOYMENT_FINAL.md`. Remaining: real bare-metal mini PC install / forced-failure rollback drill (requires explicit Docker confirmation here).

### 2026-12-31 phase 24 — agentic memory + search data exported with installer
- `scripts/export_memory_bundle.py` -> `bundle/` (336 KB, secret-redacted): 107 AGE memories + project/summary memory + lessons + handover/docs + search app data (catalog cache, model probes).
- `install.py --with-memory-bundle` adds `docker-compose.memory.yml` (`./bundle:/app/.data/memory-bundle:ro`); search UI shows **Agentic memory & exported data** (`/api/memory`, searchable/identity-gated). Verified API (11 files, OPNsense query filter) and browser panel.

### 2026-12-31 autonomous self-learning orchestrator + OS/tools decision
- Built `orchestrator/self_learning_swarm.py` (Ollama cloud swarm + deterministic scorecard + critic + `orchestrator/lessons.json` self-learning). Run output `artifacts/phase_23/autonomous_os_plan.json`, decision doc `docs/OS_AND_TOOLS_DECISION.md`.
- Winners: host Ubuntu Server 24.04 LTS (0.941 vs Debian 0.934); firewall OPNsense x86 (0.849 vs pfSense 0.762) on separate bare-metal box (critic rejected virtualizing OPNsense beside Docker/NAS on N100 8GB); Suricata IDS only, WireGuard, Unbound + AdGuard, Tailscale Serve for CGNAT, ZFS/Samba NAS.

### 2026-12-31 FINAL PRODUCT — Nemotron evaluation + automatic failover
- Tested 3 paid Nemotron variants + free variants: paid winner `nvidia/nemotron-3-super-120b-a12b` ($0.075/$0.40, 5.7s, 8 cites); free winners `nemotron-3.5-super-vl:free` (10 cites) and `nemotron-3.5-lightning:free` (8 cites). 3 paid variants fell back and were excluded.
- Added `src/ModelFailover.cs`: automatic retry up to 4 cheap high-quality models on failure/slow/hallucination/empty answer; 60–90s aggregate budgets; honest `attempts` + `Failover: N models tried; answered by <model>` attribution; child allowlist respected. Verified failover end-to-end (liquid free -> inkling-2-mini, attempts=2, 10 sources) and in browser.
- Final top-10: 4 free + fireworks deepseek flex-spot, inkling-2-mini, tencent hy4.1-flash, mistral-5-nano, deepseek-v4.1-flash-1214, nemotron-3-super-120b-a12b.
- Final docs: `docs/FINAL_PRODUCT.md` + `docs/DEPLOYMENT_FINAL.md` + unified `install.py`. History cleared after verification. Artifact `artifacts/phase_22/final_product_and_failover.json`.

### 2026-12-31 cheap high-quality model ranking
- Reweighted ModelCatalog Efficiency to 0.45 capability + 0.35 cheapness + 0.20 recency + 0.10 proven cheap/high-quality bonus; `thinkingmachines/inkling-2-mini` ($0.02475/$0.099) now in top-10 paid, browser Agent verified (8 citations, no error). History cleared after verification. Artifact `artifacts/phase_21/cheap_high_quality_models.json`.

### 2026-12-30 unified installer + Ollama swarm (final product base)
- Ran Ollama cloud swarm (`deepseek-v4.1-flash:cloud`, `kimi-k3:cloud`, `glm-5.3-flash:cloud`, `kimi-k2.7-code:cloud`) -> `artifacts/phase_20/ollama_swarm_spec.json`.
- Added `install.py` (Python stdlib, Linux/Windows host + OpenWrt edge, `--check/--dry-run/--with-nas/--with-tailscale/--rollback/--egress-check`), `docker-compose.nas.yml`, `docs/DEPLOYMENT_FINAL.md`.
- Security critic closure: functional journaled undo, atomic 0600 .env (no .env backups, Windows icacls), loopback bind guard, strict IPv4 + reachability probe.
- Indian IP: no tunnel-free method; India Tailscale exit node / India VPS proxy; `--egress-check` observed UK IP.
- Verified: py_compile, dry-run host/edge, compose config, .NET build 0 warnings. Unverified: real Windows/OpenWrt runs, Docker daemon up, OPNsense/pfSense UI, India exit node.

### Tomorrow (Tailscale continuation)
- Capture exact `tailscale serve status` URL on the Serve host and verify per-device `Tailscale-User-Login` -> allowlisted role (`/api/identity`) plus child/member segregation from a second device.
- Confirm default search engine / OpenSearch URL `https://<host>.<tailnet>.ts.net/?q=%s` on desktop Chrome/Edge/Firefox, Android Chrome, iOS Safari bookmark.
- Same `scripts/setup-tailscale.sh` flow later on the mini PC (Ubuntu Server 24.04 LTS / Debian 13 + Docker Compose).
- Unverified ledger: Docker build/HEALTHCHECK, Postgres/RLS + AGE mirror, Brave/SerpApi key.

## 2026-12-30 family-search fresh start + Tailscale handoff

- Cleared all search results: `.data/history.json` + browser request log deleted (backup `~/.hermes/backups/2026-12-29/family-search/history.json.bak`); catalog cache and model probes kept. `/api/history` count=0 verified.
- History rows distinguish provider links from the AI model; 'Answer with model' button renders markdown answers; free models 4/4 knowledge-only, 2/4 agent (openrouter/fusion + nvidia/nemotron-3.5-super-vl).
- Added Tailscale Serve identity support (`Tailscale-User-Login`, RFC2047 decode, 403 for non-allowlisted) and README device-browser setup (`https://<host>.<tailnet>.ts.net/?q=%s`, no `:5080`).
- Next: run `curl -fsSL https://tailscale.com/install.sh | sh`, `sudo tailscale up`, `bash scripts/setup-tailscale.sh`, `tailscale serve status` on this laptop (same on mini PC later), then test from another signed-in device. Tailscale CLI not installed here; sudo needs Vignesh's password.
- Tailscale Serve access confirmed by Vignesh on 2026-12-29 (working as expected from other device); tailscale CLI is not installed on this dev laptop, so agent-side `tailscale serve status` was not inspectable.
- Unverified: Docker build/HEALTHCHECK, Postgres/RLS + AGE mirror, Brave/SerpApi key.

## 2026-12-27 agent formatting + free-model bounds

- Added safe renderMarkdown() (headings, bold, bullets, tables, code) + clickable [n] citation links to global source URLs; DeepSeek browser check: 4 steps, 5 headings, 29 bold, 7 lists, 10 sources, no flat dump.
- WebAgent bounded to 2 tool rounds (1 for :free), 55s timeout, archive/duplicate title suppression, <=8 citations, max_tokens 1500 finalization; UI shows progress and honest 502 errors (api() handles PascalCase Message).
- Free-model reality: recursive/flint-v1.1:free and prime-intellect/intellect-4:free are slow or reasoning-only on OpenRouter for multi-step agent calls (50-55s / 502); use DeepSeek Flash or Fireworks routers for Agent mode, free models for knowledge-only.
- Evidence artifacts/phase_14/agent_content_cleaning_v1.json; AGE memory (next line); persistent MEMORY.md updated.

## 2026-12-27 agent-mode update

- User corrected: VS Code DeepSeek gave current .NET 11 version table because the IDE agent ran 8 steps (2 MCP web searches + local dotnet --info), not from model weights.
- Added src/WebAgent.cs + POST /api/agent + #agentBtn: selected top-10 model calls web_search itself (backed by Perplexity/Serper), up to 3 rounds, forced final answer, global source numbering, 10/min LLM limiter; HTTP 200 and browser verified with "give me latest details on dotnet and versions" (6 searches, 10 sources, matched .NET 11.0.1 / 10.0.16 Dec 8 2026).
- Knowledge-only mode (#modelOnlyBtn, /api/summarize knowledgeOnly:true) remains for explicitly ungrounded topic answers.
- Evidence artifacts/phase_13/agent_tool_use_v1.json; AGE memory (next line); persistent MEMORY.md updated (2157/2200).

## 2026-12-27 end-of-session update (family-search)

- Repo: /home/vignesh/Documents/My-All-Code/Github/family-search, branch main, live server on http://127.0.0.1:5080 (PID via fuser 5080/tcp), .env has PERPLEXITY_API_KEY + OPENROUTER_API_KEY + FIREWORKS_API_KEY [REDACTED]; SERPER_API_KEY/SERPAPI_API_KEY/BRAVE_API_KEY absent.
- Latest verified commits: 3291067 (compressed excerpts + safe links), 6776ebb (en-us Microsoft Learn normalization), 53a32e5 (cycle-2 critique closure). Pending commit: knowledge-only model mode (Summarizer.AnswerFromKnowledgeAsync + /api/summarize knowledgeOnly + #modelOnlyBtn), verified HTTP 200 and browser.
- Two critique cycles (deleg_7041aa2a, deleg_7ac41519) closed: SnippetComposer <=320 char query-focused excerpts, score-parts honesty, safeHref/SafeUrl, atomic history save + corrupt quarantine, history snapshots snippet-only (235KB -> 9KB), reasoning leak blocked, neutral info banner. Evidence artifacts/phase_11/critique_loop_v3.json; AGE memories 29da4295, 2f135227, 82e9dffa (scope careeros).
- Brave API registration 'Unknown Error': official FAQ cause = special characters (&, ', .) in name/company fields; credit card required to activate plan. SerpApi alternative: Hermes plugin (`hermes plugins install serpapi` + config web.search_backend/extract_backend) fixes Hermes search-only web_extract; family-search .NET app needs direct SerpApiProvider (google_light organic_results), $25/1k vs Serper/Perplexity $1/1k, free 250/mo.
- Tomorrow: commit knowledge-only mode, optionally add SerpApiProvider or BraveProvider once user gets a key, install mini-PC with Ubuntu Server 24.04 + Docker Compose + Tailscale Serve; Postgres/RLS + Docker build remain unverified.

# Handover — CareerOS (2026-12-10, end of session)

Branch `main`. All content work through 2026-12-10 (FDE Post 17) is committed — see *What shipped today*.
The only dirty paths are the tracked `outputs/v2/*.sqlite` runtime databases, which churn on every app run
(see [Repo hygiene](#repo-hygiene); the `git rm --cached` decision is still open).
Everything below was verified on this machine.

## 2026-12-25 end-of-session update (read this first; body below is 2026-12-10)

- **CareerOS today:** AGE scope `careeros` holds the 2026-12-25 Daily Companion pack **"Rate limiting & throttling"** (`careeros/companion/2026-12-25.md`, `careeros/library/companion-2026-12-25.html`, lab README + `Program.cs`, `careeros/diagrams/2026-12-25-arch.drawio`, run-memories). Topic connects directly to the 30 req/min per-user limiter shipped in `family-search` today.
- **Still uncommitted** in `learning-dashboard`: dashboard rebuild (532 pages, 533 search entries, vendored pdf.js, Daily Companion, inline drawio SVG) plus AI-500/FDE lesson updates. Commit before starting tomorrow's work.
- **Portfolio / DI:** portfolio source `fe8886f`, live `0bd3c79`; DI `99e84ff` (28 tests, POST /documents/model-analysis); CV has 4 inferred Arcadis bullets pending user review.
- **family-search** (new project, public `joshivignesh/family-search`, commit `c3a7c07`): CareerOS-style orchestration + mandatory post-QA improvement loop ran to Phase 5, quality 0.87 → 0.92; demo live on `http://127.0.0.1:5080`. Full state and tomorrow's next steps in `~/.hermes/local-memory/careeros/facts.json` (`family_search_state_2026_12_25`) and AGE scope `family-search`.
- **Global approach confirmed by user:** `agentic-orchestration` skill + `references/improvement-loop.md` for all implementations.

## TL;DR — where things stand

- **CareerOS** is a static dashboard: `careeros/index.html` + 526 pages in `careeros/library/`.
  Serve the repo root and open `/careeros/` (currently `http://127.0.0.1:8510/careeros/index.html`, HTTP 200;
  a throwaway server for this session also ran `python3 -m http.server 8080 --directory careeros`).
- **Navigation is now an app shell**: grouped sidebar (Start · Learning · Practice · Library · Tools),
  collapsible Tracks submenu, per-track module subnav, breadcrumb topbar, ⌘/Ctrl+K command palette,
  off-canvas drawer below 1025px.
- **Every piece of content has a menu path**: 5 tracks / 37 modules / 232 lessons / 192 Q&A banks &
  labs / 526 library pages. Audit re-run 2026-12-10: 0 unreachable lessons, 0 unreachable extras, every
  internal link resolves.
- **AI-500** was on disk but had no menu; it is now a first-class track (5 modules, 14 lessons).
- **Search index rebuilt 2026-12-10**: 425 entries (424 lessons + 1 PDF), 0 broken targets.
- **AI FDE** has a complete 35-week execution plan. **Phase 1 (1–3), Phase 2 (4–7) and Phase 3
  Posts 8–11 are complete** (lesson + Q&A bank + lab each), so **Phase 3 is closed**; Phase 4 starts at
  Posts 12–14 are complete (ReAct agents, LangGraph, multi-agent); Post 15 (`fde04t04`, MCP servers) is next.
- **Phase 5 Post 17 (`fde05t01`, LLM evaluation engineering) landed early** on 2026-12-10 — lesson only, no
  Q&A bank or lab yet, and Posts 15–16 are still missing, so the phase is *not* closed.
- **AI / ML gained module `a4` (AI System Design)**: 5 topics / 15 pages — framework, serving economics,
  datasets, measurement traps, permission-aware retrieval. Every lab is stdlib-only and reproducible from
  its published listings; the O'Reilly and DesignGurus courses are cited as further reading, not copied.

## Run it

```bash
cd /home/vignesh/Documents/My-All-Code/Github/learning-dashboard

# rebuild the static dashboard (index.html + every library page)
.venv/bin/python careeros/build_careeros.py

# rebuild the unified search index (markdown + PDFs; needs pymupdf)
.venv/bin/python careeros/build_search_index.py

# serve the repo root, then open http://127.0.0.1:8510/careeros/index.html
python3 -m http.server 8510
```

The three Streamlit apps are separate (`run_all_apps.py`, or `./start_all.sh`):
Dashboard 8501 · LinkVault 8502 · AI Hub 8505. `stop_all.sh` frees those ports.

## Drafting workflow — sonar-pro generates, I verify (adopted Post 12)

**Division of labour:** sonar-pro writes every draft. This session briefs, verifies, fixes, wires and
reports; it does not author lesson prose.

### Call shape (per Perplexity's own prompt guide)
Standing rules go in the **system message**; the specific task goes in the **user message**. Their docs
warn that instructions are re-read on every turn, so bloat compounds, and that specificity in the user
turn drives retrieval quality. Keeping the two separate measurably improved output: on the same section,
the split form produced 270 completion tokens and correctly stated that "tokens" are word counts, while
the single-blob form used 279 tokens and invented "a token is one unit of model input or output",
contradicting the facts it was given.

- Reusable system brief: role, voice, explain-before-naming order, evidence rules, accuracy rules
  (never imply a framework was run), renderer limits (no LaTeX).
- User brief: section to write, word budget, the exact facts that may be used, and explicit
  "no other numbers" instruction.
- Prefer request parameters over prose for retrieval constraints (`search_domain_filter`,
  `search_recency_filter`, `web_search_options`); use `response_format` when the shape must be
  machine-parsed. Our curriculum posts are prose, so the system/user split is the lever that matters.

### Every call is logged
`scripts/llm_call.py` wraps one call and writes a directory you can skim:

```bash
.venv/bin/python scripts/llm_call.py --provider perplexity \
  --system brief/system.md --user brief/task.md --out /tmp/calls/post15-part1
```

It writes `record.md` (parameters, per-message char/word counts, usage, first and last output lines),
`prompt.txt` (exactly what the model saw, role by role), `request.json` (payload, key removed),
`response.json` (raw body) and `output.md` (generated text only). Keys are scrubbed before writing.
The same wrapper handles `--provider deepseek`; both loaders now strip surrounding quotes from
env-file values, because `DEEPSEEK_API_KEY="sk-..."` sent the quotes to the API and produced a
misleading 401. The key was never invalid.

### DeepSeek thinking-mode 400 — root cause and remedies
The recurring `400 The reasoning_content in the thinking mode must be passed back to the API` is a
DeepSeek contract, not a network failure. When a request carries `tools`, every prior assistant turn
must include `reasoning_content`. A client that stores only role/content/tool_calls drops the field,
and DeepSeek rejects the next turn; retries resend the same history, so the error repeats forever.

Verified against the live API with deepseek-v4-pro (2026-12-09):
- assistant + tool_calls, no `reasoning_content`, thinking on -> 400 (exact message reproduced)
- same with `reasoning_content: ""` -> 200  (an empty string satisfies the contract)
- same with `thinking: {"type": "disabled"}` -> 200
- single-turn generation with thinking off -> 200 (238 completion tokens, 5.5 s)

Remedies, cheapest first:
1. Disable thinking for the model in the IDE/model config: extra body `{"thinking":{"type":"disabled"}}`.
2. Switch the session model to a non-thinking model; the error follows deepseek-v4-pro specifically.
3. Route the endpoint through `scripts/deepseek_thinking_proxy.py` (default mode `inject`, which adds
   `reasoning_content: ""` to assistant turns that omit it and keeps thinking enabled). Point the
   client base URL at `http://127.0.0.1:8787`. Verified non-stream and stream against the real API.

Note: the IDE agent's endpoint config lives outside this repo (Copilot SDK harness), so fixing the
IDE itself requires changing the model config there - the repo can only provide the proxy.

### Verify before publishing (this is the value added here)
Post 12 shipped after fixing a broken retry counter and an OWASP numbering error. Post 13 after
restoring two code blocks that a cleanup regex had flattened. Post 14 after correcting a fabricated
"Why it matters" (claimed 30/120 tokens and 2/1/1 rubric scores; the program actually prints 20/24 and
1/1/1) and regenerating three lab checkpoints that did not match the run. Checklist:

1. Extract every python block, `compile()` it, run it, and diff against the documented output.
2. Regenerate any expected-output block from the real run rather than trusting the draft.
3. Check every URL resolves; check any standards numbering (OWASP, RFC) on the authoritative page.
4. Strip `[n]` markers and LaTeX **without** touching code fences - a plain global regex is what broke
   Posts 13 and 14.
5. Confirm the honesty labels: anything not installed is labelled not installed.

## Content pipeline — edit the source, never the output

| Source | Generated | Notes |
|---|---|---|
| `careeros/content/*.md` | `careeros/library/*.html` | AI FDE plan, dotnet topics, azure styles |
| `careeros/lessons/index.json` + `careeros/lessons/**/*.md` | `careeros/library/lesson-*.html` | 221 registered lessons |
| `careeros/lessons/**/*-qa-bank.md`, `*-hands-on.md` | same | auto-discovered, not in `index.json` |
| `interview/*.md` | `careeros/library/interview-*.html` | 25 packs (incl. 18 NL company packs) |
| `careeros/content/sources/*.md` | `careeros/library/source-*.html` | 46 raw extracts |
| `careeros/lessons/updates.json` | "⟳ Updated" badges | keep literal `·`, not `\u00b7` |
| `careeros/search-index.json` | — | **separate** script; rebuild after content changes |

`index.html` and every file in `careeros/library/` are build output. Editing them directly is lost on the
next build. Rebuilding is deterministic: after a build with no source edits, `git status -- careeros` is empty.

Track/menu structure lives in `careeros/build_careeros.py` (`TRACKS`, `ai_fde_phases`). The UI lives in
`careeros/index_template.html` (CSS + JS + panes); `build_careeros.py` injects `TRACKS`, `LIBRARY`,
`LIBMAP`, `LESSONS`, `EXTRAS` at `/*__DATA__*/`.

### Adding a lesson

1. Write `careeros/lessons/<track>/<module>/<topic>/<slug>.md` (H1, why it matters, mechanics, runnable
   code, trade-offs, interview edge, self-test, sources).
2. Append an entry to `careeros/lessons/index.json` (`track`, `module`, `topic`, `lesson`, `title`, `file`,
   `status`, `score`). `track` must be `fde` for FDE content.
3. `.venv/bin/python careeros/build_careeros.py` then `careeros/build_search_index.py`.

Topic IDs are the addressable unit: `fde01t01` … `fde09t04` for FDE posts, `ai500t00` … `ai500t04` for
AI-500, `m01t01` … for .NET. **Keep them stable** — menu links, plan anchors and the search index use them.

## What shipped today

| Commit | Summary |
|---|---|
| `d8d362e` | Enrich AI-500 t04 lessons (zero trust, guardrails, deployment) |
| `f5fb8e2` | Complete AI FDE 35-week plan + Phase 1 Post 3 lessons/lab/Q&A |
| `77f32c2` | New app shell (sidebar menu/submenus, subnav, palette, drawer), AI-500 track, pane coverage |
| `99fd0e5` | `src/v2/ai_engineer/` package (required by the tracked `ai_engineer_hub.py`) |
| `c18538e`, `9be8b71` | NL interview sprint + 18 company packs (separate session) |
| `70b07b1` | `run_all_apps.py`, `start_all.sh` (now path-portable), `stop_all.sh`, ignore rules |
| `b39d9b7` | Search index rebuild (URLs/titles fixed), Azure styles Q&A/lab, PDF deep link |
| `27e54ed` | AI FDE Phase 1 Posts 1–2: lessons, Q&A banks, hands-on labs, course-map links, rebuild |
| (this commit) | AI FDE Post 4 (fde02t01): lesson + Q&A + lab; external review applied; quality checklist adopted |
| `dfd9c9b` | Post 4 registered and rebuilt |
| `1cbe8dd` | AI FDE Post 5 (fde02t02): lesson + Q&A + lab; second external review applied |
| `9c62403` | AI FDE Post 6 (fde02t03): DeepSeek-drafted, sonar-pro-reviewed; registry + injection suite + sampling lab |
| `d5674da` | AI FDE Post 7 (fde02t04): sonar-pro-generated; LoRA/QLoRA lab, training labelled Not run |
| `5226251` | AI FDE Post 8 (fde03t01): sonar-pro-generated; chunk x scorer recall grid, dense retrieval not measured |
| `35eb401` | AI FDE Post 9 (fde03t02): sonar-pro-generated; IVF recall curve + filter-placement bug measured |
| `d3cbc04` | Track ai-engineer course markdown + experiment dumps under `outputs/v2/`; new sqlite files ignored |
| `4c5d45e` | AI FDE Post 10 (fde03t03): sonar-pro-generated; fusion/rerank/multi-hop ablation, RRF loses to BM25, hop-gate regression reproduced |
| (this commit) | AI FDE Post 11 (fde03t04): hand-written lab-first; eval harness, faithfulness 1.000→0.333, stale-id-map regression fails CI, **Phase 3 closed** |
| (this commit) | AI System Design module `aiml/a4`: 5 topics (framework, serving economics, datasets, traps, permissions), lesson + Q&A bank + lab each, all labs byte-reproducible |
| (this commit) | FDE Post 12 (`fde04t01`, ReAct agents): sonar-pro-drafted from a detailed brief, lab-first verification, OWASP numbering corrected |
| (this commit) | FDE Post 13 (`fde04t02`, LangGraph concepts): sonar-pro-drafted; stdlib graph runtime, checkpoint/resume proven by run, LangGraph labelled not installed |
| (this commit) | FDE Post 14 (`fde04t03`, multi-agent): sonar-pro-drafted; rubric tie and 4.9x token multiplier generated from a real run; CrewAI/AutoGen labelled not installed |
| (this commit) · 2026-12-10 | FDE Post 17 (`fde05t01`, LLM evaluation engineering): Perplexity `sonar-pro` research pass saved as `content/sources/perplexity-llm-evaluation-engineering-brief.md`, then rewritten as a full lesson with three stdlib snippets, all three re-run and byte-identical; 9 source URLs verified 200 |

### Session log — Phase 5 · Week 17 · Post 17 · `fde05t01`

Files added in this session's commit:

- `careeros/lessons/fde/fde05/fde05t01/fde05t01-llm-evaluation-engineering.md` — 281 lines, house format
  (Why it matters → Core mechanics ×9 → Code → Scope → Trade-offs → Interview edge ×5 → Lab tie-in →
  Self-test ×5 → Sources → Practice).
- `careeros/content/sources/perplexity-llm-evaluation-engineering-brief.md` — the raw sonar-pro output kept
  as a *Raw source extract* so the provenance is browsable (renders as
  `library/source-perplexity-llm-evaluation-engineering-brief.html`).
- `careeros/lessons/index.json` — one entry (`fde05` / `fde05t01`, score 15).
- `careeros/index.html` + `careeros/library/*` + `careeros/search-index.json` — rebuilt.

**What the rewrite added over the fetched draft.** The sonar-pro pass was structurally sound but generic:
no numbers, no runnable code, no statistical honesty. The lesson now carries (a) four retrieval metrics with
the stale-document and missing-evidence cases distinguished (`recall@5=1.00` with `mrr=0.50` is the
superseded-policy signature; `recall@5=0.00` must trigger abstention), (b) Cohen's κ instead of raw
agreement (a permissive judge scores 0.70 raw, κ=0.29) plus a position-bias probe that catches an
always-first judge at 2/4, (c) a release gate that blocks on one threshold while overall numbers look
healthy, and a trajectory grader that passes `task_success` on a trace with an unconfirmed write, and
(d) the sample-size arithmetic the draft was missing — 95% Wilson interval ≈ [0.77, 0.96] at n=40 observed
0.90, ≈ [0.85, 0.93] at n=200, and ~685 cases/arm to detect a 5-point regression at 80% power.

**Verification run.** All three Python blocks were extracted from the published markdown and executed with
`.venv/bin/python` (CPython 3.14.9, stdlib only): exit 0 each, printed output matches the `text` block
verbatim. Nine source URLs returned 200 (`docs.ragas.io`, `docs.smith.langchain.com`, scikit-learn κ,
Wikipedia κ, OWASP LLM Top 10, NIST AI RMF, DeepEval, pytest warnings). Audit after rebuild: 0 unreachable
lessons, 0 broken search targets, 526 library pages, 425 search entries.

**Not verified.** No browser rendering check (structure only: 10 `<h2>`, 7 `<pre>` blocks, links resolve).
The `score: 15` in `index.json` reflects code-output and link verification only — no independent human
review, and unlike Posts 8–14 there was no second sonar-pro review pass. No Q&A bank and no hands-on lab
exist for this topic yet.

**Lesson learned.** Fetch → rewrite is fine as a drafting step, but the value is entirely in the verification
pass; the draft's worked example ("citation correctness 0.94 < 0.95") was kept because it is a good scenario,
and every number around it was recomputed rather than trusted.

### Session log — Phase 3 · Week 10 · Post 10 · `fde03t03`

Lab: `/tmp/fde10/p10` (also reproducible from the published *Solution sketch* — extracting the six
listings and re-running gives a byte-identical report, md5 `52eee85d…`).

| Method | recall@3 | hit@1 | MRR |
|---|---:|---:|---:|
| BM25 | 0.875 | 0.625 | 0.750 |
| dense proxy (hashed trigrams) | 0.625 | 0.625 | 0.625 |
| RRF | 0.625 | 0.625 | 0.681 |
| weighted α=0.2 | 0.875 | 0.750 | 0.812 |
| weighted α=0.5 | 0.875 | 0.750 | 0.812 |
| weighted α=0.8 | 0.875 | 0.625 | 0.750 |

- **RRF lost to plain BM25** (0.625 vs 0.875). Equal-weight rank fusion is a vote, not a neutral prior;
  the weak voter displaced BM25 results. This is the lesson's headline and it is a real result, not a bug.
- **α=0.2 and α=0.5 tie on all three metrics** — 8 questions cannot resolve a weight. Reported as
  underdetermination, not as "the weight does not matter".
- **Rerank (proximity proxy, not a cross-encoder): MRR 0.681 → 0.750**, ordering changed on 5/8 queries.
- **Multi-hop 3/4 → 4/4** only after fixing a real bug: the first controller accepted a bridge from any
  top-2 doc sharing a word, so a ticket mentioning Berlin hijacked the warranty question and pushed the
  answer out of the top-3. The gate is now an explicit identifier (`A-1001`) in the question *and* in the
  hop-1 document. The regression is reproduced in the hands-on as Checkpoint 3.
- **24 generated distractors** were added mid-session; without them every ranker scored 1.000 and the
  ablation showed nothing. Distractor density is what makes ranking measurable.
- Two earlier traps worth remembering: `hash()` is salted per process (use `blake2b`), and an
  out-of-vocabulary query made BM25 return all-zero scores, which made every weighted α identical.
  The OOV probe is now a first-class measurement: BM25 0.000 (tie, arbitrary order) vs proxy 0.568
  (arbitrary neighbour) — neither is an abstention signal.
- Honesty labels used in the lesson: **no embedding model, no cross-encoder, no GPU, no vector DB, no
  latency/memory/cost figures.** The word "dense" is qualified as "dense proxy" throughout.

### Session log — Phase 3 · Week 11 · Post 11 · `fde03t04`

Lab: `/tmp/fde11/p11`; the listings in the published *Solution sketch* were extracted to a clean
directory and re-run — probe output diffed byte-identical, `report-pass.json` md5 `876ad7cc…`.

| pipeline | recall@3 | P@3 | MRR | nDCG@3 | faithfulness | relevance |
|---|---:|---:|---:|---:|---:|---:|
| bm25 + grounded extract | 0.750 | 0.250 | 0.569 | 0.616 | 1.000 | 0.276 |
| dense proxy + grounded | 0.583 | 0.194 | 0.486 | 0.511 | 1.000 | 0.252 |
| bm25 stale id map | 0.500 | 0.167 | 0.306 | 0.355 | 1.000 | 0.153 |
| bm25 + fluent/invented | 0.750 | 0.250 | 0.569 | 0.616 | 0.333 | 0.322 |

- **Golden set** = 14 items (12 answerable: 8 single-hop + 4 chained; 2 negatives), versioned by
  blake2b content hash `34c3de60485b`. Labels are doc-id, not span.
- **The headline failure is the one an eval must catch**: a "warmer, more complete" generator left
  recall identical and dropped faithfulness 1.000 → 0.333 (24 unsupported claims out of 36) while
  *relevance rose* 0.276 → 0.322. A retrieval-only gate ships it.
- **Ground-truth definition moves the number**: same bm25 run gives recall@3 0.750 with doc-id labels
  and 0.833 with answer-span-in-context labels. The flip is `g12` (warranty: `d11` contains "serial
  number" but is not the supporting doc). This also explains Post 10's 3/4 multi-hop vs 2/4 here.
- **CI gate runs three ways**: healthy exit 0; `RAG_RETRIEVER=stale` exit 1 (`recall@3 0.500 < 0.75`);
  `RAG_GENERATOR=fluent` exit 1 (`faithfulness 0.333 < 0.9`). Abstention is **advisory** (0.500 vs 0.90)
  because the refusal policy is undecided — and the lesson says so rather than hiding it.
- **Judges are heuristics, deliberately**: verbosity judge picks the longer, unfaithful answer 12/12 and
  is unchanged by order swap; position judge picks the first answer 12/12. Mechanisms reproduced, no
  claim about any real judge's bias rate.
- **Small-n honesty**: dev 0.833 → held-out 0.667 for the dev-winning retriever; paired bootstrap
  (2000 resamples) on bm25 − proxy is +0.167 with 95% CI [−0.250, +0.583], reported as *cannot rank*.
- **A change that raised the score**: whitespace tokenisation took recall 0.750 → 0.917 (g10, g12 flip);
  documented as a review case, not auto-merged.
- **Abstention**: zero-score rule catches the zero-overlap query (n01, score 0.000) and fails the VAT
  query that shares "freight" (n02, score 3.371) — 1/2.
- Honesty labels: **no LLM, no entailment model, no real judge, no embedding model, no GPU, no latency/
  cost figures.** Template generators only; every proxy named as one.

### Session log — AI / ML · module `a4` · AI System Design

Five topics, each lesson + Q&A bank + hands-on lab. No paid source was copied: *AI Engineering* (O'Reilly)
and *Grokking the AI System Design Interview* (DesignGurus) are cited as further reading, and every
mechanism is derived from public documentation or measured in this repo.

| Topic | Lab | Headline measured result |
|---|---|---|
| `a4t01` framework | `design_review.py` | same ten rules score a strong design 10/10 (exit 0) and a weak one 2/10 (exit 1) |
| `a4t02` serving | `calc_capacity.py` | 128 KiB KV/token → 59 concurrent 8k sequences on one H100; batch 32 lifts decode 21×; 70B does not fit |
| `a4t03` datasets | `dataset_checks.py` | leak adds 33 points (0.500 → 0.833); naive noise cleaner drops 18 clean rows for 4 real ones and *lowers* the score |
| `a4t04` traps | `traps.py` | ECE 0.188 on squared scores; IPS removes 14/14 ranking inversions; leaky feature 0.999 offline → 0.500 online; popularity policy 10/100 coverage |
| `a4t05` permissions | `perm_retrieval.py` | display filtering leaks on 12/12 queries; pre-prompt is 0/12 but still answers 5/6 restricted-only queries; top-3-then-filter empties 6/12 |

- All five labs are stdlib-only, deterministic, and were **extracted from the published solution sketches
  and re-run in a clean directory**: stdout byte-identical for all five, exit codes matched.
- Content is hand-written (no model drafted it); Perplexity was not needed because every claim is either
  arithmetic, public documentation, or measured here. Say so if you want a sonar-pro review pass.
- New module registered in `build_careeros.py` (`aiml` → `a4`), five entries in `lessons/index.json`.
- Navigation audit after rebuild: 0 unreachable lessons, 0 broken search targets, 15 new a4 pages (5 lesson
  + 5 Q&A + 5 lab).

## UI model (where to change what)

| Concern | File / symbol |
|---|---|
| Sidebar markup, groups, counts | `index_template.html` → `#nav`, `.menu-item` |
| Track/module data feeding the menu | `build_careeros.py` → `TRACKS`, `_fde_modules` |
| Active state, breadcrumb, drawer | `index_template.html` → `go()`, `setActive()`, `setCrumb()` |
| Module pill subnav | `subnav()`, `bindSubnav()` |
| Command palette | `CMDS`, `cmdkRender()`, `cmdkRun()` |
| Overview cards | `<section data-pane="ov">` (static numbers — update if counts move) |
| Track/module rendering | `renderTrack()`, `renderModule()`, `lessonLink()`, `extrasLinks()` |

Deep links: `library/ai-fde-course-map.html#p1` … `#p35` (FDE posts), `index.html?pdf=pdfs/<file>.pdf`
(opens the PDF pane).

## Content inventory today

| Track | Modules | State |
|---|---|---|
| .NET 10 | 10 | 141 lessons, complete |
| Azure (enterprise) | 9 | `styles` complete (+Q&A/lab); `m1`–`m4` lessons exist; `m5`–`m8` empty |
| AI-500 | 5 | 14 lessons, 5 Q&A banks, 5 labs |
| AI / ML | 3 | a1 solid; a2, a3 thin |
| AI FDE | 9 | plan complete; **Phases 1–3 (Posts 1–11)** have lessons + Q&A + lab |

## Backlog — start here tomorrow

1. **FDE lesson production (biggest gap).** Phases 1–3 (Posts 1–11) and Phase 4 Posts 12–14 are done, plus
   Phase 5 Post 17; 20 of 35 posts still have no lesson. **Next in sequence is Phase 4 Post 15
   `fde04t04` (MCP custom servers), then Post 16 `fde04t05` (agent hardening), then Post 18 `fde05t02`
   (LLM-as-judge) — do not jump to Post 19 while 15/16 are open.** The
   draft-workflow note in `brief.md` style applies: write a detailed brief, generate with sonar-pro, then
   verify the lab code by running it before publishing — the Post 12 lab arrived with a broken retry counter
   and an OWASP LLM06/LLM08 numbering error, both caught in verification.
   **Post 17 (`fde05t01`) is lesson-only**: it still needs a Q&A bank (`fde05t01-qa-bank.md`), a hands-on
   lab (`fde05t01-hands-on.md`) that builds the eval harness in the Practice section, and an independent
   sonar-pro review pass. Its `score: 15` is self-assessed, not reviewed.
2. **`outputs/v2/ai-engineer/phase1-ai-engineering-fundamentals.md` is still a 15-line stub**
   ("Concept 1/2/3"). `content.py` only scaffolds when the file is missing, so the AI-Engineer course
   renders placeholder content. Either write it as a real lesson or delete it so the scaffold path runs.
   Reuse the `fde02t01` pattern: lesson (mechanics → verified code → trade-offs → interview → self-test →
   sources) + Q&A bank + hands-on lab whose listings reproduce the gate numbers **and** the
   [content quality checklist](#content-quality-checklist) below.
   Environment gap remains: no embedding model, no vector DB, no GPU, no cross-encoder. Every post that
   needs one either measures a clearly-labelled proxy (Post 10: hashed-trigram "dense proxy") or marks
   the half as *Not run*. Never silently substitute.
2. **Wire the search rebuild into the main build** so it cannot go stale again. Either call
   `build_search_index.py` at the end of `build_careeros.py` behind a flag, or add a `make build` target.
3. **Azure `m5`–`m8`** render "Deep-dive lessons are queued". Either write them or mark the modules
   explicitly as backlog in `azure_enterprise` so the UI does not look broken.
4. **Azure `m1`/`m2` topic grouping.** They render a flat lesson list because `build_careeros.py` only
   supplies topic IDs for `m3`/`m4`. Derive topics from `lessons/index.json` for all Azure modules.
5. **Library pane scalability.** 526 rows are rendered at once with no paging/virtualisation.
6. **PDF UX.** Only one PDF exists (`careeros/pdfs/dependency-injection.pdf`); no file picker.
7. **UI regression tests.** Today's checks were ad-hoc Playwright runs (browser uninstalled again).
   If you want repeatable checks, add a small Playwright spec and pin the browser in CI.
8. **`outputs/v2` policy — partly resolved.** Markdown content and small JSON dumps are now committed;
   new sqlite databases are ignored. The open half is the two *already-tracked* databases
   (`linkvault.sqlite` 32 MB, `runs.sqlite` 992 KB) which still churn on every run. Decision needed:
   `git rm --cached` them (stops churn, keeps history size) or leave and accept noisy diffs forever.

## Repo hygiene

- `.env` is **ignored and untracked** (Perplexity key). Never commit it; `.env.example` documents shape.
- **Committed on purpose** (policy changed this session): `outputs/v2/ai-engineer/*.md` and the small
  `outputs/v2/*.json` experiment dumps. The markdown files are *application content* —
  `src/v2/ai_engineer/content.py` reads them from `outputs/v2/ai-engineer/` and only scaffolds a stub when
  a file is missing, so an untracked copy means every clone renders a different (or stub) course.
- **Ignored, never committed**: `outputs/v2/*.sqlite`, `*.sqlite-shm`, `*.sqlite-wal`
  (runtime state), plus `src/v2/app.py.backup`.
- **Still tracked but churning** — tracked files override `.gitignore`, so these keep showing as modified:
  `outputs/v2/linkvault.sqlite` (32 MB), `outputs/v2/runs.sqlite` (992 KB) and their WAL sidecars.
  Fix when you want it: `git rm --cached outputs/v2/linkvault.sqlite outputs/v2/linkvault.sqlite-shm
  outputs/v2/linkvault.sqlite-wal outputs/v2/runs.sqlite` and commit. That stops the churn but does not
  shrink history (the 32 MB blob stays in earlier commits unless you rewrite them).

## Environment constraints (this machine)

- `.venv` runs **Python 3.14.9** with pydantic 2.14.4, pytest 9.2.0, httpx, pymupdf.
  `ruff`, `mypy`, `structlog` are **not** installed.
- **No** `docker`, `kubectl`, `node`, `npm`, `terraform`, `helm`, `psql`, `uv`, `poetry` on PATH.
  Anything in the FDE plan marked Docker/K8s/Terraform needs a different machine or a cloud dev box.
- Perplexity is reachable at `https://api.perplexity.ai/chat/completions` (the `…/v1` path 404s);
  `max_tokens` must be ≥ 16. Keep the key in `.env`.

## Verification checklist

```bash
.venv/bin/python careeros/build_careeros.py            # expect: 526 library pages
git status --short -- careeros                          # expect: empty (deterministic build)
.venv/bin/python careeros/build_search_index.py         # expect: 425 entries, lessons 424, pdfs 1
curl -s -o /dev/null -w '%{http_code}\n' http://127.0.0.1:8510/careeros/index.html   # expect: 200
```

Content coverage audit (0 expected on both lines):

```bash
python3 - <<'PY'
import json,re,pathlib
h=open('careeros/index.html').read()
tr=json.loads(re.search(r'const TRACKS = (\{.*?\});\nconst LIBRARY',h,re.S).group(1))
NORM={".NET 10":"dotnet","Azure":"azure","aiml":"aiml","fde":"fde"}
idx=json.load(open('careeros/lessons/index.json'))['lessons']
reach=set(); pref=set()
for k,t in tr.items():
    for m in t['modules']:
        b=m.get('lgPrefix') or (k+'|'+m['id']+'|'); pref.add(b)
        for tp in m.get('topics',[]): reach.add(b+tp['id'])
miss=[l['title'] for l in idx if (NORM.get(l['track'],l['track']).lower()+'|'+l['module']+'|'+l['topic']) not in reach
      and NORM.get(l['track'],l['track']).lower()+'|'+l['module']+'|' not in pref]
print('unreachable lessons:',len(miss))
rows=json.load(open('careeros/search-index.json'))
bad=[x['url'] for x in rows if x['url'].startswith('library/') and not pathlib.Path('careeros',x['url']).exists()]
print('broken search targets:',len(bad))
PY
```

## Gotchas

- **Always run `.venv/bin/python`**, never `python3`. The system interpreter is 3.14.10 and has no
  `httpx`, `pydantic` or `pymupdf`; the venv is 3.14.9 with them installed. Referencing scripts from
  heredocs run with `python3` is the most common cause of `ModuleNotFoundError` in this repo.
- **Never hand-edit** `careeros/index.html` or `careeros/library/*.html`.
- `TRACKS` key ≠ lesson `track` in two places: AI-500 (`key=ai500`, lessons say `azure` → `lgPrefix`)
  and FDE (`key=fde`, lessons say `fde` → fine). Add new tracks the same way.
- FDE "posts" are **topics** (`fde01t01`), phases are **modules** (`fde01`); the palette jumps to modules,
  the plan page anchors jump to posts.
- The `#q` filter applies to `.pack` and `.lib-row` cards in every pane (not to lesson rows).
- Mobile breakpoint is `max-width:1024px`; below it the sidebar is fixed and `#menu-btn` shows.
- `updates.json` must stay UTF-8 literal; `json.dump(..., ensure_ascii=True)` will rewrite every note.

## LLM providers for content work (credentials and measured costs)

**Two separate accounts — never mix the keys.**

| Purpose | Key lives in | Base URL | Model ids |
|---|---|---|---|
| Perplexity (search + review) | `learning-dashboard/.env` → `PERPLEXITY_API_KEY` | `https://api.perplexity.ai` (chat) · `https://api.perplexity.ai/v1` (models list) | `sonar`, `sonar-pro` |
| DeepSeek (bulk drafting) | `personal-profile/content-agents/.env` → `DEEPSEEK_API_KEY` | `https://api.deepseek.com` | `deepseek-flash`, `deepseek-v4-pro` |

- The Perplexity **Agent API** (`/v1/agent`) accepts `perplexity/sonar`, `perplexity/glm-5.3-flash`
  and `perplexity/deepseek-v4-pro-0813`. It does **not** accept `perplexity/sonar-pro` or any
  `deepseek-v4.1-flash` id — do not route DeepSeek through the Perplexity key.
- DeepSeek thinking contract (from `content-agents/OLLAMA_CLOUD_TEMPLATE.py`): top-level
  `thinking: {"type": "enabled"}` plus `reasoning_effort` in
  `{minimal, low, medium, high, xhigh, max, ultra}`, and `max_tokens` (not `max_completion_tokens`).
  Temperature is ignored in thinking mode.
- **Thinking burns the output budget.** `deepseek-flash` at `reasoning_effort=high` on a 96-word
  instruction used **6,000 output tokens as reasoning and returned zero answer text** (`status=length`).
  It completed at a 20,000 budget: 4,468 output tokens of which **3,233 were reasoning**. Budget
  thinking models at ≥4× the expected answer length or you will pay for a truncated thought.

Measured on the same 96-word prompt (one lesson section, ~750 words of output):

| Model | Output words | Latency | Cost | Notes |
|---|---|---|---|---|
| `sonar` | 749 | 8.7 s | $0.00677 | most format-compliant, most generic |
| `sonar-pro` | 724 | 8.5 s | $0.00659 | sharper prose; drifted the required point order, leaked `\(p\)` |
| `deepseek-flash` (thinking=high) | 820 | 24.6 s | $0.00272 | best content density; 3× slower; cheapest per word |

**Current routing (user instruction, standing): use `sonar-pro` for all lesson generation.** Posts 7–10
were generated that way: three calls per post (part 1, part 2, Q&A bank), `max_tokens` 2,600/2,600/3,200,
temperature 0.3, with the measured lab facts injected into the prompt and the checklist rules restated as
hard constraints. Post 10 cost **$0.0275 total** (1,900 + 2,079 + 2,594 completion tokens) in 39 s of
wall time. Every response still needed a cleanup pass for citation markers (`[1][2]`) and occasionally
LaTeX — strip both with regex before publishing; the renderer has no KaTeX.

Earlier routing, kept for reference: **draft with `deepseek-flash`**, **review with `sonar-pro`**, and
keep `sonar` for cheap bulk passes. Measured on a full Post 6 draft at `reasoning_effort=max`: 20,518
output tokens (15,864 reasoning), 82 s, **$0.0125** — plus a `sonar-pro` review at **$0.0146**. About
**$0.027 per finished lesson**, and the review earns it: it caught a contradiction between an earlier
detector iteration and the shipped 0/12 result, an over-claiming .NET analogy, and several missing
mechanics. Comparison artefacts live in the session files (`model-compare/`).

## Content quality checklist

Adopted after an external review (Perplexity `sonar-pro`, 2026-12-08) of the Post 4 lesson; apply it to
every new lesson and to any substantive edit of an existing one.

1. **Scope every measurement.** State machine, versions, dtype, corpus and sample size, and whether the
   number is illustrative or general. Add a "Scope of these measurements" section before the trade-offs.
2. **Name the resource in every cost claim.** Compute, allocated memory, KV cache, latency, throughput and
   billed tokens are different quantities with different formulas and mitigations. "It is quadratic" is
   not a budget line.
3. **Map every toy to production explicitly.** Say what the toy demonstrates, what it omits, and which
   production evaluation would validate the corresponding decision.
4. **No unsupported universals.** Replace "always / never / the only / sane default" with the measured
   condition, and replace invented safety factors with a measurement protocol.
5. **Correct analogies beat memorable ones.** A wrong `.NET`/SQL analogy costs more trust than a plain
   explanation; verify the mapping before writing it.
6. **Version claims and vendor prices rot.** Pin versions in the claim, stamp price files with `as_of`
   and source, and prefer "verify at quote time" over an embedded number.
7. **Renderer reality.** No KaTeX/MathJax in `build_careeros.py`: write formulas as inline notation or a
   ```text block, never `$...$`/`$$...$$`.
8. **Explain before naming.** Every metric or abbreviation is introduced in plain words *before* the term
   appears, including in tables and diagrams, then defined once per page and referenced afterwards without
   re-definition. "Recall@10" must not appear before the sentence that says what it measures. A term in a
   table cell counts as first use. Write code blocks and program output as-is; the rule applies to prose.
- 2026-12-27 check-in: `dc0e994` pushed, working tree clean, server live on :5080; tomorrow: Brave/SerpApi provider decision, Docker+Postgres+AGE verification, mini-PC installer, rotate ~/.bashrc keys.
- 2026-12-29: `0fd2997` free-LLM capability probe (metadata gate excludes audio-tool-only, live probe with exact app prompt cached 6h, Summarizer max_tokens=1800); top-10 now 4 verified-free (particle, liquid, nvidia super-vl, openrouter/fusion) + 6 cheap paid; 3/4 answered knowledge-only, 1 transient 429; AGE fa461c74; artifact artifacts/phase_15/free_model_probe_v1.json.
- 2026-12-29 phase 16: browser request log (local-only, grouped by query+action, 40 groups/200KB cap, clear controls, opt-out, catch-all mutation logging, esc()-safe fmt()); verified repeated searches=1 group + collapsed earlier attempts, XSS/corrupt/caps pass; artifact artifacts/phase_16/improvement_loop_v4.json; AGE (next line).
- 2026-12-29 phase 16 full critic closure (`?v=20261229f`): 30d age retention, lens in group key, ok/err breakdown, eventId History cross-reference, clickable group head, guarded familySearchAi storage; verified 0.97; artifact artifacts/phase_16/improvement_loop_v4.json; AGE (next line).
