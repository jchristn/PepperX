#!/bin/bash
# pjdfstest part: the classic pjdfstest suite (same pinned commit as tests/files/pjdfstest) run as root in a folder on
# the Linux kernel SMB mount. Only the directories that apply to SMB without POSIX extensions run by default: chmod,
# chown, granular, link, mkfifo, mknod, and symlink need POSIX modes, owners, ACLs, hard links, special files, or
# symlinks, which PepperX's SMB listener does not offer. TAP logs go to ${OUT}/pjdfstest/tap.
#
# Environment: OUT, SMB_HOST, SMB_PORT, SMB_SHARE, SMB_CREDFILE, PJD_DIRS, PJD_JOBS, PJD_TIMEOUT, PJD_VERSION.
set -u
. /opt/pxsmb/common.sh
PJD_DIRS="${PJD_DIRS:-ftruncate mkdir open rename rmdir truncate unlink utimensat}"
PJD_JOBS="${PJD_JOBS:-4}"
PJD_TIMEOUT="${PJD_TIMEOUT:-600}"
vers="${PJD_VERSION:-3.1.1}"
R="${OUT}/pjdfstest"
rm -rf "${R}"; mkdir -p "${R}/tap"
M=/mnt/px-pjd
mkdir -p "${M}"
# actimeo=0 and closetimeo=0: pjdfstest checks attributes right after each change.
opts="credentials=${SMB_CREDFILE},port=${SMB_PORT},vers=${vers},sec=ntlmssp,actimeo=0,closetimeo=0"
[ -n "${MOUNT_OPTIONS:-}" ] && opts="${opts},${MOUNT_OPTIONS}"
if ! mount -t cifs "//${SMB_HOST}/${SMB_SHARE}" "${M}" -o "${opts}"; then
  echo "pjdfstest: mount failed" > "${R}/error.txt"
  exit 0
fi
W="${M}/pjd-$$"
mkdir -p "${W}"
cd "${W}" || exit 0

list="${R}/files.txt"
: > "${list}"
for d in ${PJD_DIRS}; do
  for t in /opt/pjdfstest/tests/${d}/*.t; do
    [ -f "${t}" ] && echo "${t}" >> "${list}"
  done
done
echo "pjdfstest: $(wc -l < "${list}") files from ${PJD_DIRS} in ${W}"
export PJD_TIMEOUT R
# Each file runs in its own folder so parallel files do not see each other's names.
xargs -P "${PJD_JOBS}" -I{} bash -c '
  t="{}"; d=$(basename "$(dirname "$t")"); f=$(basename "$t" .t); out="${R}/tap/${d}_${f}.tap"
  mkdir -p "${d}_${f}" && cd "${d}_${f}" || exit 0
  start=$(date +%s); timeout "${PJD_TIMEOUT}" sh "$t" > "$out" 2>/dev/null; rc=$?
  echo "# exit $rc seconds $(( $(date +%s) - start ))" >> "$out"; echo "done $d/$f"' < "${list}"
cd /
rm -rf "${W}" 2>/dev/null
umount "${M}"
exit 0
