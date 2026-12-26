#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Health Check Script
# =============================================================================
# Exits non-zero if any service is down.
set -uo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$(dirname "$SCRIPT_DIR")" || exit 1
source "$SCRIPT_DIR/load-env.sh"

ES_URL="http://localhost:${ELASTICSEARCH_PORT:-9200}"
FAILED=0

check() { # name expected-text curl-args...
    local name=$1 expected=$2; shift 2
    printf '%-17s' "[$name]"
    if grep -q "$expected" <<< "$(curl -s -m 10 "$@")"; then
        echo "OK"
    else
        echo "FAILED"
        FAILED=1
    fi
}

echo "============================================="
echo " ELK + OpenTelemetry Stack - Health Check"
echo "============================================="
echo ""
check "Elasticsearch"  '"status":"\(green\|yellow\)"' -u "elastic:$ELASTIC_PASSWORD" "$ES_URL/_cluster/health"
check "Logstash"       '"status":"green"'              "http://localhost:9600/"
check "Kibana"         '"level":"available"'           "http://localhost:${KIBANA_PORT:-5601}/api/status"
check "OTEL Collector" 'Server available'              "http://localhost:${OTEL_HEALTH_PORT:-13133}/"

# APM Server and Filebeat publish no port, so ask Docker
for service in apm-server filebeat; do
    printf '%-17s' "[$service]"
    state=$(docker inspect "$service" --format '{{.State.Status}}{{if .State.Health}} {{.State.Health.Status}}{{end}}' 2>/dev/null)
    case "$state" in
        "running healthy"|"running") echo "OK" ;;
        *) echo "FAILED (${state:-not running})"; FAILED=1 ;;
    esac
done

echo ""
echo "--- Container Status ---"
docker compose ps -a --format "table {{.Name}}\t{{.Status}}"

echo ""
echo "--- Elasticsearch Data Streams ---"
curl -s -u "elastic:$ELASTIC_PASSWORD" "$ES_URL/_cat/indices/logs-*,metrics-*,traces-*?v&h=health,index,docs.count,store.size&s=index"

echo ""
echo "============================================="
exit "$FAILED"
