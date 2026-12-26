---
name: verify
description: Start the ELK + OpenTelemetry stack in a cloud container and drive data through it end to end.
---
# Verify the stack

## Setup (Claude Code cloud container)
- Start Docker: `setsid nohup dockerd >/tmp/dockerd.log 2>&1 &`, then `sysctl -w vm.max_map_count=262144` (otherwise `start.sh` prompts).
- If `docker.elastic.co` is blocked, pull `elasticsearch`, `kibana`, `logstash`, `elastic/filebeat` and `elastic/apm-server` at `ELASTIC_VERSION`
  from Docker Hub and `docker tag` them to the names in `docker-compose.yml`.
- Containers cannot raise rlimits here. Outside the repo, write an override with
  `services: {elasticsearch: {ulimits: !reset null}}` and export `COMPOSE_FILE=<repo>/docker-compose.yml:<override>`.
- Sample image builds need `--network host`, `--build-arg HTTPS_PROXY` and the CA from `/root/.ccr/ca-bundle.crt`.

## Drive
1. `./scripts/start.sh` (~60 s with images present). It waits for every healthcheck and exits non-zero on failure.
2. `./scripts/health-check.sh` and `./scripts/test-telemetry.sh`; both exit non-zero on failure. The .NET SDK image has `pwsh` for the `.ps1` scripts.
3. Syslog: `echo "$(date '+%b %d %T') h app[1]: hi" >/dev/tcp/localhost/5000`.
4. Add `docker-compose.sample.yml` / `docker-compose.dotnet.yml`; curl the .NET API on `:8080`.
5. After ~10 s, query `traces-apm*`, `metrics-*.otel-*`, `logs-*.otel-*`, `logs-beats-default` (check that `container.name` covers every container) and `logs-syslog-default` as user `elastic`; view them in Kibana on `:5601` (Observability > APM).

## Gotchas
- A service with no healthcheck (filebeat, sample-app) counts as started even if it then crash-loops: check `docker ps -a`.
- Clean up with `docker compose down -v`.
