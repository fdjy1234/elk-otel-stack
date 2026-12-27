#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Send Test Telemetry
# =============================================================================
# Sends a trace, a metric and a log, then checks that Elasticsearch stored them.
# Exits non-zero if anything fails.
# =============================================================================
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$(dirname "$SCRIPT_DIR")"
source "$SCRIPT_DIR/load-env.sh"
FAILED=0

OTEL_HTTP_ENDPOINT="${OTEL_HTTP_ENDPOINT:-http://localhost:${OTEL_HTTP_PORT:-4318}}"
TRACE_ID=$(openssl rand -hex 16 2>/dev/null || python3 -c "import secrets; print(secrets.token_hex(16))" 2>/dev/null || echo "$(date +%s%N | md5sum | head -c 32)")
SPAN_ID=$(openssl rand -hex 8 2>/dev/null || python3 -c "import secrets; print(secrets.token_hex(8))" 2>/dev/null || echo "$(date +%s%N | md5sum | head -c 16)")
TIMESTAMP_S=$(date +%s)
TIMESTAMP_NS=${TIMESTAMP_S}000000000
END_TIMESTAMP_NS=${TIMESTAMP_S}500000000

echo "============================================="
echo " Sending Test Telemetry Data"
echo "============================================="
echo " Endpoint: $OTEL_HTTP_ENDPOINT"
echo " Trace ID: $TRACE_ID"
echo ""

# Test 1: Send a trace
echo -n "[1/7] Sending test trace... "
HTTP_STATUS=$(curl -s -o /dev/null -w "%{http_code}" \
  -X POST "$OTEL_HTTP_ENDPOINT/v1/traces" \
  -H "Content-Type: application/json" \
  -d "{
    \"resourceSpans\": [{
      \"resource\": {
        \"attributes\": [
          {\"key\": \"service.name\", \"value\": {\"stringValue\": \"test-service\"}},
          {\"key\": \"service.version\", \"value\": {\"stringValue\": \"1.0.0\"}},
          {\"key\": \"deployment.environment\", \"value\": {\"stringValue\": \"test\"}}
        ]
      },
      \"scopeSpans\": [{
        \"scope\": {
          \"name\": \"test-tracer\",
          \"version\": \"1.0.0\"
        },
        \"spans\": [{
          \"traceId\": \"$TRACE_ID\",
          \"spanId\": \"$SPAN_ID\",
          \"name\": \"test-operation\",
          \"kind\": 2,
          \"startTimeUnixNano\": \"$TIMESTAMP_NS\",
          \"endTimeUnixNano\": \"$END_TIMESTAMP_NS\",
          \"attributes\": [
            {\"key\": \"http.method\", \"value\": {\"stringValue\": \"GET\"}},
            {\"key\": \"http.url\", \"value\": {\"stringValue\": \"http://example.com/api/test\"}},
            {\"key\": \"http.status_code\", \"value\": {\"intValue\": \"200\"}}
          ],
          \"status\": {\"code\": 1}
        }]
      }]
    }]
  }") || true  # connection errors report HTTP 000

if [[ "$HTTP_STATUS" == "200" ]]; then
    echo "OK (HTTP $HTTP_STATUS)"
else
    echo "FAILED (HTTP $HTTP_STATUS)"
    FAILED=1
fi

# Test 2: Send a metric
echo -n "[2/7] Sending test metric... "
HTTP_STATUS=$(curl -s -o /dev/null -w "%{http_code}" \
  -X POST "$OTEL_HTTP_ENDPOINT/v1/metrics" \
  -H "Content-Type: application/json" \
  -d "{
    \"resourceMetrics\": [{
      \"resource\": {
        \"attributes\": [
          {\"key\": \"service.name\", \"value\": {\"stringValue\": \"test-service\"}}
        ]
      },
      \"scopeMetrics\": [{
        \"scope\": {
          \"name\": \"test-meter\"
        },
        \"metrics\": [{
          \"name\": \"test.request.count\",
          \"description\": \"Test request counter\",
          \"unit\": \"1\",
          \"sum\": {
            \"dataPoints\": [{
              \"startTimeUnixNano\": \"$TIMESTAMP_NS\",
              \"timeUnixNano\": \"$TIMESTAMP_NS\",
              \"asInt\": \"42\",
              \"attributes\": [
                {\"key\": \"http.method\", \"value\": {\"stringValue\": \"GET\"}},
                {\"key\": \"test.run\", \"value\": {\"stringValue\": \"$TRACE_ID\"}}
              ]
            }],
            \"aggregationTemporality\": 2,
            \"isMonotonic\": true
          }
        }]
      }]
    }]
  }") || true  # connection errors report HTTP 000

if [[ "$HTTP_STATUS" == "200" ]]; then
    echo "OK (HTTP $HTTP_STATUS)"
else
    echo "FAILED (HTTP $HTTP_STATUS)"
    FAILED=1
fi

# Test 3: Send a log
echo -n "[3/7] Sending test log...    "
HTTP_STATUS=$(curl -s -o /dev/null -w "%{http_code}" \
  -X POST "$OTEL_HTTP_ENDPOINT/v1/logs" \
  -H "Content-Type: application/json" \
  -d "{
    \"resourceLogs\": [{
      \"resource\": {
        \"attributes\": [
          {\"key\": \"service.name\", \"value\": {\"stringValue\": \"test-service\"}}
        ]
      },
      \"scopeLogs\": [{
        \"scope\": {
          \"name\": \"test-logger\"
        },
        \"logRecords\": [{
          \"timeUnixNano\": \"$TIMESTAMP_NS\",
          \"severityNumber\": 9,
          \"severityText\": \"INFO\",
          \"body\": {\"stringValue\": \"Test log message from ELK+OTEL stack verification\"},
          \"attributes\": [
            {\"key\": \"log.source\", \"value\": {\"stringValue\": \"test-script\"}},
            {\"key\": \"trace_id\", \"value\": {\"stringValue\": \"$TRACE_ID\"}}
          ],
          \"traceId\": \"$TRACE_ID\",
          \"spanId\": \"$SPAN_ID\"
        }]
      }]
    }]
  }") || true  # connection errors report HTTP 000

if [[ "$HTTP_STATUS" == "200" ]]; then
    echo "OK (HTTP $HTTP_STATUS)"
else
    echo "FAILED (HTTP $HTTP_STATUS)"
    FAILED=1
fi

# Tests 4-7: each signal must become searchable in Elasticsearch
check_stored() { # label index query
    echo -n "$1"
    for _ in $(seq 30); do
        response=$(curl -s -u "elastic:$ELASTIC_PASSWORD" \
            "http://localhost:${ELASTICSEARCH_PORT:-9200}/$2/_count" \
            -H "Content-Type: application/json" \
            -d "{\"query\":{\"query_string\":{\"query\":\"$3\"}}}") || true
        if grep -q '"count":[1-9]' <<< "$response"; then
            echo "OK"
            return
        fi
        sleep 2
    done
    echo "FAILED (not found in $2 after 60s)"
    FAILED=1
}
check_stored "[4/7] Trace stored...  " "traces-apm*" "trace.id:$TRACE_ID"
check_stored "[5/7] Metric stored... " "metrics-*.otel-*" "attributes.test.run:$TRACE_ID"
check_stored "[6/7] Log stored...    " "logs-*.otel-*" "trace_id:$TRACE_ID"
# Filebeat logs its own metrics every 30s, so a working pipeline always has recent entries
check_stored "[7/7] Container logs... " "logs-beats-default" "container.name:filebeat AND @timestamp:[now-2m TO *]"

echo ""
echo "============================================="
if [[ "$FAILED" -eq 0 ]]; then
    echo " All telemetry was sent and stored."
    echo " Kibana: http://localhost:${KIBANA_PORT:-5601} (Observability > APM, or Discover)"
else
    echo " Some checks FAILED."
fi
echo "============================================="
exit "$FAILED"
