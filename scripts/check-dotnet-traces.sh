#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Check the Traces of the Browser Check
# =============================================================================
# Usage: ./scripts/check-dotnet-traces.sh <file>
# <file> holds the output of sample-app-dotnet/e2e/browser-check.mjs, run
# against both sites; its last line has the trace ids. Checks in Elasticsearch
# that the products search of each site has logs of the site and of the API
# under one trace.id, and that the logs of Blazor's button clicks have the user
# and the page. Needs jq.
# Exits non-zero if anything fails.
# =============================================================================
set -euo pipefail

if [[ $# -ne 1 ]]; then
    echo "Usage: $0 <file with the output of browser-check.mjs>" >&2
    exit 2
fi
command -v jq > /dev/null || { echo "jq is required" >&2; exit 2; }
traces=$(tail -n 1 "$1")

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$(dirname "$SCRIPT_DIR")"
source "$SCRIPT_DIR/load-env.sh"
FAILED=0

trace_id() { # site action
    jq -er --arg site "$1" --arg action "$2" '.[$site][$action]' <<< "$traces" || {
        echo "no trace id of $1.$2 in the browser check output" >&2
        return 1
    }
}

# Waits up to 60s for a log of the service in the trace that also matches the extra filters
check() { # label service trace-id extra-filters
    local query response
    query=$(jq -n --arg service "$2" --arg trace "$3" --argjson extra "$4" '{query: {bool: {filter: ([
        {term: {"resource.attributes.service.name": $service}},
        {term: {"trace_id": $trace}}] + $extra)}}}')
    for _ in $(seq 30); do
        response=$(curl -sf -u "elastic:$ELASTIC_PASSWORD" \
            "http://localhost:${ELASTICSEARCH_PORT:-9200}/logs-*.otel-*/_count" \
            -H "Content-Type: application/json" -d "$query") || response=''
        if grep -q '"count":[1-9]' <<< "$response"; then
            echo "  $1 OK"
            return
        fi
        sleep 2
    done
    echo "  $1 MISSING (trace.id $3)"
    FAILED=1
}

for site in razor blazor; do
    id=$(trace_id "$site" findProducts)
    check "$site products search, log of the site:" "sample-dotnet-$([[ $site == razor ]] && echo razorpages || echo blazor)" "$id" '[]'
    check "$site products search, log of the API.:" sample-dotnet-api "$id" '[]'
done

# A click in a Blazor page is not a request, so these two fields do not come from one
page_and_user='[{"term": {"attributes.user.id": "demo.user"}}, {"term": {"attributes.url.path": "/"}}]'
for action in createOrder createOrder2 findProducts; do
    check "blazor $action, log with user.id and url.path:" sample-dotnet-blazor "$(trace_id blazor "$action")" "$page_and_user"
done

exit "$FAILED"
