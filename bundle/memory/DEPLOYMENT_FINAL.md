# Family Search — final deployment guide (Linux / Windows / OpenWrt edge + NAS + firewall)

One installer entrypoint: `python3 install.py` (Python 3 stdlib only). It detects the OS and capabilities first (`--check`), prints an exact plan (`--dry-run`), then executes with a journal and backups (`--rollback`). Secrets are prompted with no echo, written to `.env` with `chmod 600`, and never printed.

## Architecture

```
[Any device: phone / laptop / tablet, signed into Tailscale]
        |  https://<host>.<tailnet>.ts.net  (Tailscale Serve, port 443, no :5080)
        v
[OpenWrt router (edge only)] --- Tailscale Serve -> [LAN host IP:5080]
  or OPNsense / pfSense firewall + Unbound/AdGuard DNS + VLANs
        |
        +-- [Linux or Windows host] Docker Compose:
        |      family-search (.NET 10, loopback 127.0.0.1:5080) + pgvector Postgres
        |      optional NAS overlay: Samba share + AdGuard Home
        |
        +-- [NAS / mini PC] ZFS or btrfs snapshots + offsite backup
```

## 1. Install the app (Linux or Windows host)

```bash
python3 install.py --check          # read-only capability report
python3 install.py --dry-run        # exact steps, no mutations
python3 install.py                  # prompts for API keys, builds and starts
# optional: --with-nas --with-tailscale
```

- **Linux:** needs Docker + `docker compose` plugin; app binds `127.0.0.1:5080` only; optional `bash scripts/setup-tailscale.sh`.
- **Windows:** install Docker Desktop with WSL2, then `py install.py` in PowerShell. Tailscale: `tailscale up` + `tailscale serve --bg 5080 http://127.0.0.1:5080`.
- **Rollback:** `python3 install.py --rollback` or `docker compose down` (volumes preserved); backups in `.installer/backups/`.

## 2. OpenWrt router (edge only)

OpenWrt routers rarely have the RAM/CPU/storage for .NET + Postgres. The installer refuses to run the app stack there and instead configures the edge:

```bash
python3 install.py --check
python3 install.py --dry-run --mode edge --edge-host-ip 192.168.20.10
python3 install.py --mode edge --edge-host-ip 192.168.20.10 --with-tailscale
```

It installs Tailscale (`opkg`), authenticates, and sets `tailscale serve --bg 5080 http://<LAN_HOST_IP>:5080`. Set LAN DHCP DNS to your firewall resolver and block direct outbound `53/853` except from the resolver.

## 3. Add the tailnet URL to any device browser

Tailscale Serve exposes `https://<host>.<tailnet>.ts.net` (port 443, **no `:5080` suffix**). Visit once for `/opensearch.xml` autodiscovery, or add manually:
- Name `Family Search`, shortcut `family`, URL `https://<host>.<tailnet>.ts.net/?q=%s`.
- Desktop Chrome/Edge/Firefox: Settings → Search engine → Manage → Add, then set as default.
- Android Chrome: Settings → Search engine → Add search engine.
- iOS Safari: bookmark / Home Screen shortcut (Safari's engine list is fixed).
- All devices must join the same tailnet; `Tailscale-User-Login` maps each user to their allowlisted role and private history (`config/family-policy.json`).

## 4. NAS extension (`--with-nas` / `docker-compose.nas.yml`)

Docker Compose overlay adds a Samba share (`nas-family-data`) and AdGuard Home DNS filtering, bound to `NAS_LAN_IP` (set in `.env`, never `0.0.0.0` on WAN). For real family NAS storage use TrueNAS/OMV or a Debian/ZFS mini PC with scheduled snapshots and offsite backup; keep the NAS on a dedicated VLAN and never expose SMB/445 to the internet.

## 5. Secure firewall + DNS: OPNsense or pfSense

Configure on the router UI (not the app installer):
1. **VLANs:** LAN 10 (`192.168.10.0/24` family), SERVERS 20 (`.10` app host, `.20` NAS), IOT 30, MGMT 99. Static DHCP mappings for app host and NAS.
2. **Default-deny inter-VLAN:** delete stock "LAN allow any". Allow only LAN→app `.10:443` (via Tailscale Serve/loopback), LAN→NAS `.20:445`, SERVERS→WAN `80/443` + `udp/123`, MGMT→any. Explicit block RFC1918 above WAN allows. NAS gets no outbound internet except NTP/updates.
3. **DNS:** Unbound on firewall (DNSSEC, root hints, no upstream forwarders) + AdGuard Home filtering upstream to Unbound. DHCP hands out only the resolver; firewall blocks direct `53/853` to all other hosts.
4. **Remote access:** Tailscale/WireGuard terminated on the firewall or host; **no WAN port forwards, no `tailscale funnel`**.

## 6. "Indian IP from another country instead of VPN" — honest answer

There is **no way** to appear with an Indian IP without routing traffic through a network physically located in India. Legitimate options:
- **India-region cloud VM (Mumbai)** running as a **Tailscale exit node** (`tailscale up --advertise-exit-node`) or WireGuard relay; family devices select that exit node only when needed.
- **India-hosted reverse proxy** (HTTPS SNI routing) if only the app's traffic needs Indian egress.
Both are tunnels/relays (Tailscale is WireGuard-based); "instead of VPN" is not technically possible. Use only for authorized purposes (regional testing, accessing services you are entitled to) — not to evade geo-blocks or impersonate a resident. Check actual egress with `python3 install.py --egress-check`. Risks: ToS/legal, provider data retention, latency, and trust in the relay operator.

## Security checklist

- App listens on `127.0.0.1` only; Docker Compose exposes no LAN/WAN port.
- `.env` chmod 600 and gitignored; random `POSTGRES_PASSWORD` generated by installer.
- Tailscale Serve strips spoofed identity headers and injects `Tailscale-User-Login` (RFC 2047 decoded); non-allowlisted emails get 403.
- Browser request log is local-only (`localStorage`), 30-day / 40-group / 200 KB capped, opt-out and clear controls.
- Keep Tailscale + OPNsense/pfSense patched; rotate plaintext keys in `~/.bashrc` on the dev laptop.

## Verification / rollback

```bash
python3 install.py --check
python3 install.py --dry-run --with-nas --with-tailscale --with-memory-bundle
curl -fsS http://127.0.0.1:5080/api/health
python3 install.py --rollback
tailscale serve reset       # disable remote serving
```

## Secrets bootstrap and flaky Indian broadband

- **Keys never go in the bundle or repo.** On the new mini PC choose one path:
  1. Interactive: `bash install.sh --with-nas --with-tailscale --with-memory-bundle` (hidden prompts, writes `.env` with `0600`).
  2. Prepared file: copy `.env.example` to a secret store (e.g. age/sops-encrypted or USB), fill keys, then `bash install.sh --env-file /secure/path/family.env --non-interactive --with-memory-bundle`. `--env-file` values are never printed.
  3. Windows: `.\install.ps1 --with-nas --with-memory-bundle`.
- **Tailscale join:** `tailscale up` then `bash scripts/setup-tailscale.sh` (or `--with-tailscale`). No inbound ports or Tailscale auth keys are stored in `bundle/`.
- **Broadband drop / power cut resilience:** `docker compose pull` is resumable; if an install fails mid-way, `python3 install.py --rollback` reverts journaled actions, then re-run the same command. Enable BIOS power-on-after-loss and a UPS; keep `bundle/` (SHA256-verified, 336 KB) on the host as the durable memory/search-data snapshot. `history.events: 0` on a fresh install is expected — the exported agentic memory lives in `bundle/memory/` and is browsable in the UI under **Agentic memory & exported data**.
- **Bundle integrity:** `bundle/manifest.json` has `schema_version: 1` and per-file SHA256; `install.py --with-memory-bundle` verifies every hash before starting the stack.
