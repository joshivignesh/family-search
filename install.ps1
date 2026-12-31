# Family Search — Windows entrypoint. Delegates to the unified Python installer.
# Requires Python 3 + Docker Desktop (WSL2). All flags from install.py work here.
$ErrorActionPreference = 'Stop'
$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
Set-Location $ScriptDir
$py = Get-Command python -ErrorAction SilentlyContinue
if (-not $py) { $py = Get-Command python3 -ErrorAction SilentlyContinue }
if (-not $py) { Write-Error "Python 3 is required (https://www.python.org/downloads/)"; exit 1 }
& $py.Source (Join-Path $ScriptDir "install.py") @args
exit $LASTEXITCODE
