#!/usr/bin/env bash
#
# Factory reset: destroy the stack, its database, and its extents, then bring it back up empty and
# optionally seed it.
#
# This deletes every object in the deployment. It is meant for development and demos.
#
#   ./reset.sh          reset and seed with sample data
#   ./reset.sh --empty  reset and leave it empty
#
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
COMPOSE_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
SEED=1

for arg in "$@"; do
  case "$arg" in
    --empty) SEED=0 ;;
    -h|--help) sed -n '2,12p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown option: $arg" >&2; exit 1 ;;
  esac
done

cd "$COMPOSE_DIR"

# Ports come from docker/.env (or the environment, which compose also honors), so a stack running on
# shifted ports is reset and seeded on the ports it actually uses.
env_value() {
  local name="$1" fallback="$2" value="${!1:-}"
  if [ -z "$value" ] && [ -f .env ]; then
    value="$(grep -E "^${name}=" .env | tail -n 1 | cut -d= -f2- | tr -d '\r')"
  fi
  echo "${value:-$fallback}"
}
NODE1_REST="$(env_value PEPPERX_NODE1_REST_PORT 8000)"
NODE1_S3="$(env_value PEPPERX_NODE1_S3_PORT 8001)"
NODE1_RESP="$(env_value PEPPERX_NODE1_RESP_PORT 6379)"
NODE2_REST="$(env_value PEPPERX_NODE2_REST_PORT 8010)"
DASHBOARD="$(env_value PEPPERX_DASHBOARD_PORT 3000)"
HEALTH_URL="http://localhost:${NODE1_REST}/v1.0/api/health"

echo "==> Stopping the stack and removing its volumes"
# -v is what makes this a factory reset rather than a restart: without it the Postgres data and the
# extent files survive, and the node would come back up describing objects you meant to destroy.
docker compose down -v --remove-orphans

echo "==> Starting a clean stack"
docker compose up -d --build

echo "==> Waiting for node1 to answer"
for _ in $(seq 1 60); do
  if curl --fail --silent --output /dev/null ${HEALTH_URL}; then
    echo "    node1 is healthy"
    break
  fi
  sleep 2
done

if ! curl --fail --silent --output /dev/null ${HEALTH_URL}; then
  echo "node1 did not become healthy. Check: docker compose logs node1" >&2
  exit 1
fi

if [ "$SEED" -eq 1 ]; then
  echo "==> Seeding sample data"
  python3 "${SCRIPT_DIR}/seed.py" "http://localhost:${NODE1_REST}"
fi

echo
echo "Ready."
echo "  Dashboard  http://localhost:${DASHBOARD}  (connect to http://localhost:${NODE1_REST})"
echo "  node1 REST http://localhost:${NODE1_REST}    node2 REST http://localhost:${NODE2_REST} (cluster profile)"
echo "  S3         http://localhost:${NODE1_S3}    RESP  localhost:${NODE1_RESP}"
