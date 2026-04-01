#!/bin/bash
# =============================================================================
# ELK + OpenTelemetry Stack - Send Test Telemetry
# =============================================================================
# Sends sample traces, metrics, and logs to verify the stack is working
# =============================================================================
set -euo pipefail

OTEL_HTTP_ENDPOINT="${OTEL_HTTP_ENDPOINT:-http://localhost:4318}"
TRACE_ID=$(openssl rand -hex 16 2>/dev/null || python3 -c "import secrets; print(secrets.token_hex(16))" 2>/dev/null || echo "$(date +%s%N | md5sum | head -c 32)")
SPAN_ID=$(openssl rand -hex 8 2>/dev/null || python3 -c "import secrets; print(secrets.token_hex(8))" 2>/dev/null || echo "$(date +%s%N | md5sum | head -c 16)")
TIMESTAMP_NS=$(date +%s)000000000

echo "============================================="
echo " Sending Test Telemetry Data"
echo "============================================="
echo " Endpoint: $OTEL_HTTP_ENDPOINT"
echo " Trace ID: $TRACE_ID"
echo ""

# Test 1: Send a trace
echo -n "[1/3] Sending test trace... "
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
          \"endTimeUnixNano\": \"${TIMESTAMP_NS%000}500000000\",
          \"attributes\": [
            {\"key\": \"http.method\", \"value\": {\"stringValue\": \"GET\"}},
            {\"key\": \"http.url\", \"value\": {\"stringValue\": \"http://example.com/api/test\"}},
            {\"key\": \"http.status_code\", \"value\": {\"intValue\": \"200\"}}
          ],
          \"status\": {\"code\": 1}
        }]
      }]
    }]
  }")

if [[ "$HTTP_STATUS" == "200" ]]; then
    echo "OK (HTTP $HTTP_STATUS)"
else
    echo "FAILED (HTTP $HTTP_STATUS)"
fi

# Test 2: Send a metric
echo -n "[2/3] Sending test metric... "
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
                {\"key\": \"http.method\", \"value\": {\"stringValue\": \"GET\"}}
              ]
            }],
            \"aggregationTemporality\": 2,
            \"isMonotonic\": true
          }
        }]
      }]
    }]
  }")

if [[ "$HTTP_STATUS" == "200" ]]; then
    echo "OK (HTTP $HTTP_STATUS)"
else
    echo "FAILED (HTTP $HTTP_STATUS)"
fi

# Test 3: Send a log
echo -n "[3/3] Sending test log...    "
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
  }")

if [[ "$HTTP_STATUS" == "200" ]]; then
    echo "OK (HTTP $HTTP_STATUS)"
else
    echo "FAILED (HTTP $HTTP_STATUS)"
fi

echo ""
echo "============================================="
echo " Test telemetry sent!"
echo " Check Kibana at http://localhost:5601"
echo " Look for indices: otel-traces-*, otel-metrics-*, otel-logs-*"
echo "============================================="
