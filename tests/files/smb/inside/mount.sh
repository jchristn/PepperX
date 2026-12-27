#!/bin/bash
# mount part: mounts the share with the Linux kernel client (mount.cifs) once per dialect and checks file operations:
# copy a tree in, compare checksums after a remount, rename files and folders, edit files in place (append, overwrite
# the middle, truncate, extend), set times, write and read a large file, delete. Then a case-insensitive container
# check and a case-sensitive one. Credentials come from a credentials file, never the command line.
#
# Environment: OUT, PX_URL, SMB_HOST, SMB_PORT, SMB_SHARE, SMB_CREDFILE, MOUNT_VERSIONS, MOUNT_OPTIONS (extra options),
# SMB_SHARE_SENSITIVE (a share on a case-sensitive container; empty skips that check).
set -u
. /opt/pxsmb/common.sh
RESULTS_FILE="${OUT}/mount-results.tsv"
: > "${RESULTS_FILE}"
MOUNT_VERSIONS="${MOUNT_VERSIONS:-2.0 2.1 3.0 3.0.2 3.1.1}"
SRC=/tmp/px-src

# A tree with empty, small, odd-sized, and multi-megabyte files, nested folders, and names with spaces and non-ASCII.
make_tree() {
  rm -rf "${SRC}"; mkdir -p "${SRC}/sub1/deeper/deepest" "${SRC}/sub 2" "${SRC}/ünïcödé"
  : > "${SRC}/empty.txt"
  printf 'x' > "${SRC}/one.txt"
  head -c 4095 /dev/urandom > "${SRC}/sub1/odd.bin"
  head -c 65536 /dev/urandom > "${SRC}/sub1/deeper/64k.bin"
  head -c 1048699 /dev/urandom > "${SRC}/sub1/deeper/deepest/1m.bin"
  head -c 5242880 /dev/urandom > "${SRC}/sub 2/five mib.bin"
  printf 'hello from px\n' > "${SRC}/ünïcödé/naïve.txt"
  seq 1 20000 > "${SRC}/edit.txt"
  for i in $(seq 1 40); do printf 'file %d\n' "$i" > "${SRC}/sub1/many-$i.txt"; done
}

tree_sums() { (cd "$1" && find . -type f -print0 | sort -z | xargs -0 sha256sum); }
tree_dirs() { (cd "$1" && find . -type d | sort); }

same_tree() {
  local a b
  a="$(tree_sums "$1")"; b="$(tree_sums "$2")"
  if [ "$a" != "$b" ]; then
    diff <(printf '%s\n' "$a") <(printf '%s\n' "$b") | head -n 6
    return 1
  fi
  a="$(tree_dirs "$1")"; b="$(tree_dirs "$2")"
  [ "$a" = "$b" ] || { diff <(printf '%s\n' "$a") <(printf '%s\n' "$b") | head -n 6; return 1; }
}

do_mount() {
  local vers="$1" share="$2" mnt="$3"
  local opts="credentials=${SMB_CREDFILE},port=${SMB_PORT},vers=${vers},sec=ntlmssp,uid=0,gid=0,file_mode=0644,dir_mode=0755"
  [ -n "${MOUNT_OPTIONS:-}" ] && opts="${opts},${MOUNT_OPTIONS}"
  mkdir -p "${mnt}"
  mount -t cifs "//${SMB_HOST}/${share}" "${mnt}" -o "${opts}"
}

remount() {
  umount "$3" 2>/dev/null
  do_mount "$1" "$2" "$3"
}

overwrite_middle() { dd if="$2" of="$1" bs=1 seek="$3" conv=notrunc status=none; }

for vers in ${MOUNT_VERSIONS}; do
  P="mount.${vers}"
  M="/mnt/px-${vers}"
  echo "mount: vers=${vers}"
  if ! check "${P}.mount" do_mount "${vers}" "${SMB_SHARE}" "${M}"; then
    continue
  fi
  W="${M}/v${vers}-$$"
  make_tree
  check "${P}.mkdir-work" mkdir "${W}"
  check "${P}.copy-tree-in" cp -r "${SRC}" "${W}/tree"
  check "${P}.sync" sync
  check "${P}.compare-before-remount" same_tree "${SRC}" "${W}/tree"
  remount "${vers}" "${SMB_SHARE}" "${M}"
  check "${P}.compare-after-remount" same_tree "${SRC}" "${W}/tree"

  # Rename files and folders, on the mount and in the local copy.
  check "${P}.rename-file" mv "${W}/tree/one.txt" "${W}/tree/one-renamed.txt" && mv "${SRC}/one.txt" "${SRC}/one-renamed.txt"
  check "${P}.rename-folder" mv "${W}/tree/sub1" "${W}/tree/sub1-renamed" && mv "${SRC}/sub1" "${SRC}/sub1-renamed"
  check "${P}.rename-across-folders" mv "${W}/tree/sub 2/five mib.bin" "${W}/tree/ünïcödé/moved.bin" && mv "${SRC}/sub 2/five mib.bin" "${SRC}/ünïcödé/moved.bin"
  printf 'target\n' > "${SRC}/target.txt"; cp "${SRC}/target.txt" "${W}/tree/target.txt"
  check "${P}.rename-replace-existing" mv -f "${W}/tree/ünïcödé/naïve.txt" "${W}/tree/target.txt" && mv -f "${SRC}/ünïcödé/naïve.txt" "${SRC}/target.txt"
  # GNU mv refuses a rename between two names of one file, so the case-only rename calls rename(2) directly.
  check "${P}.rename-case-only" sh -c "python3 -c 'import os, sys; os.rename(sys.argv[1], sys.argv[2])' '${W}/tree/empty.txt' '${W}/tree/EMPTY.txt' && ls '${W}/tree' | grep -qx EMPTY.txt" && mv "${SRC}/empty.txt" "${SRC}/EMPTY.txt"

  # Edit in place: append, overwrite the middle, truncate, extend.
  head -c 100 /dev/urandom > /tmp/px-patch
  check "${P}.append" sh -c "printf 'appended line\n' >> '${W}/tree/edit.txt'" && printf 'appended line\n' >> "${SRC}/edit.txt"
  check "${P}.overwrite-middle" overwrite_middle "${W}/tree/edit.txt" /tmp/px-patch 5000 && overwrite_middle "${SRC}/edit.txt" /tmp/px-patch 5000
  check "${P}.overwrite-middle-large" overwrite_middle "${W}/tree/ünïcödé/moved.bin" /tmp/px-patch 3000000 && overwrite_middle "${SRC}/ünïcödé/moved.bin" /tmp/px-patch 3000000
  check "${P}.truncate-down" truncate -s 3000 "${W}/tree/sub1-renamed/odd.bin" && truncate -s 3000 "${SRC}/sub1-renamed/odd.bin"
  check "${P}.truncate-extend" truncate -s 9000 "${W}/tree/sub1-renamed/odd.bin" && truncate -s 9000 "${SRC}/sub1-renamed/odd.bin"
  check "${P}.compare-after-edits" same_tree "${SRC}" "${W}/tree"
  remount "${vers}" "${SMB_SHARE}" "${M}"
  check "${P}.compare-edits-after-remount" same_tree "${SRC}" "${W}/tree"

  # Times: last write and last access can be set. The access time is later than the write time because the Linux
  # client shows the write time for an access time older than it.
  check "${P}.set-mtime" touch -m -d '2021-03-04 05:06:07' "${W}/tree/edit.txt"
  check "${P}.set-atime" touch -a -d '2022-01-02 03:04:05' "${W}/tree/edit.txt"
  remount "${vers}" "${SMB_SHARE}" "${M}"
  check "${P}.mtime-kept" test "$(stat -c %Y "${W}/tree/edit.txt")" = "$(date -d '2021-03-04 05:06:07' +%s)"
  check "${P}.atime-kept" test "$(stat -c %X "${W}/tree/edit.txt")" = "$(date -d '2022-01-02 03:04:05' +%s)"

  # A 16 MiB file written with dd and read back.
  head -c 16777216 /dev/urandom > /tmp/px-large
  check "${P}.large-write" dd if=/tmp/px-large of="${W}/large.bin" bs=1M conv=fsync status=none
  remount "${vers}" "${SMB_SHARE}" "${M}"
  check "${P}.large-read" test "$(sha_of /tmp/px-large)" = "$(sha_of "${W}/large.bin")"

  # Folder listing size and a non-empty rmdir.
  check "${P}.list-many" test "$(ls "${W}/tree/sub1-renamed" | grep -c '^many-')" = 40
  expect_fail "${P}.rmdir-not-empty" rmdir "${W}/tree/sub1-renamed"

  # Delete everything and confirm after a remount.
  check "${P}.delete-file" rm "${W}/large.bin"
  check "${P}.delete-tree" rm -rf "${W}/tree"
  check "${P}.rmdir-work" rmdir "${W}"
  remount "${vers}" "${SMB_SHARE}" "${M}"
  check "${P}.deleted-after-remount" test ! -e "${W}"
  umount "${M}" 2>/dev/null
done

# Case-insensitive container: the share's container was created with NameCase Insensitive.
P="mount.case-insensitive"
M=/mnt/px-ci
vers="$(echo "${MOUNT_VERSIONS}" | awk '{print $NF}')"
if check "${P}.mount" do_mount "${vers}" "${SMB_SHARE}" "${M}"; then
  D="${M}/ci-$$"
  mkdir -p "${D}"
  printf 'case\n' > "${D}/CaseFile.txt"
  check "${P}.open-other-case" grep -q case "${D}/casefile.txt"
  check "${P}.stat-other-case" stat "${D}/CASEFILE.TXT"
  check "${P}.listing-keeps-case" sh -c "ls '${D}' | grep -qx CaseFile.txt"
  expect_fail "${P}.exclusive-create-other-case" python3 -c "import os; os.open('${D}/casefile.TXT', os.O_CREAT | os.O_EXCL | os.O_WRONLY)"
  mkdir "${D}/SubDir"
  check "${P}.folder-other-case" sh -c "printf 'in\n' > '${D}/subdir/inner.txt' && test -f '${D}/SUBDIR/INNER.TXT'"
  check "${P}.rename-case-only" sh -c "python3 -c 'import os,sys; os.rename(sys.argv[1], sys.argv[2])' '${D}/CaseFile.txt' '${D}/casefile.txt' && ls '${D}' | grep -qx casefile.txt"
  check "${P}.delete-other-case" sh -c "rm '${D}/CASEFILE.txt' && ! ls '${D}' | grep -qi '^casefile.txt\$'"
  rm -rf "${D}"
  umount "${M}"
fi

# Case-sensitive container: two names that differ only in case are two files.
if [ -n "${SMB_SHARE_SENSITIVE:-}" ]; then
  P="mount.case-sensitive"
  M=/mnt/px-cs
  if check "${P}.mount" do_mount "${vers}" "${SMB_SHARE_SENSITIVE}" "${M}"; then
    D="${M}/cs-$$"
    mkdir -p "${D}"
    printf 'lower\n' > "${D}/name.txt"
    printf 'upper\n' > "${D}/NAME.txt"
    check "${P}.two-files" test "$(ls "${D}" | wc -l)" = 2
    check "${P}.contents-distinct" sh -c "grep -q lower '${D}/name.txt' && grep -q upper '${D}/NAME.txt'"
    rm -rf "${D}"
    umount "${M}"
  fi
fi
exit 0
