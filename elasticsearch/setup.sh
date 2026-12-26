#!/bin/bash
# =============================================================================
# One-shot initialization, run by the "setup" service. Safe to run repeatedly.
# =============================================================================
set -euo pipefail

ES=http://elasticsearch:9200

request() { # method path json
    echo "$1 $2"
    curl -sS --fail-with-body --retry 5 --retry-all-errors -X "$1" \
        -u "elastic:$ELASTIC_PASSWORD" -H "Content-Type: application/json" "$ES$2" -d "$3"
    echo
}

# Escape backslashes and quotes so any password is valid JSON
kibana_password=${KIBANA_SYSTEM_PASSWORD//\\/\\\\}
kibana_password=${kibana_password//\"/\\\"}
request POST /_security/user/kibana_system/_password "{\"password\":\"$kibana_password\"}"

request PUT /_ilm/policy/otel-default-policy "{
  \"policy\": {\"phases\": {
    \"hot\":    {\"actions\": {\"rollover\": {\"max_age\": \"${ILM_HOT_DAYS}d\", \"max_primary_shard_size\": \"50gb\"}}},
    \"warm\":   {\"min_age\": \"${ILM_WARM_DAYS}d\", \"actions\": {\"shrink\": {\"number_of_shards\": 1}, \"forcemerge\": {\"max_num_segments\": 1}}},
    \"delete\": {\"min_age\": \"${ILM_DELETE_DAYS}d\", \"actions\": {\"delete\": {}}}
  }}
}"

# Elasticsearch's built-in templates include these three hooks for every logs-*,
# metrics-* and traces-* data stream, whichever component writes it.
# prefer_ilm overrides the separate retention built into the APM templates.
# Single node, so no replicas: they could never be allocated.
for signal in logs metrics traces; do
    request PUT "/_component_template/${signal}@custom" '{
      "template": {"settings": {"index": {
        "lifecycle": {"name": "otel-default-policy", "prefer_ilm": true},
        "number_of_replicas": 0
      }}}
    }'
done

echo "Setup completed successfully!"
