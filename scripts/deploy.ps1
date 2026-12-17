$scriptPath = $MyInvocation.MyCommand.Path
$scriptDirectory = Split-Path -Parent $scriptPath
Set-Location (Split-Path -Parent $scriptDirectory)

Write-Output "Initializing and updating submodules..."
&git submodule update --init --recursive

Write-Output "Creating a Python environment..."

if (-not (Get-Command uv -ErrorAction SilentlyContinue)) {
    throw "The 'uv' command was not found. See https://docs.astral.sh/uv/getting-started/installation/ for instructions."
}

if (Test-Path -Path ./.venv) {
    Remove-Item ./.venv -Recurse -Force
}
&uv venv
if ($LASTEXITCODE -ne 0) { Write-Error "uv venv failed (exit code $LASTEXITCODE)."; exit 1 }
.\.venv\Scripts\Activate.ps1
Write-Output "Synchronizing environment..."
# No uv.lock is committed here yet, so not --locked as the dome task's deploy.ps1.
&uv sync
if ($LASTEXITCODE -ne 0) { Write-Error "uv sync failed (exit code $LASTEXITCODE)."; exit 1 }
