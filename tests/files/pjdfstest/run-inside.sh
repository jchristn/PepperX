#!/bin/sh
# Runs inside the harness container. Creates a fresh PepperX container, runs the chosen pjdfstest directories with
# the working directory in the mount, and writes TAP logs and a summary to /results.
#
# Environment: PX_URL, PX_CONTAINER (made unique per run if empty), PJD_DIRS (space-separated test directories),
# PJD_JOBS (test files run at once), PJD_TIMEOUT (seconds per test file), PJD_LABEL (label for the summary).
set -u
PX_URL="${PX_URL:-http://host.docker.internal:8000}"
PJD_DIRS="${PJD_DIRS:-chmod chown ftruncate granular link mkdir mkfifo mknod open rename rmdir symlink truncate unlink utimensat}"
PJD_JOBS="${PJD_JOBS:-4}"
PJD_TIMEOUT="${PJD_TIMEOUT:-900}"
PJD_LABEL="${PJD_LABEL:-run}"
if [ -z "${PX_CONTAINER:-}" ]; then
  PX_CONTAINER="pjdfs-$(date +%s)-$$"
fi
export PX_URL PX_CONTAINER

mkdir -p /results/tap "${PX_MOUNT}"
code=$(curl -s -o /results/container.json -w '%{http_code}' -X PUT "${PX_URL}/v1.0/containers" \
  -H 'Content-Type: application/json' -d "{\"Name\":\"${PX_CONTAINER}\"}")
case "${code}" in
  200|201) ;;
  *) echo "cannot create container ${PX_CONTAINER} at ${PX_URL} (HTTP ${code})"; cat /results/container.json; exit 3 ;;
esac
echo "container ${PX_CONTAINER} at ${PX_URL}; directories: ${PJD_DIRS}; ${PJD_JOBS} at once"

export PATH="/opt/pxshim/bin:${PATH}"
cd "${PX_MOUNT}" || exit 3

list=/results/files.txt
: > "${list}"
for d in ${PJD_DIRS}; do
  for t in /opt/pjdfstest/tests/${d}/*.t; do
    [ -f "${t}" ] && echo "${t}" >> "${list}"
  done
done

# Each test file runs on its own; its TAP output goes to /results/tap/<dir>_<file>.tap
export PJD_TIMEOUT
xargs -P "${PJD_JOBS}" -I{} sh -c '
  t="{}"; d=$(basename "$(dirname "$t")"); out="/results/tap/${d}_$(basename "$t" .t).tap"
  start=$(date +%s); timeout "${PJD_TIMEOUT}" sh "$t" > "$out" 2>/dev/null; rc=$?
  echo "# exit $rc seconds $(( $(date +%s) - start ))" >> "$out"; echo "done $d/$(basename "$t")"' < "${list}"

python3 /opt/pxshim/summarize.py /results "${PJD_LABEL}" "${PX_CONTAINER}"
