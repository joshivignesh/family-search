#!/usr/bin/env bash
# Family Search — one-click installer (Linux)
# Prompts for API keys (no echo), writes .env, builds the app, starts docker compose.
set -euo pipefail

SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

ENV_FILE=".env"
EXAMPLE_FILE=".env.example"

echo "=== Family Search installer (Linux) ==="

# --- Preconditions ---
command -v docker >/dev/null 2>&1 || { echo "ERROR: docker not found. Install Docker (or Docker Desktop) first." >&2; exit 1; }
docker compose version >/dev/null 2>&1 || { echo "ERROR: 'docker compose' plugin not found." >&2; exit 1; }

# --- Prompts (no echo) ---
read -rsp "SERPER_API_KEY (Google Search, from https://serper.dev): " SERPER_API_KEY; echo
read -rsp "PERPLEXITY_API_KEY (from https://docs.perplexity.ai): " PERPLEXITY_API_KEY; echo
read -rp "PERPLEXITY_SEARCH_TYPE [fast|standard] (default: fast): " PSTIME
PSTIME="${PSTIME:-fast}"
read -rp "AGE_MIRROR_URL (optional, Enter to skip): " AGE_URL

if [ -z "${SERPER_API_KEY}" ] || [ -z "${PERPLEXITY_API_KEY}" ]; then
  echo "ERROR: both API keys are required. Re-run and provide them." >&2
  exit 1
fi

# --- Write .env from .env.example (never commit) ---
if [ ! -f "$EXAMPLE_FILE" ]; then
  echo "ERROR: $EXAMPLE_FILE missing." >&2
  exit 1
fi
cp "$EXAMPLE_FILE" "$ENV_FILE"
# Strip any pre-existing placeholder values and set real ones.
sed -i.bak -e "s|^SERPER_API_KEY=.*|SERPER_API_KEY=${SERPER_API_KEY}|" \
          -e "s|^PERPLEXITY_API_KEY=.*|PERPLEXITY_API_KEY=${PERPLEXITY_API_KEY}|" \
          -e "s|^PERPLEXITY_SEARCH_TYPE=.*|PERPLEXITY_SEARCH_TYPE=${PSTIME}|" \
          -e "s|^AGE_MIRROR_URL=.*|AGE_MIRROR_URL=${AGE_URL}|" \
          "$ENV_FILE"
rm -f "${ENV_FILE}.bak"
chmod 600 "$ENV_FILE"

echo ".env written (not echoed, not committed)."

# --- Build and start ---
docker compose build
docker compose up -d

echo
URL="http://127.0.0.1:5080"
echo "Local URL:   ${URL} (loopback only — host port is not exposed beyond localhost)"
echo "Health:      ${URL}/api/health"
echo "NOTE: the app port stays loopback-only; do NOT port-forward it on the host or expose it on LAN."

# --- Optional Tailscale ---
read -rp "Set up Tailscale Serve now? [y/N]: " TS_REPLY
if [[ "${TS_REPLY,,}" == "y" || "${TS_REPLY,,}" == "yes" ]]; then
  bash scripts/setup-tailscale.sh
fi

echo
echo "Done. To restart: docker compose restart | to stop: docker compose down"
echo "Rollback: docker compose down && rm .env (see README.md)"
