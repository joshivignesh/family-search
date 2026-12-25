#!/usr/bin/env bash
# Optional Tailscale Serve setup for Family Search (Linux).
# Requires: tailscale CLI installed and 'tailscale up' already run.
# Adds a Serve proxy on 5080 -> localhost:5080.
set -euo pipefail

PORT="${PORT:-5080}"

command -v tailscale >/dev/null 2>&1 || { echo "ERROR: tailscale not found. Install Tailscale first." >&2; exit 1; }
tailscale status >/dev/null 2>&1 || { echo "ERROR: tailscale not authenticated. Run 'tailscale up' first." >&2; exit 1; }

echo "Configuring Tailscale Serve on port ${PORT} -> http://localhost:${PORT}"
tailscale serve --bg "${PORT}" http://localhost:"${PORT}" || {
  echo "ERROR: tailscale serve failed." >&2
  exit 1
}

SERVE_URL="http://$(tailscale status --json 2>/dev/null | python3 -c 'import sys,json; d=json.load(sys.stdin); print(d.get("Self",{}).get("DNSName","").rstrip("."))' 2>/dev/null):${PORT}"

echo "Tailscale Serve configured. App reachable at: ${SERVE_URL}"
echo "Verify with: tailscale serve status"
echo "Disable with: tailscale serve reset"
