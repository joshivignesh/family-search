# Family Search

Single-folder, one-click-installable Kagi-style family search app with a private per-user Search Memory Ledger.

**Unified installer (Linux / Windows / OpenWrt edge):** `python3 install.py` — Python 3 stdlib only. Run `python3 install.py --check`, `--dry-run`, then `python3 install.py` (add `--with-nas --with-tailscale`). Rollback: `python3 install.py --rollback`. Full NAS + OPNsense/pfSense firewall/DNS + Indian-IP honesty architecture: [docs/DEPLOYMENT_FINAL.md](docs/DEPLOYMENT_FINAL.md). Legacy `install.sh` / `install.ps1` remain available.

## Quick start — Linux (always-on mini PC)

```bash
./install.sh
```

The installer will:
1. Verify `docker` + `docker compose` are present.
2. Prompt for `SERPER_API_KEY` and `PERPLEXITY_API_KEY` (no echo).
3. Write `.env` from `.env.example` (not echoed, never committed; chmod 600).
4. Build the .NET app (`docker compose build`).
5. Start the stack (`docker compose up -d`): app on port **5080** + Postgres 16 + pgvector.
6. Optionally run `scripts/setup-tailscale.sh`.
7. Print the local URL (`http://localhost:5080`).

Make it executable first if needed: `chmod +x install.sh scripts/setup-tailscale.sh`.

## Quick start — Windows

Open PowerShell in the folder and run:

```powershell
Set-ExecutionPolicy -Scope Process Bypass
.\install.ps1
```

Same flow: prompts (no echo), `.env` from `.env.example`, `docker compose build && up -d`.
Tailscale Serve is configured on the Linux host (see below).

## Configuration

| Variable | Required | Purpose |
|---|---|---|
| `SERPER_API_KEY` | yes | Google Search via Serper |
| `PERPLEXITY_API_KEY` | yes | Perplexity Search |
| `PERPLEXITY_SEARCH_TYPE` | no | `fast` (default) or `standard` |
| `OPENROUTER_API_KEY` | no | Opt-in grounded Synthesize / Smart rerank for OpenRouter models in the top-10 picker |
| `FIREWORKS_API_KEY` | no | Opt-in grounded Synthesize / Smart rerank for Fireworks models in the top-10 picker |
| `MODEL_SUBSCRIPTIONS` | no | Catalog scope (default `openrouter,fireworks-ai`) |
| `ADMIN_EMAILS` | no | Comma-separated emails granted admin role in addition to family policy |
| `AGE_MIRROR_URL` | no | AGE memory mirror URL (empty = disabled) |
| `DATABASE_URL` | no | Postgres connection string (defaults to compose service) |
| `POSTGRES_USER` / `POSTGRES_PASSWORD` / `POSTGRES_DB` | no | Container credentials |

## Tailscale Serve (private, no domain) — browse from any device on your tailnet

Works on this laptop now and on the mini PC later. The app binds only to `127.0.0.1:5080`; Tailscale Serve proxies `https://<host>.<tailnet>.ts.net` (port 443, **no `:5080` suffix**) to localhost:5080.

One-time install + login on the host (run in your own terminal; sudo password is never given to the agent):

```bash
curl -fsSL https://tailscale.com/install.sh | sh
sudo tailscale up        # sign in with the same Tailscale account on every device
```

Start serving (idempotent, safe to re-run on the laptop or the future mini PC):

```bash
bash scripts/setup-tailscale.sh
# equivalent: tailscale serve --bg 5080 http://127.0.0.1:5080
tailscale serve status
```

Then open `https://<host>.<tailnet>.ts.net` on **any signed-in device** (phone, tablet, other laptop). The URL is printed by `bash scripts/setup-tailscale.sh`. Never use `tailscale funnel` — Serve keeps traffic inside the tailnet and injects `Tailscale-User-Login` identity headers so each family member gets their own allowlisted role and private history. Disable with `tailscale serve reset`.

## Add the search URL to any device browser

1. **Autodiscover (desktop Chrome/Edge/Firefox):** visit `https://<host>.<tailnet>.ts.net` once — `/opensearch.xml` is advertised via `<link rel="search">`, so the browser can add "Family Search".
2. **Manual default search engine (Chrome/Edge/Firefox desktop):** Settings → Search engine → Manage search engines → Add:
   - Name: `Family Search`
   - Shortcut: `family`
   - URL with `%s`: `https://<host>.<tailnet>.ts.net/?q=%s`
   Then select it as default (or type `family` + Tab in the address bar).
3. **Android Chrome:** Settings → Search engine → Add search engine → Name `Family Search`, Shortcut `family`, URL `https://<host>.<tailnet>.ts.net/?q=%s`.
4. **iOS Safari:** Safari has a fixed regional engine list; add a bookmark or Home Screen shortcut to `https://<host>.<tailnet>.ts.net` and open it directly.
5. **Browser address bar from anywhere:** open the tailnet URL directly and search, or use the bookmark. All devices must be signed into the same Tailscale tailnet.

Private/incognito windows do not consistently apply custom search engines or `policies.json` — open the tailnet URL directly or configure it inside the private profile. The JSON API is `/api/search` (POST); the browser search URL is `/?q=<terms>`.

## Rollback

```bash
docker compose down        # stop and remove containers
docker compose down -v     # also remove the postgres volume (destructive)
rm .env                    # remove local secrets
```

Restore from a backup: see below, then `docker compose up -d`.

## Backup

```bash
# Dump
docker compose exec postgres pg_dump -U familysearch familysearch > backup-$(date +%F).sql

# Restore
docker compose exec -T postgres psql -U familysearch familysearch < backup-YYYY-MM-DD.sql
```

For the Postgres volume: `docker run --rm -v family-search-pgdata:/data -v "$PWD":/backup alpine tar czf /backup/pgdata.tgz -C /data .`

## Secrets hygiene

- `.env` is in `.gitignore` and `chmod 600`; never commit it.
- `.env.example` contains only placeholder values.
- API keys are read at install time and at runtime by the app; they are never logged by the installer beyond a confirmation line.

## Ports

- `5080` — app (HTTP)
- `5432` — Postgres **internal only** (`expose` inside Docker network; not published to the host)
