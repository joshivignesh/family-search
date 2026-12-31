# Autonomous Orchestration Model + OS & Tools Decision (2026-12-31)

## 1. Orchestration model (CareerOS pattern, reused for this product)

```
Router (intent + constraints, no mid-run questions)
   └─> Orchestrator (planner + phase contracts + 5-layer memory)
         ├─ Phase A: Parallel Specialists (disjoint write paths / scratch only)
         │     A host OS | B firewall OS | C network tools | D India-IP + NAS + ops
         ├─ Phase B: Deterministic Verification Gates (build, dry-run, live probes, scorecard)
         ├─ Phase C: Independent Critics (security + correctness / requirements gaps)
         ├─ Phase D: Critique -> Patch -> Re-verify loop (mandatory)
         └─ Phase E: Aggregator + Summary Memory + AGE handoff + self-learning lesson store
```

**5-layer memory:**
1. Session state — `orchestrator/self_learning_swarm.py` `session` dict.
2. Project memory — `project_memory.json` (immutable baseline + accepted decisions).
3. Agent scratchpad — `artifacts/phase_23/autonomous_os_plan.json` specialist outputs.
4. Versioned artifact store — `artifacts/phase_*/` (phases 5–23).
5. Summary memory — `summary_memory.json` (phase 23), AGE `careeros`, `careeros/facts.json`, `HANDOVER.md`.

**Self-learning:** `orchestrator/lessons.json` stores reusable lessons and deterministic scorecard weight adjustments; every future run reads lessons before scoring.

## 2. Autonomous OS decision (verified scorecards)

Run: `python3 orchestrator/self_learning_swarm.py` — zero interactive questions.

| Candidate | Score | Decision |
|---|---:|---|
| **Ubuntu Server 24.04 LTS** | **0.941** | **Host OS winner** — Docker/.NET + ZFS in main + 5-year standard / 10-year Pro security, Livepatch, unattended-upgrades |
| Debian 13 | 0.934 | Runner-up; DKMS ZFS rebuilds per kernel hurt unattended operation |
| OPNsense x86 (as app host) | 0.775 | Too heavy as a combined Docker/NAS host |
| OpenWrt router | 0.712 | Edge only (no .NET/Docker on router) |

| Firewall candidate | Score | Decision |
|---|---:|---|
| **OPNsense x86** | **0.849** | **Firewall winner** — WireGuard, native Suricata, integrated Unbound/AdGuard DNS filtering |
| pfSense x86 | 0.762 | Lower complexity, but no native Suricata, WireGuard absent in official V2 spec, DNS filtering only via external service |

**Critical critic finding (accepted):** do **not** virtualize OPNsense beside Docker/NAS on a single ₹4,150–₹5,199 N100 4-core/8 GB box. Suricata IPS at gigabit, ZFS ARC, and Docker/..NET oversubscribe E-cores and Realtek NICs. **Two-device blueprint:** OPNsense x86 **bare-metal on a separate router box**, Ubuntu Server 24.04 LTS on the always-on mini PC; keep ISP ONT / OpenWrt as documented fallback. Budget fallback if only one box is available now: Ubuntu Server + Tailscale Serve + AdGuard/Unbound in Docker; add OPNsense box later.

## 3. Complete tool plan

| Requirement | Tool / setting | Where |
|---|---|---|
| Firewall + VLAN segmentation | OPNsense default-deny inter-VLAN (LAN/SERVERS/IOT/MGMT), DHCP static mappings | OPNsense UI |
| WireGuard | OPNsense WireGuard plugin (outbound/site-to-site only) | OPNsense UI |
| Suricata IDS/IPS | **IDS mode on N100** (IPS only on stronger CPU), CPU pinning | OPNsense UI |
| Custom DNS filtering | Unbound (DNSSEC, root hints) + AdGuard Home upstream; block direct 53/853 | OPNsense + Ubuntu Docker |
| Remote access (Indian broadband / CGNAT) | **Tailscale Serve** (`https://<host>.<tailnet>.ts.net`, no public ports, no funnel, `Tailscale-User-Login` identity) | Ubuntu host |
| India-origin IP | India-region Tailscale exit node or India-hosted reverse proxy (still a tunnel; no tunnel-free method); verify with `python3 install.py --egress-check` | Optional India VM |
| NAS + backups | ZFS on Ubuntu (snapshots), Samba via `docker-compose.nas.yml`, restic offsite config/data backups | Ubuntu host |
| One installer | `python3 install.py` (Linux/Windows/OpenWrt edge, `--check/--dry-run/--rollback/--with-nas/--with-tailscale`) | Repo |
| Monitoring & resilience | Uptime Kuma, SMART/temp alerts, UPS/surge guard, PL1 ~10 W cap, security-only `unattended-upgrades`, pinned kernel, BIOS power-on-after-loss/watchdog, journaled installer rollback | Ubuntu host |

## 4. Implementation order (autonomous, no guidance needed)
1. Ubuntu Server 24.04 LTS on mini PC: `python3 install.py --check && python3 install.py --dry-run --with-nas --with-tailscale`, then real install; enable unattended-upgrades, UPS, PL1 cap, ZFS snapshots, Tailscale Serve.
2. OPNsense x86 bare-metal on separate ₹4,150–₹5,199 router box: VLANs, default-deny rules, Suricata IDS, WireGuard, Unbound + AdGuard, DHCP reservations.
3. Verify from second tailnet device (`/api/identity` role, OpenSearch URL `https://<host>.<tailnet>.ts.net/?q=%s`), then rehearse rollback/failover and log lessons.
