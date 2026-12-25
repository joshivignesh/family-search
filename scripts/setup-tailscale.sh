#!/usr/bin/env bash
# Optional Tailscale Serve setup for Family Search (Linux).
# Requires: tailscale CLI installed and 'tailscale up' already run.
# App listens on 127.0.0.1:5080 only (loopback); Tailscale Serve proxies https://<dnsname> -> localhost:5080.
set -euo pipefail

PORT="${PORT:-5080}"

command -v tailscale >/dev/null 2>&1 || { echo "ERROR: tailscale not found. Install Tailscale first." >&2; exit 1; }
tailscale status >/dev/null 2>&1 || { echo "ERROR: tailscale not authenticated. Run 'tailscale up' first." >&2; exit 1; }

DNSNAME="$(tailscale status --json 2>/dev/null | python3 -c 'import sys,json; d=json.load(sys.stdin); print(d.get("Self",{}).get("DNSName","").rstrip("."))' 2>/dev/null)"

echo "Configuring Tailscale Serve on ${PORT} -> http://127.0.0.1:${PORT} (loopback only)"
tailscale serve --bg "${PORT}" "http://127.0.0.1:${PORT}" || {
  echo "ERROR: tailscale serve failed." >&2
  exit 1
}

if [ -n "${DNSNAME}" ]; then
  echo "Tailscale Serve configured. App reachable at: https://${DNSNAME}"
else
  echo "Tailscale Serve configured. Inspect with: tailscale serve status"
fi
echo "WARNING: the host port stays loopback-only (127.0.0.1:${PORT}); external access goes through Tailscale Serve."
echo "Do NOT port-forward ${PORT} on the host or expose it on LAN."
echo "Verify with: tailscale serve status"
echo "Disable with: tailscale serve reset"
