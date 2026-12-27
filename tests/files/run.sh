#!/bin/bash
#=============================================================================
# run.sh - runs an NFS or SMB harness of this directory from a clean checkout:
# builds the images, starts the PepperX nodes it needs, runs it, and removes
# the nodes with their data. Only Docker is needed.
#
# Usage:
#   run.sh HARNESS [--mode Durable|Memory|both] [--results DIR] [--keep]
#          [-- HARNESS ARGUMENTS]
#   run.sh all [--mode ...] [--results DIR]
#
# HARNESS is one of:
#   linux-nfs    Linux kernel NFS client: files, locks, S3, fio, git, a build,
#                and pjdfstest over the mount
#   pjdfstest    pjdfstest over the filesystem REST API
#   pynfs        pynfs, the NFSv4.0, 4.1, and 4.2 conformance suite
#   smb          smbtorture, mount.cifs, smbclient, Python smbprotocol
#   snapshots    .snapshot over NFS and previous versions over SMB, with the
#                kernel clients and smbclient
#   failover     two nodes; one is killed or paused under NFS and SMB clients
#   warden-nfs   Linux kernel NFS client through Warden
#   warden-smb   smbclient and mount.cifs through Warden
#
# Arguments:
#   --mode MODE    Default: both. failover needs two nodes, so it runs in
#                  Durable mode only; the Warden harnesses choose their own.
#   --results DIR  Default: ./files-results. Each run writes to a directory
#                  of its own in it, HARNESS-MODE.
#   --keep         Leave the nodes running, and say how to remove them.
#   --             What follows goes to the harness; see its run.sh.
#
# Names of containers, networks, and volumes start with the compose project,
# px-files-<pid> (PX_FILES_PROJECT sets another). No port is published. The
# images stay as a build cache: px-*:local.
# Exits 0 when every run did what is expected of it, 1 when one did not, 2 on
# bad arguments, 3 when docker or a node is unavailable.
#=============================================================================
set -u
HERE="$(cd "$(dirname "$0")" && pwd)"
ALL="linux-nfs pjdfstest pynfs smb snapshots failover warden-nfs warden-smb"
MODE="both"
RESULTS="$(pwd)/files-results"
KEEP=0
PROJECT="${PX_FILES_PROJECT:-px-files-$$}"

usage() { sed -n '3,38p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
[ $# -gt 0 ] || usage
HARNESS="$1"; shift
case " ${ALL} all " in *" ${HARNESS} "*) ;; *) [ "${HARNESS#-}" = "${HARNESS}" ] && echo "unknown harness: ${HARNESS}"; usage ;; esac
while [ $# -gt 0 ]; do
  case "$1" in
    --mode)    MODE="${2:-}"; shift 2 || usage ;;
    --results) RESULTS="${2:-}"; shift 2 || usage ;;
    --keep)    KEEP=1; shift ;;
    --)        shift; break ;;
    -h|--help) usage ;;
    *) echo "unknown argument: $1 (arguments of the harness go after --)"; usage ;;
  esac
done
case "${MODE}" in both) MODES="Durable Memory" ;; Durable|Memory) MODES="${MODE}" ;; *) echo "--mode is Durable, Memory, or both"; exit 2 ;; esac
[ "${HARNESS}" = "all" ] && [ $# -gt 0 ] && { echo "harness arguments need one harness, not all"; exit 2; }

docker info >/dev/null 2>&1 || { echo "docker is not available"; exit 3; }
mkdir -p "${RESULTS}" || exit 2
RESULTS="$(cd "${RESULTS}" && pwd)"

UP=""
compose() { docker compose -p "${PROJECT}" -f "${HERE}/compose.yaml" "$@"; }
down() {
  # The harness unmounts its clients when it is stopped. A mount whose node is gone would hang sync for all of Docker.
  docker stop --time 90 "${PROJECT}-harness" "${PROJECT}-warden-nfs" "${PROJECT}-warden-smb" >/dev/null 2>&1
  [ -n "${UP}" ] || return 0
  if [ "${KEEP}" -eq 1 ]; then
    echo "kept: docker compose -p ${PROJECT} -f ${HERE}/compose.yaml --profile ${UP} down -v"
  else
    compose --profile "${UP}" down -v --remove-orphans --timeout 5 >/dev/null 2>&1 || echo "WARNING: compose project ${PROJECT} was not removed"
  fi
  UP=""
}
trap down EXIT
trap 'exit 130' INT TERM

# up PROFILE SERVICE: a new node with an empty database.
up() {
  UP="$1"
  compose --profile "$1" up -d --build --wait --quiet-pull > "${RESULTS}/compose.log" 2>&1 && return 0
  echo "the node did not start:"; tail -20 "${RESULTS}/compose.log"
  compose --profile "$1" cp "$2:/app/logs/pepperx.log" - 2>/dev/null | tar xO 2>/dev/null | tail -20
  return 1
}

worst=0
note() { [ "$1" -gt "${worst}" ] && worst="$1"; return 0; }
summary=""
report() { summary="${summary}$(printf '  %-12s %-8s %s' "$1" "$2" "$3")
"; note "$4"; }

verdict() { case "$1" in 0) echo "as expected" ;; 1) echo "NOT as expected, see ${2}" ;; *) echo "did not run (exit $1), see ${2}" ;; esac; }

run_one() {
  local harness="$1"; shift
  local mode profile node net out rc
  case "${harness}" in
    warden-*)
      out="${RESULTS}/${harness}"
      echo "=== ${harness}"
      bash "${HERE}/${harness}/run.sh" --name "${PROJECT}-${harness}" --results "${out}" "$@"; rc=$?
      report "${harness}" "" "$(verdict ${rc} "${out}")" ${rc}
      return ;;
    failover)
      case " ${MODES} " in *" Memory "*) report failover Memory "SKIPPED: a Memory node keeps its state to itself, so there is no other node to move to" 0 ;; esac
      case " ${MODES} " in *" Durable "*) ;; *) return ;; esac
      out="${RESULTS}/failover-Durable"
      echo "=== failover (Durable)"
      if [ "${KEEP}" -eq 1 ]; then set -- --keep "$@"; fi
      bash "${HERE}/failover/run.sh" --project "${PROJECT}-failover" --results "${out}" "$@"; rc=$?
      report failover Durable "$(verdict ${rc} "${out}")" ${rc}
      return ;;
  esac
  for mode in ${MODES}; do
    if [ "${mode}" = "Memory" ]; then profile=memory; node=memory; else profile=durable; node=node; fi
    out="${RESULTS}/${harness}-${mode}"
    net="${PROJECT}_default"
    echo "=== ${harness} (${mode})"
    if ! up "${profile}" "${node}"; then report "${harness}" "${mode}" "did not run: the node did not start" 3; down; continue; fi
    case "${harness}" in
      linux-nfs) bash "${HERE}/linux-nfs/run.sh" --network "${net}" --host "${node}" --mode "${mode}" --label "${mode}" --name "${PROJECT}-harness" --results "${out}" "$@" ;;
      pjdfstest) bash "${HERE}/pjdfstest/run.sh" --network "${net}" --url "http://${node}:8000" --label "${mode}" --name "${PROJECT}-harness" --results "${out}" "$@" ;;
      pynfs)     bash "${HERE}/pynfs/run.sh" --network "${net}" --host "${node}" --mode "${mode}" --name "${PROJECT}-harness" --results "${out}" "$@" ;;
      smb)       bash "${HERE}/smb/run.sh" --network "${net}" --url "http://${node}:8000" --label "${mode}" --name "${PROJECT}-harness" --results "${out}" "$@" ;;
      snapshots) bash "${HERE}/snapshots/run.sh" --network "${net}" --host "${node}" --name "${PROJECT}-harness" --results "${out}" "$@" ;;
    esac
    rc=$?
    # The node's log stays in the container, which goes.
    compose --profile "${profile}" cp "${node}:/app/logs/pepperx.log" "${out}/node.log" >/dev/null 2>&1
    report "${harness}" "${mode}" "$(verdict ${rc} "${out}")" ${rc}
    if [ "${KEEP}" -eq 1 ] && [ "${MODES}" != "${mode}" ]; then echo "--keep keeps the last mode only"; compose --profile "${profile}" down -v --timeout 5 >/dev/null 2>&1; UP=""; fi
    [ "${KEEP}" -eq 1 ] || down
  done
}

if [ "${HARNESS}" = "all" ]; then
  for h in ${ALL}; do run_one "${h}"; done
else
  run_one "${HARNESS}" "$@"
fi
echo
echo "Runs:"
printf '%s' "${summary}"
[ "${worst}" -gt 3 ] && worst=1
exit "${worst}"
