#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Health Check Script
# =============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_DIR="$(dirname "$SCRIPT_DIR")"

cd "$PROJECT_DIR"

# Load environment
if [[ -f .env ]]; then
    export $(grep -v '^#' .env | xargs)
fi

ES_PASSWORD="${ELASTIC_PASSWORD:-ChangeMeToASecurePassword!}"
ES_HOST="localhost"
ES_PORT="${ELASTICSEARCH_PORT:-9200}"
KIBANA_PORT="${KIBANA_PORT:-5601}"
OTEL_HEALTH_PORT="${OTEL_HEALTH_PORT:-13133}"

echo "============================================="
echo " ELK + OpenTelemetry Stack - Health Check"
echo "============================================="
echo ""

# Elasticsearch
echo -n "[Elasticsearch] "
ES_HEALTH=$(curl -s -u "elastic:$ES_PASSWORD" "http://$ES_HOST:$ES_PORT/_cluster/health" 2>/dev/null)
if echo "$ES_HEALTH" | grep -q '"status"'; then
    STATUS=$(echo "$ES_HEALTH" | grep -o '"status":"[^"]*"' | cut -d'"' -f4)
    NODES=$(echo "$ES_HEALTH" | grep -o '"number_of_nodes":[0-9]*' | cut -d: -f2)
    echo "OK (status: $STATUS, nodes: $NODES)"
else
    echo "FAILED - Cannot connect"
fi

# Logstash
echo -n "[Logstash]      "
LS_HEALTH=$(curl -s "http://localhost:9600/_node/stats" 2>/dev/null)
if echo "$LS_HEALTH" | grep -q '"status"'; then
    echo "OK"
else
    echo "FAILED - Cannot connect"
fi

# Kibana
echo -n "[Kibana]        "
KB_HEALTH=$(curl -s "http://localhost:$KIBANA_PORT/api/status" 2>/dev/null)
if echo "$KB_HEALTH" | grep -q '"level"'; then
    echo "OK"
else
    echo "FAILED - Cannot connect (may still be starting)"
fi

# OpenTelemetry Collector
echo -n "[OTEL Collector] "
OTEL_HEALTH=$(curl -s "http://localhost:$OTEL_HEALTH_PORT/" 2>/dev/null)
if [[ $? -eq 0 ]]; then
    echo "OK"
else
    echo "FAILED - Cannot connect"
fi

# Docker containers
echo ""
echo "--- Container Status ---"
docker compose ps --format "table {{.Name}}\t{{.Status}}\t{{.Ports}}" 2>/dev/null || docker compose ps

# Elasticsearch indices
echo ""
echo "--- Elasticsearch Indices ---"
curl -s -u "elastic:$ES_PASSWORD" "http://$ES_HOST:$ES_PORT/_cat/indices?v&h=health,status,index,docs.count,store.size" 2>/dev/null | head -20 || echo "Cannot retrieve indices"

echo ""
echo "============================================="
