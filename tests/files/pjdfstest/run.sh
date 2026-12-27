#!/usr/bin/env bash
#=============================================================================
# run.sh - runs the classic pjdfstest suite against the PepperX node
# filesystem REST API (/v1.0/containers/{container}/fs) through the Python
# shim in this directory, inside a Linux container.
#
# Usage:
#   run.sh [--url URL] [--network NET] [--dirs "chmod chown ..."] [--jobs N]
#          [--timeout S]
#          [--results DIR] [--label TEXT] [--image TAG] [--name NAME]
#
# Arguments (all optional):
#   --url URL       PepperX REST base URL as the container sees it.
#                   Default: http://host.docker.internal:8000
#   --network NET   Docker network to join (for a node running in a container
#                   there; --url then names that container).
#   --dirs LIST     pjdfstest test directories. Default: chmod chown ftruncate
#                   granular link mkdir mkfifo mknod open rename rmdir symlink
#                   truncate unlink utimensat
#   --jobs N        Test files run at once. Default: 4
#   --timeout S     Seconds per test file. Default: 900
#   --results DIR   Where TAP logs and the summary go. Default: ./pjdfstest-results
#   --label TEXT    Label for the summary (for example Memory or Durable).
#   --image TAG     Image tag to build and run. Default: px-pjdfstest:local
#   --name NAME     Container name. Default: px-pjdfstest-<pid>
#   --special-as-file
#                   For an older node: mkfifo, mknod, and bind make a file
#                   instead of failing, so tests that loop over file types
#                   keep going. Not for reported numbers.
#
# Each run creates a new PepperX container (pjdfs-<time>-<pid>) through the
# REST API; the server needs no credentials (a node without auth) or must
# accept anonymous requests. The harness container is removed when it exits.
# Exits 0 when the run completes (whatever the pass rate; compare with
# expected-failures.txt), 2 on bad arguments, 3 when docker or the server is
# unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
URL="http://host.docker.internal:8000"
NETWORK=""
DIRS="chmod chown ftruncate granular link mkdir mkfifo mknod open rename rmdir symlink truncate unlink utimensat"
JOBS=4
TIMEOUT=900
RESULTS="$(pwd)/pjdfstest-results"
LABEL="run"
IMAGE="px-pjdfstest:local"
NAME="px-pjdfstest-$$"
SPECIAL=0

usage() { sed -n '2,39p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --url)     URL="${2%/}"; shift 2 ;;
    --network) NETWORK="$2"; shift 2 ;;
    --dirs)    DIRS="$2"; shift 2 ;;
    --jobs)    JOBS="$2"; shift 2 ;;
    --timeout) TIMEOUT="$2"; shift 2 ;;
    --results) RESULTS="$2"; shift 2 ;;
    --label)   LABEL="$2"; shift 2 ;;
    --image)   IMAGE="$2"; shift 2 ;;
    --name)    NAME="$2"; shift 2 ;;
    --special-as-file) SPECIAL=1; shift ;;
    -h|--help) usage ;;
    *) echo "unknown argument: $1"; usage ;;
  esac
done

command -v docker >/dev/null 2>&1 || { echo "docker is not available"; exit 3; }
mkdir -p "${RESULTS}" || exit 2
RESULTS="$(cd "${RESULTS}" && pwd)"

docker build -q -t "${IMAGE}" "${HERE}" >/dev/null || { echo "image build failed"; exit 3; }

NET_ARGS="--add-host host.docker.internal:host-gateway"
[ -n "${NETWORK}" ] && NET_ARGS="--network ${NETWORK}"

# --tmpfs gives the mount a known filesystem type (pjdfstest's conf reads it
# with df); the directory holds only the shim's local mirror of folders.
# shellcheck disable=SC2086
docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --name "${NAME}" ${NET_ARGS} \
  --tmpfs /mnt/px:rw,exec,mode=0755 \
  -e PX_URL="${URL}" -e PJD_DIRS="${DIRS}" -e PJD_JOBS="${JOBS}" \
  -e PJD_TIMEOUT="${TIMEOUT}" -e PJD_LABEL="${LABEL}" \
  -e PX_SHIM_SPECIAL_AS_FILE="${SPECIAL}" \
  -v "${RESULTS}:/results" \
  "${IMAGE}"
rc=$?
[ ${rc} -eq 3 ] && exit 3
echo "results: ${RESULTS}/summary.txt, results.tsv, failures.tsv, tap/"
exit 0
