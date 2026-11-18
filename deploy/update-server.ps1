# Run on the SERVER, in the folder that contains hour-report.tar + docker-compose.yml.
# Loads the new image and recreates the container. Data (volume) is kept.
# Usage:  powershell -ExecutionPolicy Bypass -File C:\HourReport\update-server.ps1
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

function Run($exe, [string[]]$argv) {
    & $exe @argv
    if ($LASTEXITCODE -ne 0) { throw "$exe $($argv -join ' ') failed (exit $LASTEXITCODE)" }
}

# Docker engine must be running (Docker Desktop: "Engine running").
# (PowerShell 5.1 turns redirected stderr into errors when ErrorActionPreference=Stop -> relax it here.)
$ErrorActionPreference = "Continue"
docker version --format "{{.Server.Version}}" *> $null
$engineOk = ($LASTEXITCODE -eq 0)
$ErrorActionPreference = "Stop"
if (-not $engineOk) { throw "Docker engine is not running. Start Docker Desktop and try again." }

foreach ($f in @("hour-report.tar", "docker-compose.yml")) {
    if (-not (Test-Path $f)) { throw "Missing $f in $PSScriptRoot" }
}

Write-Host "== Load image" -ForegroundColor Cyan
Run docker @("load", "-i", "hour-report.tar")

Write-Host "== Recreate container" -ForegroundColor Cyan
Run docker @("compose", "up", "-d", "--force-recreate")

Write-Host "== Remove old unused images" -ForegroundColor Cyan
docker image prune -f | Out-Null

Start-Sleep -Seconds 5
docker ps --filter "name=hour-report" --format "table {{.Names}}\t{{.Status}}\t{{.Ports}}"
try {
    $r = Invoke-WebRequest -UseBasicParsing -TimeoutSec 10 http://localhost:8080/api/config
    Write-Host "OK: http://localhost:8080 is up (HTTP $($r.StatusCode))" -ForegroundColor Green
} catch {
    Write-Host "App not answering yet. Check logs: docker logs hour-report --tail 50" -ForegroundColor Yellow
}
