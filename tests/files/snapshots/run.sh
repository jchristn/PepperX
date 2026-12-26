#!/usr/bin/env bash
#=============================================================================
# run.sh - reads a PepperX node's snapshots with real Linux clients in a
# privileged container: the kernel NFS client (.snapshot, NFS v3 to v4.2), the
# kernel SMB client (@GMT- paths), and smbclient (the list of versions).
#
# Usage:
#   run.sh [--host HOST] [--network NET] [--rest-port N] [--nfs-port N]
#          [--mount-port N] [--smb-port N] [--nfs-versions "3 4.0 4.1 4.2"]
#          [--smb-versions "2.1 3.0 3.1.1"] [--results DIR] [--image TAG]
#          [--name NAME]
#
# Arguments (all optional):
#   --host HOST         The node as the harness container sees it.
#                       Default: host.docker.internal
#   --network NET       Docker network to join (--host is then a container).
#   --rest-port N       REST port. Default: 8000
#   --nfs-port N        NFS port. Default: 2049
#   --mount-port N      MOUNT port (NFS v3). Default: 20048
#   --smb-port N        SMB port. Default: 445
#   --nfs-versions L    NFS versions. Default: "3 4.0 4.1 4.2"
#   --smb-versions L    mount.cifs versions. Default: "2.1 3.0 3.1.1"
#   --results DIR       Where checks.txt goes. Default: ./snapshots-results
#   --image TAG         Image tag to build and run. Default: px-snapshots:local
#   --name NAME         Container name. Default: px-snapshots-<pid>
#
# The node needs Nfs.Enabled, Smb.Enabled, and REST without credentials.
# Exits 0 when no check failed, 1 when one failed, 2 on bad arguments, 3 when
# docker or the server is unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
HOST="host.docker.internal"; NETWORK=""
REST_PORT=8000; NFS_PORT=2049; MOUNT_PORT=20048; SMB_PORT=445
NFS_VERSIONS="3 4.0 4.1 4.2"; SMB_VERSIONS="2.1 3.0 3.1.1"
RESULTS="$(pwd)/snapshots-results"
IMAGE="px-snapshots:local"; NAME="px-snapshots-$$"

usage() { sed -n '2,31p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --host)         HOST="$2"; shift 2 ;;
    --network)      NETWORK="$2"; shift 2 ;;
    --rest-port)    REST_PORT="$2"; shift 2 ;;
    --nfs-port)     NFS_PORT="$2"; shift 2 ;;
    --mount-port)   MOUNT_PORT="$2"; shift 2 ;;
    --smb-port)     SMB_PORT="$2"; shift 2 ;;
    --nfs-versions) NFS_VERSIONS="$2"; shift 2 ;;
    --smb-versions) SMB_VERSIONS="$2"; shift 2 ;;
    --results)      RESULTS="$2"; shift 2 ;;
    --image)        IMAGE="$2"; shift 2 ;;
    --name)         NAME="$2"; shift 2 ;;
    -h|--help)      usage ;;
    *) echo "unknown argument: $1"; usage ;;
  esac
done

command -v docker >/dev/null 2>&1 || { echo "docker is not available"; exit 3; }
mkdir -p "${RESULTS}" || exit 2
RESULTS="$(cd "${RESULTS}" && pwd)"
docker build -q -t "${IMAGE}" "${HERE}" >/dev/null || { echo "image build failed"; exit 3; }
NET_ARGS="--add-host host.docker.internal:host-gateway"
[ -n "${NETWORK}" ] && NET_ARGS="--network ${NETWORK}"

# --privileged lets the container mount NFS and CIFS; it is removed when it exits.
# shellcheck disable=SC2086
docker run --rm --privileged --name "${NAME}" ${NET_ARGS} \
  -e PX_HOST="${HOST}" -e PX_REST_PORT="${REST_PORT}" -e PX_NFS_PORT="${NFS_PORT}" -e PX_MOUNT_PORT="${MOUNT_PORT}" \
  -e PX_SMB_PORT="${SMB_PORT}" -e NFS_VERSIONS="${NFS_VERSIONS}" -e SMB_VERSIONS="${SMB_VERSIONS}" \
  -v "${RESULTS}:/results" "${IMAGE}"
rc=$?
echo "results: ${RESULTS}/checks.txt"
exit ${rc}
