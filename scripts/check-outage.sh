#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Check That Logs Survive a Platform Outage
# =============================================================================
# Usage: ./scripts/check-outage.sh
# Stops the OTEL Collector for 30s while sample-dotnet-worker keeps working, and
# checks that the logs written meanwhile reach Elasticsearch afterwards, with
# the time they were written at. Takes about two minutes. The platform and the
# .NET samples must be running. The worker is recreated, and the Collector is
# started again however the script ends. Needs jq.
# Exits non-zero if the logs are missing.
# =============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$(dirname "$SCRIPT_DIR")"
source "$SCRIPT_DIR/load-env.sh"
command -v jq > /dev/null || { echo "jq is required" >&2; exit 2; }
export COMPOSE_FILE="${COMPOSE_FILE:-docker-compose.yml:docker-compose.dotnet.yml}"

SERVICE=sample-dotnet-worker
OUTAGE_SECONDS=30
# A record written this shortly before the Collector is back can still be waiting
# in the application's 5s export batch, and would then be sent the normal way
END_MARGIN_SECONDS=10
START_MARGIN_SECONDS=2
COLLECTOR_STOPPED=0
WORKER_CHANGED=0

worker() { # interval in seconds, empty for the default
    WORKER_INTERVAL_SECONDS="$1" docker compose up -d --no-deps --wait "$SERVICE"
}

restore() {
    local status=$?
    trap - EXIT
    if [[ $COLLECTOR_STOPPED -eq 1 ]]; then
        docker compose start otel-collector || status=1
    fi
    if [[ $WORKER_CHANGED -eq 1 ]]; then
        worker "" || status=1
    fi
    exit "$status"
}
trap restore EXIT
trap 'exit 130' INT
trap 'exit 143' TERM

timestamp() { # seconds since 1970
    date -u -d "@$1" +%Y-%m-%dT%H:%M:%SZ
}

count() { # from to
    curl -sf -u "elastic:$ELASTIC_PASSWORD" \
        "http://localhost:${ELASTICSEARCH_PORT:-9200}/logs-*.otel-*/_count" \
        -H "Content-Type: application/json" \
        -d "$(jq -n --arg service "$SERVICE" --arg from "$1" --arg to "$2" '{query: {bool: {filter: [
            {term: {"resource.attributes.service.name": $service}},
            {range: {"@timestamp": {gte: $from, lte: $to}}}]}}}')" | jq '.count'
}

WORKER_CHANGED=1
worker 5
sleep 10 # it is running as usual when the platform goes away

echo "Stopping the OTEL Collector for ${OUTAGE_SECONDS}s..."
COLLECTOR_STOPPED=1
docker compose stop otel-collector
stopped=$(date +%s)
sleep "$OUTAGE_SECONDS"
restarted=$(date +%s)
docker compose start otel-collector
COLLECTOR_STOPPED=0

from=$(timestamp $((stopped + START_MARGIN_SECONDS)))
to=$(timestamp $((restarted - END_MARGIN_SECONDS)))
echo "Collector down from $(timestamp "$stopped") to $(timestamp "$restarted")."
echo "Waiting up to 150s for the $SERVICE logs written from $from to $to..."
# The application tries again about every 60s
deadline=$((SECONDS + 150))
while true; do
    found=$(count "$from" "$to") || found=0
    if [[ "${found:-0}" -gt 0 ]]; then
        echo "  Logs written during the outage..: OK ($found)"
        exit 0
    fi
    [[ $SECONDS -lt $deadline ]] || break
    sleep 5
done
echo "  Logs written during the outage..: MISSING"
exit 1
