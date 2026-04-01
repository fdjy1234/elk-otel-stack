# =============================================================================
# ELK + OpenTelemetry Stack - Health Check Script (PowerShell)
# =============================================================================
$ErrorActionPreference = "SilentlyContinue"

$ProjectDir = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)

# Load .env
$envFile = Join-Path $ProjectDir ".env"
if (Test-Path $envFile) {
    Get-Content $envFile | Where-Object { $_ -notmatch '^\s*#' -and $_ -match '=' } | ForEach-Object {
        $parts = $_ -split '=', 2
        [Environment]::SetEnvironmentVariable($parts[0].Trim(), $parts[1].Trim(), "Process")
    }
}

$ElasticPassword = if ($env:ELASTIC_PASSWORD) { $env:ELASTIC_PASSWORD } else { "ChangeMeToASecurePassword!" }
$headers = @{Authorization = "Basic " + [Convert]::ToBase64String([Text.Encoding]::ASCII.GetBytes("elastic:$ElasticPassword"))}

Write-Host "=============================================" -ForegroundColor Cyan
Write-Host " ELK + OpenTelemetry Stack - Health Check" -ForegroundColor Cyan
Write-Host "=============================================" -ForegroundColor Cyan
Write-Host ""

# Elasticsearch
Write-Host -NoNewline "[Elasticsearch]  "
try {
    $es = Invoke-RestMethod -Uri "http://localhost:9200/_cluster/health" -Headers $headers -TimeoutSec 5
    Write-Host "OK (status: $($es.status), nodes: $($es.number_of_nodes))" -ForegroundColor Green
} catch {
    Write-Host "FAILED - Cannot connect" -ForegroundColor Red
}

# Logstash
Write-Host -NoNewline "[Logstash]       "
try {
    $ls = Invoke-RestMethod -Uri "http://localhost:9600/_node/stats" -TimeoutSec 5
    Write-Host "OK" -ForegroundColor Green
} catch {
    Write-Host "FAILED - Cannot connect" -ForegroundColor Red
}

# Kibana
Write-Host -NoNewline "[Kibana]         "
try {
    $kb = Invoke-RestMethod -Uri "http://localhost:5601/api/status" -TimeoutSec 10
    Write-Host "OK" -ForegroundColor Green
} catch {
    Write-Host "FAILED - Cannot connect (may still be starting)" -ForegroundColor Yellow
}

# OTEL Collector
Write-Host -NoNewline "[OTEL Collector] "
try {
    $otel = Invoke-WebRequest -Uri "http://localhost:13133/" -TimeoutSec 5
    Write-Host "OK" -ForegroundColor Green
} catch {
    Write-Host "FAILED - Cannot connect" -ForegroundColor Red
}

# Container Status
Write-Host ""
Write-Host "--- Container Status ---" -ForegroundColor Yellow
Set-Location $ProjectDir
docker compose ps

# Indices
Write-Host ""
Write-Host "--- Elasticsearch Indices ---" -ForegroundColor Yellow
try {
    $indices = Invoke-RestMethod -Uri "http://localhost:9200/_cat/indices?v&h=health,status,index,docs.count,store.size" -Headers $headers -TimeoutSec 5
    Write-Host $indices
} catch {
    Write-Host "Cannot retrieve indices"
}

Write-Host ""
Write-Host "=============================================" -ForegroundColor Cyan
