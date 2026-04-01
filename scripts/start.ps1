# =============================================================================
# ELK + OpenTelemetry Stack - Startup Script (PowerShell)
# =============================================================================
$ErrorActionPreference = "Stop"

$ProjectDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
Set-Location $ProjectDir

Write-Host "=============================================" -ForegroundColor Cyan
Write-Host " Enterprise ELK + OpenTelemetry Stack" -ForegroundColor Cyan
Write-Host " Starting all services..." -ForegroundColor Cyan
Write-Host "=============================================" -ForegroundColor Cyan

# Check Docker
try {
    docker info | Out-Null
} catch {
    Write-Host "ERROR: Docker is not running or not installed." -ForegroundColor Red
    exit 1
}

# Load .env
$envFile = Join-Path $ProjectDir ".env"
if (Test-Path $envFile) {
    Write-Host "Loading environment from .env"
    Get-Content $envFile | Where-Object { $_ -notmatch '^\s*#' -and $_ -match '=' } | ForEach-Object {
        $parts = $_ -split '=', 2
        [Environment]::SetEnvironmentVariable($parts[0].Trim(), $parts[1].Trim(), "Process")
    }
}

$ElasticPassword = $env:ELASTIC_PASSWORD
if (-not $ElasticPassword) { $ElasticPassword = "ChangeMeToASecurePassword!" }

# Start Elasticsearch
Write-Host ""
Write-Host "Starting Elasticsearch..." -ForegroundColor Yellow
docker compose up -d elasticsearch

Write-Host "Waiting for Elasticsearch to be healthy..."
$maxRetries = 30
$retry = 0
do {
    Start-Sleep -Seconds 5
    $retry++
    try {
        $response = Invoke-RestMethod -Uri "http://localhost:9200/_cluster/health" `
            -Headers @{Authorization = "Basic " + [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("elastic:$ElasticPassword"))} `
            -ErrorAction SilentlyContinue
        if ($response.status) {
            Write-Host " Elasticsearch is ready! (status: $($response.status))" -ForegroundColor Green
            break
        }
    } catch {
        Write-Host "." -NoNewline
    }
} while ($retry -lt $maxRetries)

if ($retry -ge $maxRetries) {
    Write-Host "WARNING: Elasticsearch may not be ready yet." -ForegroundColor Yellow
}

# Run setup
Write-Host ""
Write-Host "Running setup container..." -ForegroundColor Yellow
docker compose up setup

# Start remaining services
Write-Host ""
Write-Host "Starting remaining services..." -ForegroundColor Yellow
docker compose up -d logstash kibana otel-collector filebeat

Write-Host ""
Write-Host "=============================================" -ForegroundColor Green
Write-Host " All services started!" -ForegroundColor Green
Write-Host "=============================================" -ForegroundColor Green
Write-Host ""
Write-Host " Endpoints:" -ForegroundColor White
Write-Host "  - Elasticsearch : http://localhost:9200"
Write-Host "  - Kibana         : http://localhost:5601"
Write-Host "  - OTEL gRPC      : localhost:4317"
Write-Host "  - OTEL HTTP      : http://localhost:4318"
Write-Host "  - Logstash Beats : localhost:5044"
Write-Host "  - OTEL Health    : http://localhost:13133"
Write-Host ""
Write-Host " Credentials:" -ForegroundColor White
Write-Host "  - Username: elastic"
Write-Host "  - Password: (see .env ELASTIC_PASSWORD)"
Write-Host ""
Write-Host " Run 'docker compose logs -f' to monitor logs" -ForegroundColor Yellow
Write-Host "=============================================" -ForegroundColor Green
