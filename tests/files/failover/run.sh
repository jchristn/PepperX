#!/bin/bash
#=============================================================================
# run.sh - node failover with real clients: two PepperX nodes on one database,
# two Linux clients (NFS v3 with NLM, 4.0, 4.1, and SMB 3.1.1), and a floating
# address (HAProxy). Kills or pauses a node under a client that holds a lock
# and writes, while another client asks for the same lock. Checks before that
# that no client reads old data from its cache.
#
# Usage:
#   run.sh [--scenarios "coherence kill client-died short-pause long-pause"]
#          [--protocols "3 4.0 4.1 smb"] [--lease S] [--grace S]
#          [--move-after S] [--results DIR] [--project NAME] [--keep]
#
# Arguments (all optional):
#   --scenarios LIST  Default: all five; driver.py describes them.
#   --protocols LIST  Run at the same time, each on its own file.
#                     Default: "3 4.0 4.1 smb"
#   --lease S         Files.LockLeaseSeconds, 15 to 600. Default: 90
#   --grace S         Nfs.GracePeriodSeconds. Default: 90
#   --move-after S    How long a node is dead before the floating address
#                     leads NFS to the other. Default: 4/3 of the lease plus
#                     5 s. An earlier move costs NFSv4 clients their locks.
#   --results DIR     Where checks.txt, summary.txt, and the logs of clients
#                     and nodes go. Default: ./failover-results
#   --project NAME    Compose project. Default: px-files-failover-<pid>
#   --keep            Leave the cluster running.
#
# The whole set takes about 28 minutes with the default lease and grace.
# Exits 0 when only the checks of expected-failures.txt failed, 1 when another
# failed or a listed one passed, 2 on bad arguments, 3 when docker or the
# cluster is unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
SCENARIOS="coherence kill client-died short-pause long-pause"
PROTOCOLS="3 4.0 4.1 smb"
LEASE=90
GRACE=90
MOVE=""
RESULTS="$(pwd)/failover-results"
PROJECT="px-files-failover-$$"
KEEP=0

usage() { sed -n '3,33p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --scenarios)  SCENARIOS="$2"; shift 2 ;;
    --protocols)  PROTOCOLS="$2"; shift 2 ;;
    --lease)      LEASE="$2"; shift 2 ;;
    --grace)      GRACE="$2"; shift 2 ;;
    --move-after) MOVE="$2"; shift 2 ;;
    --results)    RESULTS="$2"; shift 2 ;;
    --project)    PROJECT="$2"; shift 2 ;;
    --keep)       KEEP=1; shift ;;
    -h|--help)    usage ;;
    *) echo "unknown argument: $1"; usage ;;
  esac
done
for s in ${SCENARIOS}; do case "${s}" in coherence|kill|client-died|short-pause|long-pause) ;; *) echo "unknown scenario: ${s}"; exit 2 ;; esac; done
for p in ${PROTOCOLS}; do case "${p}" in 3|4.0|4.1|smb) ;; *) echo "unknown protocol: ${p}"; exit 2 ;; esac; done
[ "${LEASE}" -ge 15 ] 2>/dev/null && [ "${GRACE}" -ge 1 ] 2>/dev/null || { echo "--lease is 15 to 600 seconds, --grace a number of seconds"; exit 2; }
[ -n "${MOVE}" ] || MOVE=$(( LEASE * 4 / 3 + 5 ))
[ "${MOVE}" -ge 1 ] 2>/dev/null || { echo "--move-after is a number of seconds"; exit 2; }

docker info >/dev/null 2>&1 || { echo "docker is not available"; exit 3; }
mkdir -p "${RESULTS}" || exit 2
RESULTS="$(cd "${RESULTS}" && pwd)"
export PX_FILES_RESULTS="${RESULTS}" PX_FILES_LEASE_SECONDS="${LEASE}" PX_FILES_GRACE_SECONDS="${GRACE}"
export PX_FILES_NFS_FALL=$(( (MOVE + 4) / 5 ))

compose() { docker compose -p "${PROJECT}" -f "${HERE}/../compose.yaml" --profile cluster "$@"; }
down() {
  # The driver unmounts the clients when it is stopped. A client removed with a dead mount would hang sync for all of Docker.
  docker stop --time 180 "${PROJECT}-driver" >/dev/null 2>&1
  if [ "${KEEP}" -eq 1 ]; then echo "kept: docker compose -p ${PROJECT} -f ${HERE}/../compose.yaml --profile cluster down -v"; return; fi
  compose down -v --remove-orphans --timeout 5 >/dev/null 2>&1 || echo "WARNING: compose project ${PROJECT} was not removed"
}
trap down EXIT
trap 'exit 130' INT TERM

docker build -q -t px-files-failover-driver:local -f "${HERE}/Dockerfile.driver" "${HERE}" >/dev/null || { echo "image build failed"; exit 3; }
compose up -d --build --wait --quiet-pull > "${RESULTS}/compose.log" 2>&1 || { echo "the cluster did not start:"; tail -20 "${RESULTS}/compose.log"; exit 3; }

# The driver controls the cluster's containers through the Docker socket.
docker run --rm --init --name "${PROJECT}-driver" -v /var/run/docker.sock:/var/run/docker.sock -v "${RESULTS}:/results" \
  -e PROJECT="${PROJECT}" -e SCENARIOS="${SCENARIOS}" -e PROTOCOLS="${PROTOCOLS}" -e LEASE="${LEASE}" -e GRACE="${GRACE}" \
  px-files-failover-driver:local &
wait $!
rc=$?
echo "results: ${RESULTS}/summary.txt, checks.txt, and a directory for each scenario"
exit ${rc}
