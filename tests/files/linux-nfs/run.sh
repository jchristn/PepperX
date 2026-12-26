#!/usr/bin/env bash
#=============================================================================
# run.sh - mounts a PepperX node's NFS exports with the Linux kernel client
# (NFS v3, v4.0, v4.1, v4.2) inside a privileged container and runs the file,
# lock, cross-protocol (S3), build, and pjdfstest checks in run-inside.sh.
#
# Usage:
#   run.sh [--host HOST] [--network NET] [--rest-port N] [--s3-port N]
#          [--mode Durable|Memory] [--versions "3 4.0 4.1 4.2"]
#          [--pjd-version V|none] [--dirs "chmod chown ..."] [--jobs N]
#          [--timeout S] [--skip-build] [--results DIR] [--label TEXT]
#          [--image TAG] [--name NAME] [--tls-ca FILE]
#
# Arguments (all optional):
#   --host HOST     The PepperX node as the harness container sees it.
#                   Default: host.docker.internal
#   --network NET   Docker network to join (for a node running in a container
#                   on that network; --host is then its container name).
#   --rest-port N   REST port. Default: 8000
#   --s3-port N     S3 port (anonymous access on). Default: 8001
#   --mode MODE     Durable or Memory. Default: Durable
#   --versions LIST NFS versions to mount. Default: "3 4.0 4.1 4.2"
#   --pjd-version V The mount pjdfstest runs over, or none. Default: 4.2
#   --dirs LIST     pjdfstest directories. Default: all of them
#   --jobs N        pjdfstest files run at once. Default: 4
#   --timeout S     Seconds per pjdfstest file. Default: 900
#   --skip-build    Skip the builds and the git clone.
#   --fio-mib N     Sequential size for fio; 0 skips fio. Default: 128
#   --keep          Leave the PepperX container and export of the run.
#   --results DIR   Where checks.txt, TAP logs, and the summary go.
#                   Default: ./linux-nfs-results
#   --label TEXT    Label for the pjdfstest summary. Default: nfs
#   --image TAG     Image tag to build and run. Default: px-linux-nfs:local
#   --name NAME     Container name. Default: px-linux-nfs-<pid>
#   --tls-ca FILE   Mount over RPC-with-TLS (TLS 1.3) through a relay that
#                   verifies the node's certificate with this CA; its name
#                   must be HOST. NFSv4 only: --versions "4.0 4.1 4.2".
#
# The node needs Nfs.Enabled with the standard ports (NFS 2049, MOUNT 20048,
# NLM 32803, rpcbind 111), REST without credentials, and S3 with
# S3.AllowAnonymous. Each run creates a container and an export open to
# 0.0.0.0/0 with Squash None, and removes them at the end.
# Exits 0 when every check passed (pjdfstest failures do not count; compare
# with ../pjdfstest/expected-failures.txt), 1 when a check failed, 2 on bad
# arguments, 3 when docker or the server is unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
HOST="host.docker.internal"
NETWORK=""
REST_PORT=8000
S3_PORT=8001
MODE="Durable"
VERSIONS="3 4.0 4.1 4.2"
PJD_VERSION="4.2"
DIRS=""
JOBS=4
TIMEOUT=900
SKIP_BUILD=0
TLS_CA=""
RESULTS="$(pwd)/linux-nfs-results"
LABEL="nfs"
FIO_MIB=128
KEEP=0
IMAGE="px-linux-nfs:local"
NAME="px-linux-nfs-$$"

usage() { sed -n '3,45p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --host)        HOST="$2"; shift 2 ;;
    --network)     NETWORK="$2"; shift 2 ;;
    --rest-port)   REST_PORT="$2"; shift 2 ;;
    --s3-port)     S3_PORT="$2"; shift 2 ;;
    --mode)        MODE="$2"; shift 2 ;;
    --versions)    VERSIONS="$2"; shift 2 ;;
    --pjd-version) PJD_VERSION="$2"; shift 2 ;;
    --dirs)        DIRS="$2"; shift 2 ;;
    --jobs)        JOBS="$2"; shift 2 ;;
    --timeout)     TIMEOUT="$2"; shift 2 ;;
    --skip-build)  SKIP_BUILD=1; shift ;;
    --fio-mib)     FIO_MIB="$2"; shift 2 ;;
    --keep)        KEEP=1; shift ;;
    --results)     RESULTS="$2"; shift 2 ;;
    --label)       LABEL="$2"; shift 2 ;;
    --image)       IMAGE="$2"; shift 2 ;;
    --name)        NAME="$2"; shift 2 ;;
    --tls-ca)      TLS_CA="$2"; shift 2 ;;
    -h|--help)     usage ;;
    *) echo "unknown argument: $1"; usage ;;
  esac
done

command -v docker >/dev/null 2>&1 || { echo "docker is not available"; exit 3; }
mkdir -p "${RESULTS}" || exit 2
RESULTS="$(cd "${RESULTS}" && pwd)"

# The build context is tests/files, so the image can take summarize.py from ../pjdfstest.
docker build -q -t "${IMAGE}" -f "${HERE}/Dockerfile" "${HERE}/.." >/dev/null || { echo "image build failed"; exit 3; }

NET_ARGS="--add-host host.docker.internal:host-gateway"
[ -n "${NETWORK}" ] && NET_ARGS="--network ${NETWORK}"
DIR_ARGS=()
[ -n "${DIRS}" ] && DIR_ARGS=(-e "PJD_DIRS=${DIRS}")
if [ -n "${TLS_CA}" ]; then
  [ -f "${TLS_CA}" ] || { echo "no such file: ${TLS_CA}"; exit 2; }
  case " ${VERSIONS} " in *" 3 "*) echo "--tls-ca needs --versions without 3"; exit 2 ;; esac
  TLS_CA="$(cd "$(dirname "${TLS_CA}")" && pwd)/$(basename "${TLS_CA}")"
  DIR_ARGS+=(-e "PX_TLS_CA=/tls/ca.pem" -v "${TLS_CA}:/tls/ca.pem:ro")
fi

# --privileged lets the container mount NFS; the container is removed when it exits.
# shellcheck disable=SC2086
docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --privileged --name "${NAME}" ${NET_ARGS} \
  -e PX_HOST="${HOST}" -e PX_REST_PORT="${REST_PORT}" -e PX_S3_PORT="${S3_PORT}" \
  -e PX_MODE="${MODE}" -e NFS_VERSIONS="${VERSIONS}" -e PJD_VERSION="${PJD_VERSION}" \
  -e PJD_JOBS="${JOBS}" -e PJD_TIMEOUT="${TIMEOUT}" -e PJD_LABEL="${LABEL}" -e SKIP_BUILD="${SKIP_BUILD}" \
  -e FIO_MIB="${FIO_MIB}" -e KEEP="${KEEP}" \
  ${DIR_ARGS[@]+"${DIR_ARGS[@]}"} \
  -v "${RESULTS}:/results" \
  "${IMAGE}"
rc=$?
echo "results: ${RESULTS}/checks.txt, summary.txt, failures.tsv, tap/"
exit ${rc}
