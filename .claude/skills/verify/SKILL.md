---
name: verify
description: Start the ELK + OpenTelemetry stack in a cloud container and drive data through it end to end.
---
# Verify the stack

## Setup (Claude Code cloud container)
- Start Docker: `setsid nohup dockerd >/tmp/dockerd.log 2>&1 &`, then `sysctl -w vm.max_map_count=262144` (otherwise `start.sh` prompts).
- If `docker.elastic.co` is blocked, pull `elasticsearch`, `kibana`, `logstash` and `elastic/filebeat` at `ELASTIC_VERSION`
  from Docker Hub and `docker tag` them to the names in `docker-compose.yml`.
- Containers cannot raise rlimits here. Outside the repo, write an override with
  `services: {elasticsearch: {ulimits: !reset null}}` and export `COMPOSE_FILE=<repo>/docker-compose.yml:<override>`.
- Sample image builds need `--network host`, `--build-arg HTTPS_PROXY` and the CA from `/root/.ccr/ca-bundle.crt`.

## Drive
1. `bash scripts/start.sh` (~25 s with images present). It prints success without checking the later services: wait ~60 s, then `docker ps -a`.
2. `bash scripts/health-check.sh` and `bash scripts/test-telemetry.sh`. The latter exits 0 even on failure, so read each line.
3. Syslog: `echo "$(date '+%b %d %T') h app[1]: hi" >/dev/tcp/localhost/5000`.
4. Add `docker-compose.sample.yml` / `docker-compose.dotnet.yml`; curl the .NET API on `:8080`.
5. After ~10 s, query `otel-traces`, `otel-logs`, `logs-beats-*` and `logs-syslog-*` as user `elastic`; view them in Kibana on `:5601`.

## Gotchas
- Logstash `/_node/stats` can return an empty reply for the first ~4 minutes here, stock image included. `/` works.
- Clean up with `docker compose down -v`.
