#!/usr/bin/env python3
"""Family Search — one unified installer for Linux, Windows and OpenWrt edge.

Stdlib only (Python 3.8+). Run `python3 install.py --check` or `--dry-run` first.
Never prints secrets; .env is chmod 600 and gitignored.

Modes:
  host   Linux or Windows host running Docker Compose (.NET 10 app + Postgres + optional NAS)
  edge   OpenWrt router acting only as Tailscale Serve / DNS edge; app runs on a LAN host
  auto   detect OpenWrt -> edge, Linux/Windows -> host
"""
from __future__ import annotations

import argparse
import dataclasses
import difflib
import getpass
import ipaddress
import json
import os
import platform
import secrets
import shutil
import socket
import stat
import subprocess
import sys
import time
import urllib.error
import urllib.request
from pathlib import Path

ROOT = Path(__file__).resolve().parent
STATE = ROOT / ".installer"
JOURNAL = STATE / "journal.json"
BACKUPS = STATE / "backups"


@dataclasses.dataclass
class Caps:
    os: str
    arch: str
    is_openwrt: bool
    docker: bool
    compose: bool
    systemctl: bool
    procd: bool
    uci: bool
    tailscale: bool
    ram_gb: float
    disk_free_gb: float

    @classmethod
    def detect(cls) -> "Caps":
        system = platform.system()
        openwrt = Path("/etc/openwrt_release").exists() and shutil.which("opkg") is not None
        docker = bool(shutil.which("docker")) and _ok(["docker", "info"], timeout=12)
        compose = docker and _ok(["docker", "compose", "version"], timeout=12)
        try:
            ram = round(os.sysconf("SC_PAGE_SIZE") * os.sysconf("SC_PHYS_PAGES") / 1e9, 1)
        except Exception:
            ram = 0.0
        try:
            disk = round(shutil.disk_usage(ROOT).free / 1e9, 1)
        except Exception:
            disk = 0.0
        return cls(
            os="OpenWrt" if openwrt else system,
            arch=platform.machine(),
            is_openwrt=openwrt,
            docker=docker,
            compose=compose,
            systemctl=bool(shutil.which("systemctl")) and not openwrt,
            procd=Path("/sbin/procd").exists(),
            uci=shutil.which("uci") is not None,
            tailscale=shutil.which("tailscale") is not None,
            ram_gb=ram,
            disk_free_gb=disk,
        )


def _ok(cmd: list[str], timeout: int = 15) -> bool:
    try:
        return subprocess.run(cmd, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=timeout).returncode == 0
    except Exception:
        return False


def run(cmd: list[str] | str, *, shell: bool = False, check: bool = True, timeout: int = 900, cwd=None) -> subprocess.CompletedProcess:
    return subprocess.run(cmd, shell=shell, check=check, timeout=timeout, cwd=cwd)


def world_readable(path: Path) -> bool:
    try:
        return bool(path.stat().st_mode & (stat.S_IRGRP | stat.S_IROTH))
    except FileNotFoundError:
        return False


class Executor:
    def __init__(self, dry_run: bool, force: bool):
        self.dry_run = dry_run
        self.force = force
        self.entries: list[dict] = []
        STATE.mkdir(exist_ok=True)
        if JOURNAL.exists():
            try:
                self.entries = json.loads(JOURNAL.read_text(encoding="utf-8"))
            except Exception:
                self.entries = []

    def backup(self, path: Path) -> Path | None:
        # Never copy plaintext secrets into incremental backups.
        if not path.exists() or path.name == ".env":
            return None
        stamp = time.strftime("%Y%m%d-%H%M%S")
        dest = BACKUPS / stamp / path.name
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(path, dest)
        return dest

    def persist(self):
        JOURNAL.write_text(json.dumps(self.entries, indent=2), encoding="utf-8")

    def step(self, name: str, execute, undo_cmd: list[str] | None = None):
        print(f"[{'DRY ' if self.dry_run else 'RUN '}] {name}")
        if self.dry_run:
            if undo_cmd:
                print(f"    rollback: {' '.join(undo_cmd)}")
            return
        try:
            execute()
            self.entries.append({"step": name, "ts": time.strftime("%Y-%m-%dT%H:%M:%S"),
                                 "undo_cmd": undo_cmd or []})
            self.persist()
        except Exception as exc:
            print(f"ERROR in step '{name}': {exc}", file=sys.stderr)
            print("Rolling back completed steps...", file=sys.stderr)
            self.rollback()
            raise

    def rollback(self):
        if not self.entries:
            print("No journal entries to roll back.")
            return
        print(f"Rolling back {len(self.entries)} journaled steps (inverse commands reverse order).")
        failed = []
        for entry in reversed(self.entries):
            cmd = entry.get("undo_cmd") or []
            if not cmd:
                continue
            print("  undo:", " ".join(cmd))
            try:
                run(cmd, check=False, timeout=300)
            except Exception as exc:
                failed.append((cmd, str(exc)))
        self.entries.clear()
        self.persist()
        if failed:
            print("Some undo commands failed; finish manually:", file=sys.stderr)
            for cmd, err in failed:
                print(" ", " ".join(cmd), "->", err, file=sys.stderr)


def prompt_secret(name: str, current: str = "") -> str:
    value = getpass.getpass(f"{name} (Enter to keep existing): ").strip()
    return value or current


def load_existing_env() -> dict[str, str]:
    env_file = ROOT / ".env"
    out: dict[str, str] = {}
    if not env_file.exists():
        return out
    for line in env_file.read_text(encoding="utf-8").splitlines():
        line = line.strip()
        if line and not line.startswith("#") and "=" in line:
            k, v = line.split("=", 1)
            if k.isidentifier():
                out[k] = v.strip()
    return out


def build_env_interactive(existing: dict[str, str]) -> str:
    example = (ROOT / ".env.example").read_text(encoding="utf-8")
    updates = {
        "SERPER_API_KEY": prompt_secret("SERPER_API_KEY (Google Search)", existing.get("SERPER_API_KEY", "")),
        "PERPLEXITY_API_KEY": prompt_secret("PERPLEXITY_API_KEY", existing.get("PERPLEXITY_API_KEY", "")),
        "OPENROUTER_API_KEY": prompt_secret("OPENROUTER_API_KEY (optional, AI actions)", existing.get("OPENROUTER_API_KEY", "")),
        "FIREWORKS_API_KEY": prompt_secret("FIREWORKS_API_KEY (optional, AI actions)", existing.get("FIREWORKS_API_KEY", "")),
        "POSTGRES_PASSWORD": existing.get("POSTGRES_PASSWORD") or secrets.token_urlsafe(24),
        "PERPLEXITY_BASE_URL": existing.get("PERPLEXITY_BASE_URL", "https://api.perplexity.ai/v1"),
        "PERPLEXITY_SEARCH_TYPE": existing.get("PERPLEXITY_SEARCH_TYPE", "fast"),
        "MODEL_SUBSCRIPTIONS": existing.get("MODEL_SUBSCRIPTIONS", "openrouter,fireworks-ai"),
    }
    lines = []
    for line in example.splitlines():
        if "=" in line and not line.startswith("#"):
            k = line.split("=", 1)[0].strip()
            if k in updates:
                line = f"{k}={updates[k]}"
        lines.append(line)
    for k, v in updates.items():
        if not any(l.startswith(k + "=") for l in lines):
            lines.append(f"{k}={v}")
    return "\n".join(lines).rstrip() + "\n"


def write_env(text: str, ex: Executor):
    path = ROOT / ".env"
    old = path.read_text(encoding="utf-8") if path.exists() else ""
    if path.exists() and world_readable(path):
        print("WARNING: existing .env is group/world-readable; rewriting with 0600 permissions.")
    def apply():
        # Create with mode 0600 atomically so secrets are never briefly world-readable.
        fd = os.open(path, os.O_WRONLY | os.O_CREAT | os.O_TRUNC, 0o600)
        with os.fdopen(fd, "w", encoding="utf-8") as fh:
            fh.write(text)
        if os.name == "nt":
            try:
                subprocess.run(["icacls", str(path), "/inheritance:r", "/grant", f"{os.environ.get('USERNAME', os.environ.get('USER', 'Users'))}:F"],
                               stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, check=False)
            except Exception:
                print("WARNING: Windows NTFS ACL not tightened; restrict .env permissions manually.")
    diff = "".join(difflib.unified_diff(old.splitlines(True), text.splitlines(True), fromfile=".env (old)", tofile=".env (new)"))
    if diff:
        print("Planned .env change (values redacted):")
        for line in diff.splitlines():
            if line.startswith(("+", "-")) and "=" in line and not line.startswith(("+++", "---")):
                print("  " + line.split("=", 1)[0] + "=***")
    ex.step("Write .env (chmod 600, secrets never echoed)", apply)


def verify_memory_bundle(manifest: Path) -> None:
    import hashlib
    data = json.loads(manifest.read_text(encoding="utf-8"))
    if data.get("schema_version") != 1:
        raise SystemExit("ERROR: unsupported memory bundle schema_version")
    for rel, digest in (data.get("sha256") or {}).items():
        fp = manifest.parent / rel
        if not fp.exists() or hashlib.sha256(fp.read_bytes()).hexdigest() != digest:
            raise SystemExit(f"ERROR: memory bundle integrity failed for {rel}")


def host_plan(ex: Executor, caps: Caps, args):
    if args.env_file:
        text = Path(args.env_file).read_text(encoding="utf-8")
        write_env(text, ex)
    elif not args.non_interactive:
        if not (ROOT / ".env.example").exists():
            raise SystemExit("ERROR: .env.example missing")
        write_env(build_env_interactive(load_existing_env()), ex)
    elif not (ROOT / ".env").exists():
        raise SystemExit("ERROR: --non-interactive requires an existing .env or --env-file")

    compose_files = ["-f", "docker-compose.yml"]
    if args.with_nas:
        compose_files += ["-f", "docker-compose.nas.yml"]
    if args.with_memory_bundle or args.export_memory:
        run(["python3", "scripts/export_memory_bundle.py"], cwd=ROOT)
    if args.with_memory_bundle:
        manifest = ROOT / "bundle" / "manifest.json"
        if not manifest.exists():
            raise SystemExit("ERROR: --with-memory-bundle requires bundle/manifest.json.")
        verify_memory_bundle(manifest)
        compose_files += ["-f", "docker-compose.memory.yml"]
    compose = ["docker", "compose", *compose_files]

    # Verify loopback-only binding; refuse to proceed if the compose file exposes 0.0.0.0.
    compose_yaml = (ROOT / "docker-compose.yml").read_text(encoding="utf-8")
    if '"127.0.0.1:5080:5080"' not in compose_yaml:
        raise SystemExit("ERROR: docker-compose.yml must bind 127.0.0.1:5080:5080 (loopback only).")

    ex.step("Build Docker images", lambda: run([*compose, "build"]))
    ex.step("Start services (loopback 127.0.0.1:5080 only)", lambda: run([*compose, "up", "-d"]),
            undo_cmd=[*compose, "down"])
    if args.with_tailscale:
        if caps.os == "Linux":
            ex.step("Configure Tailscale Serve (scripts/setup-tailscale.sh)",
                    lambda: run(["bash", "scripts/setup-tailscale.sh"], cwd=ROOT),
                    undo_cmd=["tailscale", "serve", "reset"])
        else:
            print("WINDOWS TAILSCALE: install Tailscale, run 'tailscale up', then:")
            print("  tailscale serve --bg 5080 http://127.0.0.1:5080")
            print("  Open https://<host>.<tailnet>.ts.net from any signed-in device.")
    print("\nLocal URL: http://127.0.0.1:5080  |  Health: /api/health")
    print("Rollback: python3 install.py --rollback  or  docker compose down")


def edge_plan(ex: Executor, caps: Caps, args):
    host_ip = args.edge_host_ip
    if not host_ip:
        raise SystemExit("ERROR: OpenWrt edge mode requires --edge-host-ip <LAN_IP_OF_APP_HOST>")
    try:
        ipaddress.IPv4Address(host_ip)
    except ipaddress.AddressValueError:
        raise SystemExit("ERROR: --edge-host-ip must be a strict IPv4 address (e.g. 192.168.20.10)")
    if args.dry_run:
        try:
            with socket.create_connection((host_ip, 5080), timeout=2):
                print(f"Reachability probe: {host_ip}:5080 is open")
        except OSError as exc:
            print(f"WARNING: {host_ip}:5080 not reachable from this router ({exc})")
    print("OpenWrt edge mode: Docker/.NET do NOT run on the router; app must run on " + host_ip + ":5080")
    if not caps.tailscale:
        ex.step("Install tailscale on OpenWrt via opkg", lambda: run(["opkg", "update"]))
        ex.step("opkg install tailscale", lambda: run(["opkg", "install", "tailscale"]),
                undo_cmd=["opkg", "remove", "tailscale"])
    ex.step("Authenticate Tailscale (interactive)", lambda: run(["tailscale", "up"]))
    ex.step("Tailscale Serve -> http://" + host_ip + ":5080",
            lambda: run(["tailscale", "serve", "--bg", "5080", "http://" + host_ip + ":5080"]),
            undo_cmd=["tailscale", "serve", "reset"])
    print("Tailnet URL: https://<host>.<tailnet>.ts.net  (no :5080 suffix)")
    print("DNS tip (router UI): point LAN DHCP DNS to OPNsense Unbound / AdGuard; block direct port 53 except resolver.")


def egress_check():
    for url in ["https://ipwho.is/", "https://ipapi.co/json/"]:
        try:
            with urllib.request.urlopen(url, timeout=8) as r:
                d = json.loads(r.read().decode())
                ip = d.get("ip") or d.get("query") or "unknown"
                country = (d.get("country") or d.get("country_code") or "unknown")
                print(f"Observed public egress: IP={ip} country={country} (via {url})")
                print("Note: an Indian-origin IP requires routing through an India-based network "
                      "(India Tailscale exit node / India VPS proxy). No tunnel-free method exists.")
                return
        except Exception as exc:
            print(f"egress probe failed via {url}: {exc}", file=sys.stderr)
    print("Could not determine public egress IP (offline or blocked).")


def main():
    p = argparse.ArgumentParser(description="Family Search unified installer (Linux / Windows / OpenWrt edge)")
    p.add_argument("--check", action="store_true", help="Print detected capabilities as JSON and exit")
    p.add_argument("--dry-run", action="store_true", help="Print plan without changing anything")
    p.add_argument("--mode", choices=["auto", "host", "edge"], default="auto")
    p.add_argument("--with-nas", action="store_true", help="Include NAS overlay (docker-compose.nas.yml)")
    p.add_argument("--with-tailscale", action="store_true", help="Configure Tailscale Serve")
    p.add_argument("--with-memory-bundle", action="store_true", help="Install exported agentic memory + search data bundle (docker-compose.memory.yml)")
    p.add_argument("--export-memory", action="store_true", help="Re-export agentic memory + search data bundle before installing")
    p.add_argument("--edge-host-ip", help="LAN IP of the host running Family Search (required for OpenWrt edge)")
    p.add_argument("--env-file", help="Use a prepared .env file (never printed)")
    p.add_argument("--non-interactive", action="store_true", help="Do not prompt; require existing .env")
    p.add_argument("--egress-check", action="store_true", help="Report current public egress IP/country honestly")
    p.add_argument("--rollback", action="store_true", help="Roll back last journaled actions")
    args = p.parse_args()

    caps = Caps.detect()
    if args.check:
        print(json.dumps(dataclasses.asdict(caps), indent=2))
        return
    if args.egress_check:
        egress_check()
        return
    ex = Executor(args.dry_run, force=False)
    if args.rollback:
        ex.rollback()
        return

    mode = "edge" if caps.is_openwrt else "host" if args.mode == "auto" else args.mode
    print(f"Family Search installer | detected={caps.os} ({caps.arch}) | mode={mode} | dry_run={args.dry_run}")
    if mode == "edge":
        if caps.os != "OpenWrt":
            print("WARNING: edge mode on non-OpenWrt host; safest on a dedicated router.")
        edge_plan(ex, caps, args)
        return
    if not caps.docker or not caps.compose:
        raise SystemExit("ERROR: Docker + 'docker compose' are required on the host. Install Docker first "
                         "(Windows: Docker Desktop with WSL2).")
    host_plan(ex, caps, args)


if __name__ == "__main__":
    main()
