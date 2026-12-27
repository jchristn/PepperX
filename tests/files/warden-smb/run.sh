#!/usr/bin/env bash
#=============================================================================
# run.sh - opens containers over SMB through Warden with smbclient (SMB 2.0.2
# to 3.1.1) and the Linux kernel client (mount.cifs, 2.1 to 3.1.1) inside a
# privileged container, and checks files, locks, roles, encryption, and tenant
# isolation (run-inside.sh).
#
# Usage:
#   run.sh [--results DIR] [--image TAG] [--name NAME] [--volume NAME]
#
# Arguments (all optional):
#   --results DIR   Where checks.txt and suite.json go.
#                   Default: ./warden-smb-results
#   --image TAG     Image tag to build and run. Default: px-warden-smb:local
#   --name NAME     Container name. Default: px-warden-smb-<pid>
#   --volume NAME   NuGet cache volume. Default: px-warden-smb-nuget
#
# Everything runs in the one container: the WardenSmbClients suite starts a node
# and Warden (SMB on 445, no port is published) and runs run-inside.sh.
# Exits 0 when every check passed, 1 when one failed, 2 on bad arguments, 3
# when docker is unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
ROOT="$(cd "${HERE}/../../.." && pwd)"
RESULTS="$(pwd)/warden-smb-results"
IMAGE="px-warden-smb:local"
NAME="px-warden-smb-$$"
VOLUME="px-warden-smb-nuget"

usage() { sed -n '2,22p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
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

# --privileged lets the container mount CIFS; it is removed when it exits.
docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --privileged --name "${NAME}" \
  -v "${ROOT}/src:/repo/src:ro" -v "${ROOT}/sdk/csharp:/repo/sdk/csharp:ro" \
  -v "${VOLUME}:/root/.nuget/packages" -v "${RESULTS}:/results" \
  "${IMAGE}"
rc=$?
echo "results: ${RESULTS}/checks.txt, suite.json"
exit ${rc}
