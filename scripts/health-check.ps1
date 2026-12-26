# =============================================================================
# ELK + OpenTelemetry Stack - Health Check Script (PowerShell)
# =============================================================================
# Exits non-zero if any service is down.
Set-Location (Split-Path -Parent $PSScriptRoot)
. "$PSScriptRoot/load-env.ps1"

$auth = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("elastic:$($Config.ELASTIC_PASSWORD)"))
$headers = @{ Authorization = "Basic $auth" }
$esUrl = "http://localhost:$($Config.ELASTICSEARCH_PORT)"
$script:failed = 0

function Test-Service($Name, [scriptblock]$Probe) {
    Write-Host -NoNewline ("[$Name]").PadRight(17)
    $ok = $false
    try { $ok = & $Probe } catch { }
    if ($ok) { Write-Host "OK" -ForegroundColor Green }
    else { Write-Host "FAILED" -ForegroundColor Red; $script:failed = 1 }
}

Write-Host "=============================================" -ForegroundColor Cyan
Write-Host " ELK + OpenTelemetry Stack - Health Check" -ForegroundColor Cyan
Write-Host "=============================================" -ForegroundColor Cyan
Write-Host ""
Test-Service "Elasticsearch" { (Invoke-RestMethod "$esUrl/_cluster/health" -Headers $headers -TimeoutSec 10).status -in "green", "yellow" }
Test-Service "Logstash" { (Invoke-RestMethod "http://localhost:9600/" -TimeoutSec 10).status -eq "green" }
Test-Service "Kibana" { (Invoke-RestMethod "http://localhost:$($Config.KIBANA_PORT)/api/status" -TimeoutSec 10).status.overall.level -eq "available" }
Test-Service "OTEL Collector" { (Invoke-RestMethod "http://localhost:$($Config.OTEL_HEALTH_PORT)/" -TimeoutSec 10).status -eq "Server available" }
# APM Server and Filebeat publish no port, so ask Docker
foreach ($service in "apm-server", "filebeat") {
    Test-Service $service {
        $state = docker inspect $service --format '{{.State.Status}}{{if .State.Health}} {{.State.Health.Status}}{{end}}'
        $state -in "running", "running healthy"
    }
}

Write-Host ""
Write-Host "--- Container Status ---" -ForegroundColor Yellow
docker compose ps -a --format "table {{.Name}}\t{{.Status}}"

Write-Host ""
Write-Host "--- Elasticsearch Data Streams ---" -ForegroundColor Yellow
try { Invoke-RestMethod "$esUrl/_cat/indices/logs-*,metrics-*,traces-*?v&h=health,index,docs.count,store.size&s=index" -Headers $headers -TimeoutSec 10 }
catch { Write-Host "Cannot retrieve data streams" }

exit $script:failed
