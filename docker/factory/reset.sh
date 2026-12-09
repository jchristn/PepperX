#!/usr/bin/env bash
#
# Factory reset: destroy the stack, its database, and its extents, then bring it back up empty and
# optionally seed it.
#
# This deletes every object in the deployment. It is meant for development and demos.
#
#   ./reset.sh                   reset the Durable stack (compose.yaml) and seed it
#   ./reset.sh --empty           reset the Durable stack and leave it empty
#   ./reset.sh --memory          reset the Memory-mode stack (compose.memory.yaml) and seed it
#   ./reset.sh --memory --empty  reset the Memory-mode stack and leave it empty
#   ./reset.sh --warden          reset the Warden stack (compose.warden.yaml) and seed it
#   ./reset.sh --warden --empty  reset the Warden stack and leave it empty
#
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
COMPOSE_DIR="$(cd "${SCRIPT_DIR}/.." && pwd)"
SEED=1
MEMORY=0
WARDEN=0

for arg in "$@"; do
  case "$arg" in
    --empty) SEED=0 ;;
    --memory) MEMORY=1 ;;
    --warden) WARDEN=1 ;;
    -h|--help) sed -n '2,14p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown option: $arg" >&2; exit 1 ;;
  esac
done

if [ "$MEMORY" -eq 1 ] && [ "$WARDEN" -eq 1 ]; then
  echo "--memory and --warden reset different stacks; pass one of them." >&2
  exit 1
fi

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

if [ "$WARDEN" -eq 1 ]; then
  # The Warden stack: the edge Switchboard in front of the Warden replicas in front of the nodes.
  # Every port below is an edge listener.
  COMPOSE=(docker compose -f compose.warden.yaml)
  REST="$(env_value WARDEN_REST_PORT 8000)"
  S3="$(env_value WARDEN_S3_PORT 8001)"
  RESP="$(env_value WARDEN_RESP_PORT 6379)"
  MANAGEMENT="$(env_value WARDEN_MANAGEMENT_PORT 9000)"
  EDGE_MANAGEMENT="$(env_value WARDEN_EDGE_MANAGEMENT_PORT 9001)"
  GRAFANA="$(env_value WARDEN_GRAFANA_PORT 3001)"
  # Readiness through the edge: the edge has a ready Warden replica, and that replica has its
  # database and at least one healthy node.
  READY_URL="http://127.0.0.1:${REST}/v1.0/api/ready"

  echo "==> Stopping the Warden stack and removing its volumes"
  # -v removes PostgreSQL (the pepperx, warden, and edge databases), the extents, and the telemetry
  # history: tenants, users, credentials, audit, and every object are gone.
  "${COMPOSE[@]}" down -v --remove-orphans

  echo "==> Starting a clean Warden stack"
  "${COMPOSE[@]}" up -d

  echo "==> Waiting for Warden to be ready through the edge"
  READY=0
  for _ in $(seq 1 90); do
    if curl --fail --silent --output /dev/null "${READY_URL}"; then
      READY=1
      echo "    Warden is ready"
      break
    fi
    sleep 2
  done
  if [ "$READY" -eq 0 ]; then
    echo "Warden did not become ready at ${READY_URL}. Check: ${COMPOSE[*]} ps and ${COMPOSE[*]} logs warden" >&2
    exit 1
  fi

  if [ "$SEED" -eq 1 ]; then
    # TODO(W17.6): seed through Warden's management API once it exists (W15):
    #   python3 "${SCRIPT_DIR}/seed_warden.py" "http://127.0.0.1:${MANAGEMENT}" "http://127.0.0.1:${REST}"
    # with tenants acme and globex, their users and credentials, and sample traffic, writing the
    # credentials to docker/warden/seed/credentials.local.json. Until then the stack is left empty.
    echo "==> Seeding skipped: seeding the Warden stack needs Warden's management API (WARDEN_PLAN.md W15, W17.6)."
    echo "    The stack is empty. Pass --empty to skip this notice."
  fi

  echo
  echo "Ready (Warden)."
  echo "  REST       http://127.0.0.1:${REST}    S3  http://127.0.0.1:${S3}    RESP  127.0.0.1:${RESP}"
  echo "  Warden management API      http://127.0.0.1:${MANAGEMENT}  (admin API key: WARDEN_ADMIN_API_KEY in .env)"
  echo "  Edge Switchboard management  http://127.0.0.1:${EDGE_MANAGEMENT}"
  echo "  Grafana    http://127.0.0.1:${GRAFANA}  (telemetry profile)"
  exit 0
fi

if [ "$MEMORY" -eq 1 ]; then
  # Memory mode: one node, its own compose file and ports (see compose.memory.yaml).
  COMPOSE=(docker compose -f compose.memory.yaml)
  NODE="node"
  NODE1_REST="$(env_value PEPPERX_MEMORY_REST_PORT 8100)"
  NODE1_S3="$(env_value PEPPERX_MEMORY_S3_PORT 8101)"
  NODE1_RESP="$(env_value PEPPERX_MEMORY_RESP_PORT 6381)"
  DASHBOARD="$(env_value PEPPERX_MEMORY_DASHBOARD_PORT 3010)"
else
  # Durable: the nodes behind Switchboard; every port below is a Switchboard listener.
  COMPOSE=(docker compose)
  NODE="node"
  NODE1_REST="$(env_value PEPPERX_REST_PORT 8000)"
  NODE1_S3="$(env_value PEPPERX_S3_PORT 8001)"
  NODE1_RESP="$(env_value PEPPERX_RESP_PORT 6379)"
  MANAGEMENT="$(env_value PEPPERX_MANAGEMENT_PORT 9000)"
  DASHBOARD="$(env_value PEPPERX_DASHBOARD_PORT 3000)"
fi
HEALTH_URL="http://localhost:${NODE1_REST}/v1.0/api/health"

echo "==> Stopping the stack and removing its volumes"
# -v is what makes this a factory reset rather than a restart: without it the Postgres data and the
# extent files survive, and the node would come back up describing objects you meant to destroy. A
# Memory-mode node keeps no data volume (its data dies with the process); -v there clears the bundled
# telemetry history so the reset is complete.
"${COMPOSE[@]}" down -v --remove-orphans

echo "==> Starting a clean stack"
"${COMPOSE[@]}" up -d

echo "==> Waiting for ${NODE} to answer"
for _ in $(seq 1 60); do
  if curl --fail --silent --output /dev/null "${HEALTH_URL}"; then
    echo "    ${NODE} is healthy"
    break
  fi
  sleep 2
done

if ! curl --fail --silent --output /dev/null "${HEALTH_URL}"; then
  echo "${NODE} did not become healthy. Check: ${COMPOSE[*]} logs ${NODE}" >&2
  exit 1
fi

MODE="$(curl --fail --silent "${HEALTH_URL}" | python3 -c 'import json,sys; print(json.load(sys.stdin).get("Mode", "Durable"))' 2>/dev/null || echo unknown)"
if [ "$MEMORY" -eq 1 ] && [ "$MODE" != "Memory" ]; then
  echo "${NODE} reports mode ${MODE}, expected Memory. Memory mode needs server image 0.2.0 or later (PEPPERX_MEMORY_VERSION)." >&2
  exit 1
fi

if [ "$SEED" -eq 1 ]; then
  echo "==> Seeding sample data"
  python3 "${SCRIPT_DIR}/seed.py" "http://localhost:${NODE1_REST}"
fi

echo
echo "Ready (${MODE} mode)."
echo "  Dashboard  http://localhost:${DASHBOARD}  (connect to http://localhost:${NODE1_REST})"
if [ "$MEMORY" -eq 1 ]; then
  echo "  node REST  http://localhost:${NODE1_REST}"
  echo "  Memory mode keeps nothing: restarting the node container empties it."
else
  echo "  REST       http://localhost:${NODE1_REST} (Switchboard, every node)"
  echo "  Switchboard management  http://localhost:${MANAGEMENT}"
fi
echo "  S3         http://localhost:${NODE1_S3}    RESP  localhost:${NODE1_RESP}"
