#!/usr/bin/env bash
#
# Rolling restart of the Warden stack (compose.warden.yaml, archive/WARDEN_PLAN.md W14.6): every PepperX node, then
# every Warden replica, one at a time, without failing requests that are not in flight.
#
#   ./rolling-restart.sh                  restart the nodes, then the Warden replicas
#   ./rolling-restart.sh --nodes-only     restart the nodes only
#   ./rolling-restart.sh --wardens-only   restart the Warden replicas only
#   ./rolling-restart.sh --dry-run        show every drain, restart, and undrain without doing them
#   ./rolling-restart.sh --force          allow draining the last node or replica in rotation
#
# Nodes are drained through Warden's management API (POST /v1.0/proxy/nodes/{address}/drain, through the edge
# on WARDEN_MANAGEMENT_PORT, authenticated with WARDEN_ADMIN_API_KEY). Every replica applies the drain within
# about 10 seconds, so the script reads each replica's own view with `docker exec <replica> curl` until every
# replica reports the node draining with no request in flight, restarts the container, waits for its
# healthcheck and for every replica to see it healthy again, and undrains it.
#
# Warden replicas are drained on the edge Switchboard (POST /_sb/v1.0/origins/warden-rest@<address>/drain on
# WARDEN_EDGE_MANAGEMENT_PORT; the replica's other edge origins follow warden-rest, except the NFS and SMB ones, which
# follow warden-files, so warden-files@<address> is drained as well). The script waits
# until the edge has no request in flight to it, restarts it (Warden drains itself on SIGTERM), waits for its
# healthcheck and an edge health check made after the restart, and undrains it.
#
# TCP sessions (RESP, MCP over TCP, NFS, SMB) and WebSockets do not hold a restart back by default: Warden closes them at
# the drain deadline (Shutdown.DrainTimeoutMs) and the restart cuts the rest; clients reconnect elsewhere. Set
# WAIT_TCP=1 to wait for them as well (up to MAX_WAIT).
#
# Environment (defaults from docker/.env where one exists):
#   PROJECT               compose project (WARDEN_PROJECT_NAME, pepperx-warden)
#   WARDEN_URL            Warden management API through the edge (http://127.0.0.1:$WARDEN_MANAGEMENT_PORT)
#   WARDEN_ADMIN_API_KEY  Warden admin API key
#   EDGE_URL              edge management API (http://127.0.0.1:$WARDEN_EDGE_MANAGEMENT_PORT)
#   EDGE_TOKEN            edge admin token (sbadmin)
#   REPLICA_PORT          Warden's management port inside a replica (9000)
#   MAX_WAIT              seconds to wait for each drain, health, or readiness step (120)
#   STOP_TIMEOUT          seconds docker restart waits before killing (45: Warden's grace plus drain)
#   WAIT_TCP              1 to wait for TCP sessions and WebSockets too (0)
#   DOCKER, CURL          the docker and curl commands (for tests)
#
# Needs docker, curl, and jq.
#
set -euo pipefail

DRY_RUN=0
DO_NODES=1
DO_WARDENS=1
FORCE=0
for arg in "$@"; do
  case "$arg" in
    --dry-run) DRY_RUN=1 ;;
    --nodes-only) DO_WARDENS=0 ;;
    --wardens-only) DO_NODES=0 ;;
    --force) FORCE=1 ;;
    -h|--help) sed -n '2,40p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown option: $arg" >&2; exit 1 ;;
  esac
done

if [ "$DO_NODES" -eq 0 ] && [ "$DO_WARDENS" -eq 0 ]; then
  echo "--nodes-only and --wardens-only together restart nothing; pass one of them." >&2
  exit 1
fi

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ENV_FILE="${ENV_FILE:-${SCRIPT_DIR}/../.env}"

# A variable from the environment, else from docker/.env, else the fallback.
env_value() {
  local name="$1" fallback="$2" value="${!1:-}"
  if [ -z "$value" ] && [ -f "$ENV_FILE" ]; then
    value="$(grep -E "^${name}=" "$ENV_FILE" | tail -n 1 | cut -d= -f2- | tr -d '\r' || true)"
  fi
  echo "${value:-$fallback}"
}

PROJECT="${PROJECT:-$(env_value WARDEN_PROJECT_NAME pepperx-warden)}"
WARDEN_URL="${WARDEN_URL:-http://127.0.0.1:$(env_value WARDEN_MANAGEMENT_PORT 9000)}"
API_KEY="$(env_value WARDEN_ADMIN_API_KEY "")"
EDGE_URL="${EDGE_URL:-http://127.0.0.1:$(env_value WARDEN_EDGE_MANAGEMENT_PORT 9001)}"
EDGE_API="${EDGE_URL%/}/_sb/v1.0"
EDGE_TOKEN="${EDGE_TOKEN:-sbadmin}"
REPLICA_PORT="${REPLICA_PORT:-9000}"
MAX_WAIT="${MAX_WAIT:-120}"
STOP_TIMEOUT="${STOP_TIMEOUT:-45}"
WAIT_TCP="${WAIT_TCP:-0}"
POLL_SECONDS="${POLL_SECONDS:-1}"
DOCKER="${DOCKER:-docker}"
CURL="${CURL:-curl}"

if [ -z "$API_KEY" ]; then
  echo "WARDEN_ADMIN_API_KEY is not set (in the environment or docker/.env)." >&2
  exit 1
fi

for tool in "$DOCKER" "$CURL" jq; do
  command -v "$tool" > /dev/null 2>&1 || { echo "$tool is required." >&2; exit 1; }
done

log() {
  echo "$(date +%T) $*"
}

die() {
  echo "$(date +%T) error: $*" >&2
  exit 1
}

# Run a command that changes something, or show it under --dry-run.
mutate() {
  if [ "$DRY_RUN" -eq 1 ]; then
    echo "[dry-run] $*"
  else
    "$@"
  fi
}

warden_post() {
  "$CURL" -fsS -X POST -H "x-api-key: ${API_KEY}" "${WARDEN_URL%/}$1" > /dev/null
}

edge_get() {
  "$CURL" -fsS -H "Authorization: Bearer ${EDGE_TOKEN}" "${EDGE_API}$1"
}

edge_post() {
  "$CURL" -fsS -X POST -H "Authorization: Bearer ${EDGE_TOKEN}" "${EDGE_API}$1" > /dev/null
}

# One replica's own view of the nodes (counts are per replica), read inside its container.
replica_nodes() {
  "$DOCKER" exec "$1" curl -fsS -H "x-api-key: ${API_KEY}" "http://127.0.0.1:${REPLICA_PORT}/v1.0/proxy/nodes?maxResults=1000"
}

containers_of() {
  "$DOCKER" ps --filter "label=com.docker.compose.project=${PROJECT}" --filter "label=com.docker.compose.service=$1" \
    --format '{{.Names}}' | sort
}

address_of() {
  "$DOCKER" inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$1"
}

utc_now() {
  date -u +%Y-%m-%dT%H:%M:%S
}

# Wait for a condition (a function name and its arguments) for up to MAX_WAIT seconds.
wait_for() {
  local what="$1"
  shift
  local waited=0
  until "$@"; do
    waited=$((waited + POLL_SECONDS))
    [ "$waited" -le "$MAX_WAIT" ] || die "timed out after ${MAX_WAIT}s waiting for ${what}"
    sleep "$POLL_SECONDS"
  done
}

container_healthy() {
  [ "$("$DOCKER" inspect -f '{{if .State.Health}}{{.State.Health.Status}}{{else}}{{.State.Status}}{{end}}' "$1")" = "healthy" ]
}

docker_restart() {
  "$DOCKER" restart -t "$STOP_TIMEOUT" "$1" > /dev/null
}

restart() {
  mutate docker_restart "$1"
  log "$1: restarted"
}

# ------------------------------------------------------------------------------------------------ nodes

# Every replica sees at least one node other than $1 present, healthy, and not draining.
others_in_rotation() {
  local address="$1" replica count
  for replica in $WARDENS; do
    count="$(replica_nodes "$replica" | jq --arg id "$address" '[.objects[] | select(.id != $id and .present and .healthy and (.draining | not))] | length')" || return 1
    [ "${count:-0}" -ge 1 ] || return 1
  done
}

# Every replica has applied the drain of $1 and has nothing in flight to it.
node_drained() {
  local address="$1" replica view
  for replica in $WARDENS; do
    view="$(replica_nodes "$replica" | jq -c --arg id "$address" '.objects[] | select(.id == $id)')" || return 1
    [ -n "$view" ] || return 1
    if [ "$WAIT_TCP" = "1" ]; then
      echo "$view" | jq -e '.draining and .idle' > /dev/null || return 1
    else
      echo "$view" | jq -e '.draining and .inFlightRequests == 0' > /dev/null || return 1
    fi
  done
}

# Every replica sees node $1 present and healthy by a health check made after $2.
node_back() {
  local address="$1" since="$2" replica
  for replica in $WARDENS; do
    replica_nodes "$replica" | jq -e --arg id "$address" --arg since "$since" \
      '.objects[] | select(.id == $id) | .present and .healthy and ((.lastCheckUtc // "")[0:19] > $since)' > /dev/null || return 1
  done
}

restart_nodes() {
  local nodes count container address since new_address
  nodes="$(containers_of node)"
  [ -n "$nodes" ] || die "no running node containers in compose project ${PROJECT}"
  count="$(echo "$nodes" | wc -l | tr -d ' ')"
  if [ "$count" -lt 2 ] && [ "$FORCE" -eq 0 ]; then
    die "only one node is running; draining it stops all data-plane traffic (pass --force to do it anyway)"
  fi

  for container in $nodes; do
    address="$(address_of "$container")"
    [ -n "$address" ] || die "$container has no address"
    if [ "$FORCE" -eq 0 ]; then
      wait_for "another node in rotation on every replica before draining $address" others_in_rotation "$address"
    fi

    mutate warden_post "/v1.0/proxy/nodes/${address}/drain"
    log "node $address ($container): draining"
    if [ "$DRY_RUN" -eq 0 ]; then
      wait_for "every replica to drain $address" node_drained "$address"
      log "node $address: drained on every replica"
    fi

    since="$(utc_now)"
    restart "$container"
    new_address="$address"
    if [ "$DRY_RUN" -eq 0 ]; then
      wait_for "$container to be healthy" container_healthy "$container"
      new_address="$(address_of "$container")"
      wait_for "every replica to see $new_address healthy" node_back "$new_address" "$since"
      log "node $new_address: healthy on every replica"
    fi

    # Undrain the address that was drained. A container that came back on a new address joins undrained; this
    # removes the old address's record.
    mutate warden_post "/v1.0/proxy/nodes/${address}/undrain"
    if [ "$new_address" != "$address" ]; then
      log "node $container moved from $address to $new_address; the old drain record was removed"
    fi
    log "node $new_address ($container): back in rotation"
  done
}

# ------------------------------------------------------------------------------------------------ Warden replicas

# The edge sees at least one Warden replica other than $1 healthy and not draining.
other_wardens_in_rotation() {
  local address="$1" count
  count="$(edge_get "/origins/warden-rest/health" | jq --arg addr "$address" \
    '[(.Instances // [])[] | select(.Address != $addr and .IsHealthy and (.Draining | not))] | length')" || return 1
  [ "${count:-0}" -ge 1 ]
}

warden_drained() {
  local instance="$1" status
  status="$(edge_get "/origins/${instance}/drain")" || return 1
  if [ "$WAIT_TCP" = "1" ]; then
    echo "$status" | jq -e '.Draining and .Idle' > /dev/null
  else
    echo "$status" | jq -e '.Draining and .InFlightRequests == 0' > /dev/null
  fi
}

warden_back() {
  local instance="$1" since="$2"
  edge_get "/origins/${instance}/health" 2> /dev/null \
    | jq -e --arg since "$since" '.IsHealthy and ((.LastCheckUtc // "")[0:19] > $since)' > /dev/null
}

restart_wardens() {
  local count container address instance files since new_address new_instance
  count="$(echo "$WARDENS" | wc -l | tr -d ' ')"
  if [ "$count" -lt 2 ] && [ "$FORCE" -eq 0 ]; then
    die "only one Warden replica is running; draining it stops all traffic (pass --force to do it anyway)"
  fi

  for container in $WARDENS; do
    address="$(address_of "$container")"
    [ -n "$address" ] || die "$container has no address"
    instance="warden-rest%40${address}"
    files="warden-files%40${address}"
    if [ "$FORCE" -eq 0 ]; then
      wait_for "another Warden replica in rotation on the edge before draining $address" other_wardens_in_rotation "$address"
    fi

    mutate edge_post "/origins/${instance}/drain"
    mutate edge_post "/origins/${files}/drain"
    log "warden $address ($container): draining on the edge"
    if [ "$DRY_RUN" -eq 0 ]; then
      wait_for "the edge to finish requests to $address" warden_drained "$instance"
      log "warden $address: $(edge_get "/origins/${instance}/drain" | jq -c '{InFlightRequests, TcpConnections, Idle}')"
    fi

    since="$(utc_now)"
    restart "$container"
    new_address="$address"
    new_instance="$instance"
    if [ "$DRY_RUN" -eq 0 ]; then
      wait_for "$container to be healthy" container_healthy "$container"
      new_address="$(address_of "$container")"
      new_instance="warden-rest%40${new_address}"
      wait_for "the edge to see $new_address healthy" warden_back "$new_instance" "$since"
    fi

    if [ "$new_address" = "$address" ]; then
      mutate edge_post "/origins/${instance}/undrain"
      mutate edge_post "/origins/${files}/undrain"
    else
      log "warden $container moved from $address to $new_address; the new instance was never drained"
    fi
    log "warden $new_address ($container): back in rotation"
  done
}

# ------------------------------------------------------------------------------------------------ main

WARDENS="$(containers_of warden)"
[ -n "$WARDENS" ] || die "no running warden containers in compose project ${PROJECT}"
if [ "$DRY_RUN" -eq 1 ]; then
  log "dry run: nothing is drained, restarted, or undrained"
fi

if [ "$DO_NODES" -eq 1 ]; then
  restart_nodes
fi

if [ "$DO_WARDENS" -eq 1 ]; then
  restart_wardens
fi

log "rolling restart finished"
