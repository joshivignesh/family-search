# Family Search — one-click installer (Windows PowerShell)
# Prompts for API keys without echo, writes .env, builds the app, starts docker compose.
$ErrorActionPreference = 'Stop'

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $ScriptDir

Write-Host "=== Family Search installer (Windows) ==="

# --- Preconditions ---
if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
  Write-Error "docker not found. Install Docker Desktop first."
  exit 1
}
docker compose version | Out-Null
if ($LASTEXITCODE -ne 0) {
  Write-Error "'docker compose' plugin not found."
  exit 1
}

# --- Prompts (no echo) ---
$SerperKey = Read-Host -Prompt "SERPER_API_KEY (Google Search, https://serper.dev)" -AsSecureString
$SerperPlain = [Runtime.InteropServices.Marshal]::PtrToStringAuto(
  [Runtime.InteropServices.Marshal]::SecureStringToBSTR($SerperKey))
$PerplexityKey = Read-Host -Prompt "PERPLEXITY_API_KEY (https://docs.perplexity.ai)" -AsSecureString
$PerplexityPlain = [Runtime.InteropServices.Marshal]::PtrToStringAuto(
  [Runtime.InteropServices.Marshal]::SecureStringToBSTR($PerplexityKey))
$PSearchType = Read-Host -Prompt "PERPLEXITY_SEARCH_TYPE [fast|standard] (default: fast)"
if ([string]::IsNullOrWhiteSpace($PSearchType)) { $PSearchType = "fast" }
$AgeUrl = Read-Host -Prompt "AGE_MIRROR_URL (optional, Enter to skip)"

if ([string]::IsNullOrWhiteSpace($SerperPlain) -or [string]::IsNullOrWhiteSpace($PerplexityPlain)) {
  Write-Error "Both API keys are required. Re-run and provide them."
  exit 1
}

# --- Write .env from .env.example ---
$envContent = Get-Content ".env.example" -Raw
$envContent = $envContent -replace '(?m)^SERPER_API_KEY=.*$', "SERPER_API_KEY=$SerperPlain"
$envContent = $envContent -replace '(?m)^PERPLEXITY_API_KEY=.*$', "PERPLEXITY_API_KEY=$PerplexityPlain"
$envContent = $envContent -replace '(?m)^PERPLEXITY_SEARCH_TYPE=.*$', "PERPLEXITY_SEARCH_TYPE=$PSearchType"
$envContent = $envContent -replace '(?m)^AGE_MIRROR_URL=.*$', "AGE_MIRROR_URL=$AgeUrl"
# Strip trailing CR if any (CRLF-safe)
Set-Content -Path ".env" -Value $envContent -NoNewline -Encoding UTF8

Write-Host ".env written (not echoed, not committed)."

# --- Build and start ---
docker compose build
docker compose up -d

$LocalUrl = "http://localhost:5080"
Write-Host ""
Write-Host "Local URL:  $LocalUrl"
Write-Host "Health:     $LocalUrl/api/health"

# --- Optional Tailscale (Windows uses install guided in README; Serve runs on the Linux host) ---
$TsReply = Read-Host -Prompt "Optional Tailscale Serve setup is a Linux host task (see README). Skip? [Y/n]"
if ($TsReply -notmatch '^(y|Y|yes|YES)$' -and $TsReply -ne '') {
  Write-Host "Use 'tailscale serve' on the Linux host: see scripts/setup-tailscale.sh"
}

Write-Host ""
Write-Host "Done. To restart: docker compose restart | to stop: docker compose down"
Write-Host "Rollback: docker compose down && Remove-Item .env (see README.md)"
