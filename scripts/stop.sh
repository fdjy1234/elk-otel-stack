#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Stop Script
# =============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_DIR="$(dirname "$SCRIPT_DIR")"

cd "$PROJECT_DIR"

echo "Stopping ELK + OpenTelemetry Stack..."
source "$SCRIPT_DIR/load-env.sh"
docker compose down --remove-orphans

echo ""
echo "All services stopped."
echo "Data volumes are preserved. Run 'docker compose down -v' to remove volumes."
