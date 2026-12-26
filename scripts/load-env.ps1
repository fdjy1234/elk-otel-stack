# Dot-sourced by the other scripts. Reads .env, then .env.local on top of it,
# and makes docker compose read the same files.
$envFiles = @(".env")
if (Test-Path ".env.local") { $envFiles += ".env.local" }
$env:COMPOSE_ENV_FILES = $envFiles -join ","

$Config = @{
    ELASTICSEARCH_PORT = "9200"; KIBANA_PORT = "5601"; OTEL_GRPC_PORT = "4317"; OTEL_HTTP_PORT = "4318"
    OTEL_HEALTH_PORT = "13133"; LOGSTASH_PORT_BEATS = "5044"; LOGSTASH_PORT_SYSLOG = "5000"; LOGSTASH_PORT_JSON = "8081"
}
foreach ($file in $envFiles) {
    Get-Content $file | Where-Object { $_ -match '^[A-Za-z_][A-Za-z0-9_]*=' } | ForEach-Object {
        $key, $value = $_ -split '=', 2
        $Config[$key] = $value
    }
}
