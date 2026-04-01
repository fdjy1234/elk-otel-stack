#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Stop Script
# =============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PROJECT_DIR="$(dirname "$SCRIPT_DIR")"

cd "$PROJECT_DIR"

echo "Stopping ELK + OpenTelemetry Stack..."
docker compose down

echo ""
echo "All services stopped."
echo "Data volumes are preserved. Run 'docker compose down -v' to remove volumes."
