#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Check That Logs Survive a Platform Outage
# =============================================================================
# Usage: ./scripts/check-outage.sh
# Stops the OTEL Collector for 30s while sample-dotnet-worker keeps working and
# the one-shot sample-dotnet-job runs once, and checks that the logs written
# meanwhile reach Elasticsearch afterwards, with the time they were written at.
# Those of the job are sent by its next run, which shares a volume with the
# first. Takes about two minutes. The platform and the .NET samples must be
# running. The worker is recreated, and the Collector is started again however
# the script ends. Needs jq.
# Exits non-zero if the logs are missing.
# =============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$(dirname "$SCRIPT_DIR")"
source "$SCRIPT_DIR/load-env.sh"
command -v jq > /dev/null || { echo "jq is required" >&2; exit 2; }
export COMPOSE_FILE="${COMPOSE_FILE:-docker-compose.yml:docker-compose.dotnet.yml}"

SERVICE=sample-dotnet-worker
JOB=sample-dotnet-job
JOB_NAME="outage-check-$$" # of the job's containers and of the volume with its log buffer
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
    docker rm -f "$JOB_NAME" > /dev/null 2>&1 || true # still there if the script was interrupted
    docker volume rm -f "$JOB_NAME" > /dev/null || status=1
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

run_job() { # compose-run-option...
    docker compose run --rm -T "$@" --name "$JOB_NAME" -v "$JOB_NAME:/app/App_Data" "$JOB" product-count < /dev/null
}

count() { # service from to
    curl -sf -u "elastic:$ELASTIC_PASSWORD" \
        "http://localhost:${ELASTICSEARCH_PORT:-9200}/logs-*.otel-*/_count" \
        -H "Content-Type: application/json" \
        -d "$(jq -n --arg service "$1" --arg from "$2" --arg to "$3" '{query: {bool: {filter: [
            {term: {"resource.attributes.service.name": $service}},
            {range: {"@timestamp": {gte: $from, lte: $to}}}]}}}')" | jq '.count'
}

docker compose build --quiet "$JOB" # before the outage: it can take longer than that
WORKER_CHANGED=1
worker 5
sleep 10 # it is running as usual when the platform goes away

echo "Stopping the OTEL Collector for ${OUTAGE_SECONDS}s..."
COLLECTOR_STOPPED=1
docker compose stop otel-collector
stopped=$(date +%s)
run_job --no-deps
job_ended=$(($(date +%s) + 1)) # rounded up
sleep $((OUTAGE_SECONDS > job_ended - stopped ? OUTAGE_SECONDS - (job_ended - stopped) : 0))
restarted=$(date +%s)
docker compose start otel-collector
COLLECTOR_STOPPED=0

from=$(timestamp $((stopped + START_MARGIN_SECONDS)))
to=$(timestamp $((restarted - END_MARGIN_SECONDS)))
echo "Collector down from $(timestamp "$stopped") to $(timestamp "$restarted")."
echo "Waiting up to 150s for the logs written meanwhile, and running the job again..."
echo "  $SERVICE: from $from to $to"
echo "  $JOB: until $(timestamp "$job_ended")"
# Starts once the Collector is healthy, and waits for the logs of the first run to be sent. The worker sends its
# own at the same time.
run_job &
second_run=$!

# The application tries again about every 60s
deadline=$((SECONDS + 150))
wait_for_logs() { # service from to when
    local found
    while true; do
        found=$(count "$1" "$2" "$3") || found=0
        if [[ "${found:-0}" -gt 0 ]]; then
            echo "  $1, written $4: OK ($found)"
            return
        fi
        [[ $SECONDS -lt $deadline ]] || break
        sleep 5
    done
    echo "  $1, written $4: MISSING"
    FAILED=1
}

FAILED=0
wait_for_logs "$SERVICE" "$from" "$to" "during the outage"
if ! wait "$second_run"; then
    echo "  The second run of $JOB failed"
    FAILED=1
fi
wait_for_logs "$JOB" "$(timestamp "$stopped")" "$(timestamp "$job_ended")" "during the outage"
wait_for_logs "$JOB" "$(timestamp "$restarted")" "$(timestamp $((restarted + 600)))" "after the outage"
exit "$FAILED"
