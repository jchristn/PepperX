#!/usr/bin/env bash
#=============================================================================
# run.sh - SMB interoperability harness for the PepperX SMB listener: Samba
# smbtorture, the Linux kernel client (mount.cifs), smbclient, pjdfstest over
# the mount, and REST/SMB cross-protocol checks, from one Linux container.
#
# Usage:
#   run.sh [--url URL] [--network NET] [--smb-host HOST] [--smb-port PORT]
#          [--parts torture,mount,smbclient,python,pjdfstest,cross] [--label TEXT]
#          [--suites "smb2.connect smb2.read ..."] [--torture-dialect D]
#          [--torture-options TEXT]
#          [--mount-versions "2.1 3.0 3.1.1"] [--mount-options TEXT]
#          [--pjd-dirs "open rename ..."] [--jobs N] [--torture-timeout S]
#          [--results DIR]
#          [--image TAG] [--name NAME] [--keep]
#
# Arguments (all optional):
#   --url URL            PepperX REST base URL as the container sees it.
#                        Default: http://host.docker.internal:8000
#   --network NET        Docker network to join (for a node running in a
#                        container there; --url then names that container).
#   --smb-host HOST      SMB server host as the container sees it.
#                        Default: the host of --url
#   --smb-port PORT      SMB port. Default: 445
#   --parts LIST         Comma-separated parts. Default: all six.
#   --label TEXT         Run label (Memory or Durable); expected failures
#                        marked with a label apply only to that label.
#   --suites LIST        smbtorture suites. Default: see DEFAULT_SUITES below.
#   --torture-dialect D  Pin smbtorture to one dialect: SMB2_02, SMB2_10,
#                        SMB3_00, SMB3_02, or SMB3_11. Default: negotiate.
#   --torture-options T  Extra smbtorture arguments; quote an option with
#                        spaces: "'--option=client smb encrypt=required'".
#   --mount-versions L   mount.cifs vers= values. Default: 2.1 3.0 3.0.2 3.1.1
#   --mount-options T    Extra mount.cifs options (for example seal).
#   --pjd-dirs LIST      pjdfstest directories. Default: ftruncate mkdir open
#                        rename rmdir truncate unlink utimensat
#   --jobs N             pjdfstest files run at once. Default: 4
#   --torture-timeout S  Seconds per smbtorture suite (a hung suite is then
#                        resumed one subtest at a time, S/3 each). Default: 600
#   --results DIR        Where logs and the summary go. Default: ./smb-results
#   --image TAG          Image tag to build and run. Default: px-smb-interop:local
#   --name NAME          Container name. Default: px-smb-interop-<pid>
#   --keep               Do not remove the PepperX containers, shares, and
#                        account the run created (for debugging).
#
# The run creates its own PepperX containers (smbi-*, smbs-*, smbg-*), an SMB
# account with a random password, and shares through the REST API, and removes
# them at the end. The REST API must accept the requests without credentials.
# The harness container runs privileged (mount.cifs needs it) and is removed
# when it exits. Exit status: 0 when every failure is in expected-failures.txt
# and every listed test still fails, 1 when either is not so, 2 on bad
# arguments, 3 when docker or the server is unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
URL="http://host.docker.internal:8000"
NETWORK=""
SMB_HOST=""
SMB_PORT="445"
PARTS="torture,mount,smbclient,python,pjdfstest,cross"
LABEL="run"
DEFAULT_SUITES="smb2.connect smb2.create smb2.read smb2.rw smb2.getinfo smb2.setinfo smb2.dir smb2.rename smb2.delete-on-close-perms smb2.oplock smb2.lease smb2.lock smb2.sharemode smb2.durable-open smb2.durable-v2-open smb2.compound smb2.compound_find smb2.compound_async smb2.maxfid smb2.session smb2.timestamps smb2.streams smb2.dosmode smb2.notify smb2.notify-inotify smb2.ioctl smb2.credits smb2.replay"
SUITES="${DEFAULT_SUITES}"
TORTURE_OPTIONS=""
TORTURE_DIALECT=""
MOUNT_VERSIONS="2.1 3.0 3.0.2 3.1.1"
MOUNT_OPTIONS=""
PJD_DIRS="ftruncate mkdir open rename rmdir truncate unlink utimensat"
JOBS=4
TORTURE_TIMEOUT=600
RESULTS="$(pwd)/smb-results"
IMAGE="px-smb-interop:local"
NAME="px-smb-interop-$$"
KEEP=0

usage() { sed -n '2,53p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --url)             URL="${2%/}"; shift 2 ;;
    --network)         NETWORK="$2"; shift 2 ;;
    --smb-host)        SMB_HOST="$2"; shift 2 ;;
    --smb-port)        SMB_PORT="$2"; shift 2 ;;
    --parts)           PARTS="$2"; shift 2 ;;
    --label)           LABEL="$2"; shift 2 ;;
    --suites)          SUITES="$2"; shift 2 ;;
    --torture-options) TORTURE_OPTIONS="$2"; shift 2 ;;
    --torture-dialect) TORTURE_DIALECT="$2"; shift 2 ;;
    --mount-versions)  MOUNT_VERSIONS="$2"; shift 2 ;;
    --mount-options)   MOUNT_OPTIONS="$2"; shift 2 ;;
    --pjd-dirs)        PJD_DIRS="$2"; shift 2 ;;
    --jobs)            JOBS="$2"; shift 2 ;;
    --torture-timeout) TORTURE_TIMEOUT="$2"; shift 2 ;;
    --results)         RESULTS="$2"; shift 2 ;;
    --image)           IMAGE="$2"; shift 2 ;;
    --name)            NAME="$2"; shift 2 ;;
    --keep)            KEEP=1; shift ;;
    -h|--help)         usage ;;
    *) echo "unknown argument: $1"; usage ;;
  esac
done

for p in $(echo "${PARTS}" | tr ',' ' '); do
  case "${p}" in torture|mount|smbclient|python|pjdfstest|cross) ;; *) echo "unknown part: ${p}"; exit 2 ;; esac
done
if [ -z "${SMB_HOST}" ]; then
  SMB_HOST="$(echo "${URL}" | sed -E 's#^[a-z]+://##; s#[:/].*$##')"
fi

command -v docker >/dev/null 2>&1 || { echo "docker is not available"; exit 3; }
mkdir -p "${RESULTS}" || exit 2
RESULTS="$(cd "${RESULTS}" && pwd)"

docker build -q -t "${IMAGE}" "${HERE}" >/dev/null || { echo "image build failed"; exit 3; }

NET_ARGS="--add-host host.docker.internal:host-gateway"
[ -n "${NETWORK}" ] && NET_ARGS="--network ${NETWORK}"
# shellcheck disable=SC2086
docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --name "${NAME}" --privileged ${NET_ARGS} \
  -e PX_URL="${URL}" -e SMB_HOST="${SMB_HOST}" -e SMB_PORT="${SMB_PORT}" \
  -e PARTS="${PARTS}" -e LABEL="${LABEL}" -e TORTURE_SUITES="${SUITES}" \
  -e TORTURE_OPTIONS="${TORTURE_OPTIONS}" -e TORTURE_DIALECT="${TORTURE_DIALECT}" -e MOUNT_VERSIONS="${MOUNT_VERSIONS}" \
  -e MOUNT_OPTIONS="${MOUNT_OPTIONS}" -e PJD_DIRS="${PJD_DIRS}" -e PJD_JOBS="${JOBS}" \
  -e TORTURE_TIMEOUT="${TORTURE_TIMEOUT}" -e TORTURE_SUBTEST_TIMEOUT="$(( TORTURE_TIMEOUT / 3 ))" \
  -e KEEP="${KEEP}" \
  -v "${RESULTS}:/results" \
  "${IMAGE}"
rc=$?
echo "results: ${RESULTS}/summary.txt, results.tsv, unexpected.tsv, torture/, pjdfstest/"
exit ${rc}
