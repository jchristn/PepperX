#!/bin/bash
#=============================================================================
# run.sh - runs pynfs, the NFSv4 server conformance suite, against a PepperX
# node and compares the failures with nfs40-, nfs41-, and
# nfs42-expected-failures.txt.
#
# Usage:
#   run.sh [--host HOST] [--network NET] [--rest-port N] [--nfs-port N]
#          [--mode Durable|Memory] [--minors "0 1 2"] [--codes "all"]
#          [--results DIR] [--image TAG] [--name NAME] [--keep]
#
# Arguments (all optional):
#   --host HOST     The PepperX node as the harness container sees it.
#                   Default: host.docker.internal
#   --network NET   Docker network to join (for a node running in a container
#                   on that network; --host is then its container name).
#   --rest-port N   REST port. Default: 8000
#   --nfs-port N    NFS port. Default: 2049
#   --mode MODE     Durable or Memory: which expected failures apply.
#                   Default: Durable
#   --minors LIST   NFSv4 minor versions, of 0, 1, and 2. Default: all three
#   --codes LIST    pynfs test codes and flags, for example "RNM21 LOCK1" or
#                   "lock nodeleg". Default: all
#   --results DIR   Where nfs40/, nfs41/, and nfs42/ go, each with summary.txt,
#                   output.log, and results.json. Default: ./pynfs-results
#   --image TAG     Image tag to build and run. Default: px-pynfs:local
#   --name NAME     Container name. Default: px-pynfs-<pid>
#   --keep          Leave the PepperX container and export of the run.
#
# The node needs Nfs.Enabled and REST without credentials. To have a node
# started and removed as well: ../run.sh pynfs
# Exits 0 when exactly the listed tests failed, 1 when an unlisted test failed
# or a listed one passed, 2 on bad arguments, 3 when docker or the server is
# unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
HOST="host.docker.internal"
NETWORK=""
REST_PORT=8000
NFS_PORT=2049
MODE="Durable"
MINORS="0 1 2"
CODES="all"
RESULTS="$(pwd)/pynfs-results"
IMAGE="px-pynfs:local"
NAME="px-pynfs-$$"
KEEP=0

usage() { sed -n '3,35p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --host)      HOST="$2"; shift 2 ;;
    --network)   NETWORK="$2"; shift 2 ;;
    --rest-port) REST_PORT="$2"; shift 2 ;;
    --nfs-port)  NFS_PORT="$2"; shift 2 ;;
    --mode)      MODE="$2"; shift 2 ;;
    --minors)    MINORS="$2"; shift 2 ;;
    --codes)     CODES="$2"; shift 2 ;;
    --results)   RESULTS="$2"; shift 2 ;;
    --image)     IMAGE="$2"; shift 2 ;;
    --name)      NAME="$2"; shift 2 ;;
    --keep)      KEEP=1; shift ;;
    -h|--help)   usage ;;
    *) echo "unknown argument: $1"; usage ;;
  esac
done
case "${MODE}" in Durable|Memory) ;; *) echo "--mode is Durable or Memory"; exit 2 ;; esac
for m in ${MINORS}; do case "${m}" in 0|1|2) ;; *) echo "--minors takes 0, 1, and 2"; exit 2 ;; esac; done

command -v docker >/dev/null 2>&1 || { echo "docker is not available"; exit 3; }
mkdir -p "${RESULTS}" || exit 2
RESULTS="$(cd "${RESULTS}" && pwd)"
docker build -q -t "${IMAGE}" "${HERE}" >/dev/null || { echo "image build failed"; exit 3; }

NET_ARGS="--add-host host.docker.internal:host-gateway"
[ -n "${NETWORK}" ] && NET_ARGS="--network ${NETWORK}"
# shellcheck disable=SC2086
docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --name "${NAME}" ${NET_ARGS} \
  -e PX_HOST="${HOST}" -e PX_REST_PORT="${REST_PORT}" -e PX_NFS_PORT="${NFS_PORT}" -e PX_MODE="${MODE}" \
  -e MINORS="${MINORS}" -e CODES="${CODES}" -e KEEP="${KEEP}" \
  -v "${RESULTS}:/results" \
  "${IMAGE}"
rc=$?
echo "results: ${RESULTS}/nfs4*/summary.txt, output.log, results.json"
exit ${rc}
