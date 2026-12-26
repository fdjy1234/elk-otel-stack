# Sourced by the other scripts. Reads .env, then .env.local on top of it, and
# makes docker compose read the same files. Do not use quotes or "$" in values:
# docker compose interprets them, these scripts do not.
COMPOSE_ENV_FILES=.env
[[ -f .env.local ]] && COMPOSE_ENV_FILES=.env,.env.local
export COMPOSE_ENV_FILES

for env_file in ${COMPOSE_ENV_FILES//,/ }; do
    while IFS='=' read -r key value || [[ -n "$key" ]]; do
        [[ "$key" =~ ^[A-Za-z_][A-Za-z0-9_]*$ ]] && printf -v "$key" '%s' "${value%$'\r'}"
    done < "$env_file"
done
