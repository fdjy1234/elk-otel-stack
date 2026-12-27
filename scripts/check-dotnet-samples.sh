#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Check the .NET Samples
# =============================================================================
# Usage: ./scripts/check-dotnet-samples.sh <service.name>...
# Checks that Elasticsearch holds each service's traces and logs, and that the
# logs use the shared field names. Use the application before running this.
# Only data since the container named after the service started is looked at. If
# that time cannot be read (no such container, as after "docker compose run
# --rm", or one that never started), the last 15 minutes are. Needs jq.
# Exits non-zero if anything fails.
# =============================================================================
set -euo pipefail

if [[ $# -eq 0 ]]; then
    echo "Usage: $0 <service.name>..." >&2
    exit 2
fi
command -v jq > /dev/null || { echo "jq is required" >&2; exit 2; }

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$(dirname "$SCRIPT_DIR")"
source "$SCRIPT_DIR/load-env.sh"
FAILED=0

search() { # index api body
    curl -sf -u "elastic:$ELASTIC_PASSWORD" \
        "http://localhost:${ELASTICSEARCH_PORT:-9200}/$1/$2" \
        -H "Content-Type: application/json" -d "$3"
}

# Retries for 60s until the jq filter accepts the answer, which is left in $response
wait_for() { # index api body filter
    for _ in $(seq 30); do
        response=$(search "$1" "$2" "$3") || response=''
        # jq 1.6 accepts an empty input, so that is checked first
        if [[ -n "$response" ]] && jq -e "$4" <<< "$response" > /dev/null 2>&1; then
            return 0
        fi
        sleep 2
    done
    return 1
}

# The startup log is there long before the rest, so this waits until two answers, one export batch
# (5s) apart, hold the same number of application logs. The last answer is left in $response. After
# 60s whatever is there is taken.
wait_for_app_logs() { # index api body
    local count=0 previous deadline=$((SECONDS + 60))
    while true; do
        previous=$count
        response=$(search "$1" "$2" "$3") || response=''
        count=$(jq "$APP_LOGS | length" <<< "$response" 2> /dev/null) || count=0
        count=${count:-0}
        if [[ "$count" -gt 0 && "$count" -eq "$previous" ]]; then
            return 0
        fi
        if [[ $SECONDS -ge $deadline ]]; then
            [[ "$count" -gt 0 ]]
            return
        fi
        sleep 5
    done
}

report() { # label status
    if [[ "$2" -eq 0 ]]; then
        echo "  $1 OK"
    else
        echo "  $1 FAILED"
        FAILED=1
    fi
}

# Logs of Microsoft.* and System.* categories are not the application's own
APP_LOGS='[.hits.hits[]._source | select((.scope.name // "") | test("^(Microsoft|System)[.]") | not)]'
# The names in the shared field table of sample-app-netframework/README.md, plus
# the message template that the exporter adds
UNKNOWN_FIELDS='[.[] | (.scope.name // "") as $category | .attributes // {} | keys[]
  | select(startswith("app.") or IN(
      "service.name", "deployment.environment", "service.version", "host.name",
      "log.level", "message", "exception.type", "exception.message", "exception.stacktrace",
      "trace.id", "http.request.method", "url.path", "client.address",
      "http.response.status_code", "http.server.request.duration", "user.id",
      "{OriginalFormat}") | not)
  | "\(.) (\($category))"] | unique[]'

for service in "$@"; do
    since=$(docker container inspect -f '{{.State.StartedAt}}' "$service" 2> /dev/null) || since=''
    # A container that never started has the year 0001
    if [[ -z "$since" || "$since" == 0001-* ]]; then
        since="now-15m"
        echo "$service: cannot read when its container started, so the last 15 minutes are checked"
    fi
    echo "$service (since $since)"

    trace_query=$(jq -n --arg service "$service" --arg since "$since" '{query: {bool: {filter: [
        {term: {"service.name": $service}},
        {range: {"@timestamp": {gte: $since}}}]}}}')
    status=0
    wait_for "traces-apm*" _count "$trace_query" '.count > 0' || status=1
    report "Traces stored...............................:" "$status"

    log_query=$(jq -n --arg service "$service" --arg since "$since" '{query: {bool: {filter: [
        {term: {"resource.attributes.service.name": $service}},
        {range: {"@timestamp": {gte: $since}}}]}}}')
    # One log must have them all. Logs written outside a request have no trace.
    full_query=$(jq '.query.bool.filter += [
        "resource.attributes.service.version", "resource.attributes.deployment.environment",
        "resource.attributes.host.name", "trace_id", "severity_text" | {exists: {field: .}}]' <<< "$log_query")
    status=0
    wait_for "logs-*.otel-*" _count "$full_query" '.count > 0' || status=1
    report "Log with version, environment, host, trace..:" "$status"

    names_query=$(jq '. + {size: 500, sort: [{"@timestamp": "desc"}], _source: ["scope.name", "attributes"]}' \
        <<< "$log_query")
    # No application log means nothing was checked, which is a failure
    if wait_for_app_logs "logs-*.otel-*" _search "$names_query"; then
        unknown=$(jq -r "$APP_LOGS | $UNKNOWN_FIELDS" <<< "$response")
        status=0
        [[ -z "$unknown" ]] || status=1
        report "Field names of the application's logs.......:" "$status"
        [[ -z "$unknown" ]] || sed 's/^/      not a shared or app.* field: /' <<< "$unknown"
    else
        report "Field names of the application's logs.......:" 1
        echo "      no application log found"
    fi
done

exit "$FAILED"
