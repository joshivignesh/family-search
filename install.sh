#!/usr/bin/env bash
# Family Search — Linux entrypoint. Delegates to the unified Python installer.
# Supports: --check, --dry-run, --with-nas, --with-tailscale, --with-memory-bundle,
#           --export-memory, --non-interactive, --env-file, --egress-check, --rollback.
set -euo pipefail
SCRIPT_DIR="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"
command -v python3 >/dev/null 2>&1 || { echo "ERROR: python3 required" >&2; exit 1; }
exec python3 install.py "$@"
