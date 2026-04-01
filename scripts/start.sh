#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Startup Script
# =============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_DIR="$(dirname "$SCRIPT_DIR")"

cd "$PROJECT_DIR"

echo "============================================="
echo " Enterprise ELK + OpenTelemetry Stack"
echo " Starting all services..."
echo "============================================="

# Check Docker
if ! command -v docker &> /dev/null; then
    echo "ERROR: Docker is not installed or not in PATH"
    exit 1
fi

if ! docker info &> /dev/null; then
    echo "ERROR: Docker daemon is not running"
    exit 1
fi

# Check vm.max_map_count for Elasticsearch (Linux only)
if [[ "$(uname -s)" == "Linux" ]]; then
    CURRENT_MAP_COUNT=$(sysctl -n vm.max_map_count 2>/dev/null || echo "0")
    if [[ "$CURRENT_MAP_COUNT" -lt 262144 ]]; then
        echo "WARNING: vm.max_map_count is $CURRENT_MAP_COUNT (required: 262144)"
        echo "Run: sudo sysctl -w vm.max_map_count=262144"
        echo "To persist: echo 'vm.max_map_count=262144' | sudo tee -a /etc/sysctl.conf"
        read -p "Continue anyway? (y/N): " -n 1 -r
        echo
        if [[ ! $REPLY =~ ^[Yy]$ ]]; then
            exit 1
        fi
    fi
fi

# Load environment
if [[ -f .env ]]; then
    echo "Loading environment from .env"
else
    echo "WARNING: .env file not found. Using defaults."
fi

# Start services
echo ""
echo "Starting Elasticsearch..."
docker compose up -d elasticsearch
echo "Waiting for Elasticsearch to be healthy..."
until docker compose exec -T elasticsearch curl -s -u "elastic:${ELASTIC_PASSWORD:-ChangeMeToASecurePassword\!}" http://localhost:9200/_cluster/health 2>/dev/null | grep -q '"status"'; do
    printf '.'
    sleep 5
done
echo " OK"

echo ""
echo "Running setup container..."
docker compose up setup
echo "Setup completed."

echo ""
echo "Starting remaining services..."
docker compose up -d logstash kibana otel-collector filebeat

echo ""
echo "============================================="
echo " All services started!"
echo "============================================="
echo ""
echo " Endpoints:"
echo "  - Elasticsearch : http://localhost:${ELASTICSEARCH_PORT:-9200}"
echo "  - Kibana         : http://localhost:${KIBANA_PORT:-5601}"
echo "  - OTEL gRPC      : localhost:${OTEL_GRPC_PORT:-4317}"
echo "  - OTEL HTTP      : http://localhost:${OTEL_HTTP_PORT:-4318}"
echo "  - Logstash Beats : localhost:${LOGSTASH_PORT_BEATS:-5044}"
echo "  - Logstash HTTP  : localhost:${LOGSTASH_PORT_HTTP:-5000}"
echo "  - OTEL Health    : http://localhost:${OTEL_HEALTH_PORT:-13133}"
echo "  - OTEL zPages    : http://localhost:${OTEL_ZPAGES_PORT:-55679}"
echo ""
echo " Credentials:"
echo "  - Username: elastic"
echo "  - Password: (see .env ELASTIC_PASSWORD)"
echo ""
echo " Run 'docker compose logs -f' to monitor logs"
echo "============================================="
