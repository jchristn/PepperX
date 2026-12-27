#!/usr/bin/env bash
#=============================================================================
# run.sh - mounts NFS through Warden with the Linux kernel client (NFS v3 with
# MOUNT and NLM, v4.0, v4.1, v4.2) inside a privileged container, with client
# certificates over RPC-with-TLS, and checks files, locks, roles, and tenant
# isolation (run-inside.sh).
#
# Usage:
#   run.sh [--results DIR] [--image TAG] [--name NAME] [--volume NAME]
#
# Arguments (all optional):
#   --results DIR   Where checks.txt, the relay logs, and suite.json go.
#                   Default: ./warden-nfs-results
#   --image TAG     Image tag to build and run. Default: px-warden-nfs:local
#   --name NAME     Container name. Default: px-warden-nfs-<pid>
#   --volume NAME   NuGet cache volume. Default: px-warden-nfs-nuget
#
# Everything runs in the one container: the WardenNfsKernel suite starts a node
# and Warden (NFS on 2049, MOUNT 20048, NLM 32803) and runs run-inside.sh,
# which relays each identity's connections over RPC-with-TLS from a network
# namespace, because Docker Desktop's kernel has no in-kernel TLS for NFS.
# Exits 0 when every check passed, 1 when one failed, 2 on bad arguments, 3
# when docker is unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "${HERE}/../../.." && pwd)"
RESULTS="$(pwd)/warden-nfs-results"
IMAGE="px-warden-nfs:local"
NAME="px-warden-nfs-$$"
VOLUME="px-warden-nfs-nuget"

usage() { sed -n '2,26p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --results) RESULTS="$2"; shift 2 ;;
    --image)   IMAGE="$2"; shift 2 ;;
    --name)    NAME="$2"; shift 2 ;;
    --volume)  VOLUME="$2"; shift 2 ;;
    -h|--help) usage ;;
    *) echo "unknown argument: $1"; usage ;;
  esac
done

command -v docker >/dev/null 2>&1 || { echo "docker is not available"; exit 3; }
mkdir -p "${RESULTS}" || exit 2
RESULTS="$(cd "${RESULTS}" && pwd)"
docker build -q -t "${IMAGE}" "${HERE}" >/dev/null || { echo "image build failed"; exit 3; }
docker volume create "${VOLUME}" >/dev/null

# --privileged lets the container mount NFS and create network namespaces; it is removed when it exits.
docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --privileged --name "${NAME}" \
  -v "${ROOT}/src:/repo/src:ro" -v "${ROOT}/sdk/csharp:/repo/sdk/csharp:ro" \
  -v "${VOLUME}:/root/.nuget/packages" -v "${RESULTS}:/results" \
  "${IMAGE}"
rc=$?
echo "results: ${RESULTS}/checks.txt, suite.json, relay-*.log"
exit ${rc}
