# =============================================================================
# ELK + OpenTelemetry Stack - Startup Script (PowerShell)
# =============================================================================
$ErrorActionPreference = "Stop"

Set-Location (Split-Path -Parent $PSScriptRoot)

Write-Host "=============================================" -ForegroundColor Cyan
Write-Host " Enterprise ELK + OpenTelemetry Stack" -ForegroundColor Cyan
Write-Host " Starting all services..." -ForegroundColor Cyan
Write-Host "=============================================" -ForegroundColor Cyan

if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
    Write-Host "ERROR: Docker is not installed or not in PATH." -ForegroundColor Red
    exit 1
}

. "$PSScriptRoot/load-env.ps1"
Write-Host "Loading environment from $env:COMPOSE_ENV_FILES"

Write-Host ""
Write-Host "Starting services and waiting for them to become healthy (a few minutes)..." -ForegroundColor Yellow
# docker writes progress to stderr, which must not count as a PowerShell error
$ErrorActionPreference = "Continue"
docker compose up -d --wait --wait-timeout 600
if ($LASTEXITCODE -ne 0) {
    Write-Host ""
    Write-Host "ERROR: Docker is not running, or not every service became healthy:" -ForegroundColor Red
    docker compose ps -a
    Write-Host "Inspect with: docker compose logs <service>"
    exit 1
}

Write-Host ""
Write-Host "=============================================" -ForegroundColor Green
Write-Host " All services are healthy!" -ForegroundColor Green
Write-Host "=============================================" -ForegroundColor Green
Write-Host ""
Write-Host " Endpoints:"
Write-Host "  - Elasticsearch  : http://localhost:$($Config.ELASTICSEARCH_PORT)"
Write-Host "  - Kibana         : http://localhost:$($Config.KIBANA_PORT)"
Write-Host "  - OTEL gRPC      : localhost:$($Config.OTEL_GRPC_PORT)"
Write-Host "  - OTEL HTTP      : http://localhost:$($Config.OTEL_HTTP_PORT)"
Write-Host "  - Logstash Beats : localhost:$($Config.LOGSTASH_PORT_BEATS)"
Write-Host "  - Logstash Syslog: localhost:$($Config.LOGSTASH_PORT_SYSLOG) (TCP/UDP)"
Write-Host "  - Logstash JSON  : http://localhost:$($Config.LOGSTASH_PORT_JSON)"
Write-Host "  - OTEL Health    : http://localhost:$($Config.OTEL_HEALTH_PORT)"
Write-Host ""
Write-Host " Credentials:"
Write-Host "  - Username: elastic"
Write-Host "  - Password: (ELASTIC_PASSWORD in .env or .env.local)"
Write-Host ""
Write-Host " Run 'docker compose logs -f' to monitor logs" -ForegroundColor Yellow
