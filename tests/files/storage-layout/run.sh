#!/usr/bin/env bash
#=============================================================================
# run.sh - performs the walkthroughs of docs/MULTIPROTOCOL_STORAGE_LAYOUT.md on
# a running PepperX node, over S3, REST, WebSocket, MCP, RESP, NFS, and SMB, and
# checks the PostgreSQL rows, manifest records, and shard files they leave.
#
# Usage:
#   PX_DB="host=... port=... dbname=... user=... password=..." run.sh [options]
#   run.sh --memory [options]
#
# Arguments (all optional):
#   --memory            The node is in Memory mode: only bytes are checked.
#   --volume DIR        A storage volume on this machine (repeat for each).
#                       Without it the shard files are not looked at.
#   --only "NAMES"      Walkthroughs to run, by name. Default: all
#   --host HOST         The node as the harness container sees it.
#                       Default: host.docker.internal
#   --network NET       Docker network to join (--host is then a container).
#   --rest-port N       REST port. Default: 8000
#   --s3-port N         S3 port. Default: 8001
#   --ws-port N         WebSocket port. Default: 8002
#   --mcp-port N        MCP port (HTTP). Default: 8003
#   --resp-port N       RESP port. Default: 6379
#   --nfs-port N        NFS port. Default: 2049
#   --mount-port N      MOUNT port. Default: 20048
#   --smb-port N        SMB port. Default: 445
#   --results DIR       Where walkthroughs.txt goes. Default: ./layout-results
#   --image TAG         Image to build and run. Default: px-storage-layout:local
#   --name NAME         Container name. Default: px-storage-layout-<pid>
#
# Environment:
#   PX_DB               The node's database as the container sees it, as a libpq
#                       connection string. It is not printed.
#
# The node needs Nfs.Enabled, Smb.Enabled, and REST and S3 without credentials.
# Exits 0 when every check held, 1 when one did not, 2 on bad arguments, 3 when
# docker is unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
HOST="host.docker.internal"; NETWORK=""; ONLY=""; MEMORY=0
REST_PORT=8000; S3_PORT=8001; WS_PORT=8002; MCP_PORT=8003; RESP_PORT=6379
NFS_PORT=2049; MOUNT_PORT=20048; SMB_PORT=445
RESULTS="$(pwd)/layout-results"
IMAGE="px-storage-layout:local"; NAME="px-storage-layout-$$"
VOLUME_ARGS=(); INSIDE=""

usage() { sed -n '3,37p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --memory) MEMORY=1; shift; continue ;;
    -h|--help) usage ;;
  esac
  [ $# -ge 2 ] || { echo "missing value: $1"; usage; }
  case "$1" in
    --volume)
      DIR="$(cd "$2" 2>/dev/null && pwd)" || { echo "no such folder: $2"; exit 2; }
      IN="/volumes/$((${#VOLUME_ARGS[@]} / 2 + 1))"
      VOLUME_ARGS+=(-v "${DIR}:${IN}:ro"); INSIDE="${INSIDE:+${INSIDE}:}${IN}" ;;
    --only)       ONLY="$2" ;;
    --host)       HOST="$2" ;;
    --network)    NETWORK="$2" ;;
    --rest-port)  REST_PORT="$2" ;;
    --s3-port)    S3_PORT="$2" ;;
    --ws-port)    WS_PORT="$2" ;;
    --mcp-port)   MCP_PORT="$2" ;;
    --resp-port)  RESP_PORT="$2" ;;
    --nfs-port)   NFS_PORT="$2" ;;
    --mount-port) MOUNT_PORT="$2" ;;
    --smb-port)   SMB_PORT="$2" ;;
    --results)    RESULTS="$2" ;;
    --image)      IMAGE="$2" ;;
    --name)       NAME="$2" ;;
    *) echo "unknown argument: $1"; usage ;;
  esac
  shift 2
done
PX_DB="${PX_DB:-}"
[ "${MEMORY}" = 1 ] && PX_DB=""
[ "${MEMORY}" = 0 ] && [ -z "${PX_DB}" ] && { echo "set PX_DB, or give --memory"; exit 2; }
export PX_DB

command -v docker >/dev/null 2>&1 || { echo "docker is not available"; exit 3; }
mkdir -p "${RESULTS}" || exit 2
RESULTS="$(cd "${RESULTS}" && pwd)"
docker build -q -t "${IMAGE}" "${HERE}" >/dev/null || { echo "image build failed"; exit 3; }
NET_ARGS="--add-host host.docker.internal:host-gateway"
[ -n "${NETWORK}" ] && NET_ARGS="--network ${NETWORK}"

# PX_DB goes in by name, so it is on no command line.
# shellcheck disable=SC2086
docker run --rm --name "${NAME}" ${NET_ARGS} -e PX_DB \
  -e PX_HOST="${HOST}" -e PX_REST_PORT="${REST_PORT}" -e PX_S3_PORT="${S3_PORT}" -e PX_WS_PORT="${WS_PORT}" -e PX_MCP_PORT="${MCP_PORT}" \
  -e PX_RESP_PORT="${RESP_PORT}" -e PX_NFS_PORT="${NFS_PORT}" -e PX_MOUNT_PORT="${MOUNT_PORT}" -e PX_SMB_PORT="${SMB_PORT}" \
  -e PX_VOLUMES="${INSIDE}" -e PX_ONLY="${ONLY}" ${VOLUME_ARGS[@]+"${VOLUME_ARGS[@]}"} \
  "${IMAGE}" | tee "${RESULTS}/walkthroughs.txt"
rc=${PIPESTATUS[0]}
echo "results: ${RESULTS}/walkthroughs.txt"
exit "${rc}"
