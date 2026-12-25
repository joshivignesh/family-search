# Family Search

Single-folder, one-click-installable Kagi-style family search app with a private per-user Search Memory Ledger.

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
| `AGE_MIRROR_URL` | no | AGE memory mirror URL (empty = disabled) |
| `DATABASE_URL` | no | Postgres connection string (defaults to compose service) |
| `POSTGRES_USER` / `POSTGRES_PASSWORD` / `POSTGRES_DB` | no | Container credentials |

## Tailscale Serve (private, no domain)

On the always-on Linux host (not the app machine):

```bash
tailscale status   # must be authenticated
tailscale serve --bg 5080    # or run: bash scripts/setup-tailscale.sh
```

The app is then reachable at `https://<host>.<tailnet>.ts.net:5080`. Never use `tailscale funnel` — Serve keeps traffic inside the tailnet.

Verify: `tailscale serve status`. Disable: `tailscale serve reset`.

## OpenSearch / browser configuration

The app does **not** ship a custom browser. Use OpenSearch-compatible configuration: point your search provider/browser at the app's `/api/search` endpoint and configure your browser's default search to the tailnet URL, e.g. `https://<host>.<tailnet>.ts.net:5080`.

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
- `5432` — Postgres (exposed for tooling; not required externally)
