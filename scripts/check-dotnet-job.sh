#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Check the One-Shot .NET Job
# =============================================================================
# Usage: ./scripts/check-dotnet-job.sh
# Runs sample-dotnet-job twice, the second time with a simulated failure, and
# checks the exit codes (0 and 1) and that the last log of each run, the one
# that says how it ended, is in Elasticsearch. The platform and the .NET API
# must be running. Needs jq.
# Exits non-zero if anything fails.
# =============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$(dirname "$SCRIPT_DIR")"
source "$SCRIPT_DIR/load-env.sh"
command -v jq > /dev/null || { echo "jq is required" >&2; exit 2; }
export COMPOSE_FILE="${COMPOSE_FILE:-docker-compose.yml:docker-compose.dotnet.yml}"
FAILED=0

since=$(date -u +%Y-%m-%dT%H:%M:%SZ)

run_job() { # expected-exit-code compose-run-option... (the last word names the run)
    local expected=$1 status=0
    shift
    docker compose run --rm "$@" || status=$?
    if [[ $status -eq $expected ]]; then
        echo "  Exit code of \"${*: -1}\": $status OK"
    else
        echo "  Exit code of \"${*: -1}\": $status FAILED (expected $expected)"
        FAILED=1
    fi
}

check_stored() { # app.job_result
    local query response
    query=$(jq -n --arg result "$1" --arg since "$since" '{query: {bool: {filter: [
        {term: {"resource.attributes.service.name": "sample-dotnet-job"}},
        {term: {"attributes.app.job_result": $result}},
        {range: {"@timestamp": {gte: $since}}}]}}}')
    for _ in $(seq 30); do
        response=$(curl -sf -u "elastic:$ELASTIC_PASSWORD" \
            "http://localhost:${ELASTICSEARCH_PORT:-9200}/logs-*.otel-*/_count" \
            -H "Content-Type: application/json" -d "$query") || response=''
        if grep -q '"count":[1-9]' <<< "$response"; then
            echo "  Log of the run that $1 stored: OK"
            return
        fi
        sleep 2
    done
    echo "  Log of the run that $1 stored: MISSING"
    FAILED=1
}

run_job 0 --build sample-dotnet-job product-count # --build: "up --build" skips services of a profile
run_job 1 sample-dotnet-job product-count --fail
check_stored succeeded
check_stored failed

exit "$FAILED"
