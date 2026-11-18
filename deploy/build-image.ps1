# Run on the DEV machine (needs Docker Desktop + internet).
# Builds the image and packs everything the server needs into deploy\out\:
#   hour-report.tar, docker-compose.yml, update-server.ps1
# Usage:  powershell -ExecutionPolicy Bypass -File deploy\build-image.ps1
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

function Run($exe, [string[]]$argv) {
    & $exe @argv
    if ($LASTEXITCODE -ne 0) { throw "$exe $($argv -join ' ') failed (exit $LASTEXITCODE)" }
}

Write-Host "== Build image hour-report:latest" -ForegroundColor Cyan
Run docker @("compose", "build")

$out = Join-Path $PSScriptRoot "out"
New-Item -ItemType Directory -Force $out | Out-Null

Write-Host "== Save image -> deploy\out\hour-report.tar" -ForegroundColor Cyan
Run docker @("save", "hour-report:latest", "-o", (Join-Path $out "hour-report.tar"))

Copy-Item (Join-Path $root "docker-compose.server.yml") (Join-Path $out "docker-compose.yml") -Force
Copy-Item (Join-Path $PSScriptRoot "update-server.ps1") $out -Force

$size = "{0:N0} MB" -f ((Get-Item (Join-Path $out "hour-report.tar")).Length / 1MB)
Write-Host ""
Write-Host "Done ($size). Copy ALL files in $out to the server folder (e.g. C:\HourReport), then on the server run:" -ForegroundColor Green
Write-Host "  powershell -ExecutionPolicy Bypass -File C:\HourReport\update-server.ps1"
