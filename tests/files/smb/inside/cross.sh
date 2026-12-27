#!/bin/bash
# cross part: one container through two protocols. A file written over the SMB mount is readable through the REST
# object API (GET /v1.0/containers/{c}/object?key=...) after close and fsync, and an object written over REST is
# readable on the mount, including after REST overwrites and deletes it.
#
# Environment: OUT, PX_URL, PX_CONTAINER, SMB_HOST, SMB_PORT, SMB_SHARE, SMB_CREDFILE, CROSS_VERSION.
set -u
. /opt/pxsmb/common.sh
RESULTS_FILE="${OUT}/cross-results.tsv"
: > "${RESULTS_FILE}"
vers="${CROSS_VERSION:-3.1.1}"
M=/mnt/px-cross
P="cross"
mkdir -p "${M}"
# actimeo=0 so the client asks the server for attributes each time (a REST change is visible at once). closetimeo=0
# turns off the Linux client's deferred close: by default the client keeps a closed file's handle for up to a second
# and sends the SMB CLOSE later, and PepperX makes written data visible to other protocols at SMB CLOSE or FLUSH.
# The deferred case is checked separately below.
opts="credentials=${SMB_CREDFILE},port=${SMB_PORT},vers=${vers},sec=ntlmssp,actimeo=0,closetimeo=0"
[ -n "${MOUNT_OPTIONS:-}" ] && opts="${opts},${MOUNT_OPTIONS}"
if ! check "${P}.mount" mount -t cifs "//${SMB_HOST}/${SMB_SHARE}" "${M}" -o "${opts}"; then
  exit 0
fi
D="cross-$$"
mkdir -p "${M}/${D}/sub"

# rest_get KEY FILE  writes the object's bytes to FILE; fails unless HTTP 200.
rest_get() {
  local code
  code="$(curl -s -o "$2" -w '%{http_code}' -G "${PX_URL}/v1.0/containers/${PX_CONTAINER}/object" --data-urlencode "key=$1")"
  [ "${code}" = "200" ] || { echo "HTTP ${code}"; return 1; }
}
urlkey() { python3 -c 'import sys, urllib.parse; print(urllib.parse.quote(sys.argv[1], safe=""))' "$1"; }
rest_put() {
  local code
  code="$(curl -s -o /dev/null -w '%{http_code}' -X PUT "${PX_URL}/v1.0/containers/${PX_CONTAINER}/object?key=$(urlkey "$1")" --data-binary "@$2")"
  case "${code}" in 200|201) ;; *) echo "HTTP ${code}"; return 1 ;; esac
}
rest_delete() {
  local code
  code="$(curl -s -o /dev/null -w '%{http_code}' -X DELETE -G "${PX_URL}/v1.0/containers/${PX_CONTAINER}/object" --data-urlencode "key=$1")"
  case "${code}" in 200|204) ;; *) echo "HTTP ${code}"; return 1 ;; esac
}
# rest_same KEY EXPECTED_FILE  REST returns exactly the expected bytes for KEY.
rest_same() { rest_get "$1" /tmp/px-rest.out && same "$2" /tmp/px-rest.out; }
same() { test "$(sha_of "$1")" = "$(sha_of "$2")" || { echo "checksums differ"; return 1; }; }

# SMB to REST: small, odd-sized, and 8 MiB files, in the root of the work folder and in a subfolder.
printf 'written over smb\n' > /tmp/px-a
head -c 123457 /dev/urandom > /tmp/px-b
head -c 8388608 /dev/urandom > /tmp/px-c
check "${P}.smb-write-small" sh -c "cat /tmp/px-a > '${M}/${D}/a.txt'"
check "${P}.smb-write-odd-fsync" dd if=/tmp/px-b of="${M}/${D}/sub/b.bin" bs=65536 conv=fsync status=none
check "${P}.smb-write-large-fsync" dd if=/tmp/px-c of="${M}/${D}/sub/c.bin" bs=1M conv=fsync status=none
check "${P}.rest-reads-small" rest_same "${D}/a.txt" /tmp/px-a
check "${P}.rest-reads-odd" rest_same "${D}/sub/b.bin" /tmp/px-b
check "${P}.rest-reads-large" rest_same "${D}/sub/c.bin" /tmp/px-c

# An in-place edit over SMB (overwrite the middle) is what REST reads next.
head -c 4096 /dev/urandom > /tmp/px-patch
cp /tmp/px-b /tmp/px-b2; dd if=/tmp/px-patch of=/tmp/px-b2 bs=1 seek=50000 conv=notrunc status=none
check "${P}.smb-edit-middle" dd if=/tmp/px-patch of="${M}/${D}/sub/b.bin" bs=1 seek=50000 conv=notrunc,fsync status=none
check "${P}.rest-reads-edit" rest_same "${D}/sub/b.bin" /tmp/px-b2

# A rename over SMB moves the object key.
check "${P}.smb-rename" mv "${M}/${D}/a.txt" "${M}/${D}/sub/a-moved.txt"
check "${P}.rest-reads-renamed" rest_same "${D}/sub/a-moved.txt" /tmp/px-a
expect_fail "${P}.rest-old-key-gone" rest_get "${D}/a.txt" /tmp/px-gone

# REST to SMB: an object PUT over REST is readable on the mount, then overwritten, then deleted.
printf 'written over rest\n' > /tmp/px-r1
head -c 300001 /dev/urandom > /tmp/px-r2
check "${P}.rest-put" rest_put "${D}/from-rest.txt" /tmp/px-r1
check "${P}.rest-put-in-folder" rest_put "${D}/sub/from-rest.bin" /tmp/px-r2
check "${P}.smb-reads-rest-put" same /tmp/px-r1 "${M}/${D}/from-rest.txt"
check "${P}.smb-reads-rest-put-in-folder" same /tmp/px-r2 "${M}/${D}/sub/from-rest.bin"
check "${P}.smb-lists-rest-put" sh -c "ls '${M}/${D}' | grep -qx from-rest.txt"
head -c 777 /dev/urandom > /tmp/px-r3
check "${P}.rest-overwrite" rest_put "${D}/from-rest.txt" /tmp/px-r3
check "${P}.smb-reads-rest-overwrite" same /tmp/px-r3 "${M}/${D}/from-rest.txt"
check "${P}.rest-delete" rest_delete "${D}/from-rest.txt"
check "${P}.smb-sees-rest-delete" sh -c "! ls '${M}/${D}' | grep -qx from-rest.txt"
# REST creates the folders a new key needs; SMB sees them.
check "${P}.rest-put-new-folder" rest_put "${D}/made/by/rest.txt" /tmp/px-r1
check "${P}.smb-reads-new-folder" same /tmp/px-r1 "${M}/${D}/made/by/rest.txt"

# Default mount options (deferred close): the data reaches REST once the client sends the deferred CLOSE.
poll_rest() {
  local i
  for i in $(seq 1 50); do
    if rest_get "$1" /tmp/px-poll.out >/dev/null 2>&1 && same "$2" /tmp/px-poll.out >/dev/null 2>&1; then
      echo "visible after about $((i * 100)) ms"; return 0
    fi
    sleep 0.1
  done
  echo "not visible after 5 s"; return 1
}
M2=/mnt/px-cross-default
mkdir -p "${M2}"
if check "${P}.mount-default-options" mount -t cifs "//${SMB_HOST}/${SMB_SHARE}" "${M2}" -o "credentials=${SMB_CREDFILE},port=${SMB_PORT},vers=${vers},sec=ntlmssp${MOUNT_OPTIONS:+,${MOUNT_OPTIONS}}"; then
  check "${P}.smb-write-deferred-close" sh -c "cat /tmp/px-b > '${M2}/${D}/deferred.bin'"
  out="$(poll_rest "${D}/deferred.bin" /tmp/px-b)"; rc=$?
  if [ ${rc} -eq 0 ]; then record "${P}.rest-reads-after-deferred-close" success "${out}"; else record "${P}.rest-reads-after-deferred-close" failure "${out}"; fi
  umount "${M2}"
fi

# A client that caches: the kernel keeps a file's data and a folder's listing for as long as it holds a lease, so what changes over
# REST is seen at once only because the server breaks the lease. actimeo=60 keeps it from asking again by itself.
M3=/mnt/px-cross-cached
mkdir -p "${M3}"
if check "${P}.mount-cached" mount -t cifs "//${SMB_HOST}/${SMB_SHARE}" "${M3}" -o "credentials=${SMB_CREDFILE},port=${SMB_PORT},vers=${vers},sec=ntlmssp,cache=strict,actimeo=60${MOUNT_OPTIONS:+,${MOUNT_OPTIONS}}"; then
  printf 'version one\n' > /tmp/px-v1; printf 'version two\n' > /tmp/px-v2
  check "${P}.cached-rest-put" rest_put "${D}/lease/held.txt" /tmp/px-v1
  exec 7< "${M3}/${D}/lease/held.txt"
  check "${P}.cached-first-read" same /tmp/px-v1 "${M3}/${D}/lease/held.txt"
  check "${P}.cached-rest-overwrite" rest_put "${D}/lease/held.txt" /tmp/px-v2
  check "${P}.cached-read-after-rest-overwrite" same /tmp/px-v2 "${M3}/${D}/lease/held.txt"
  exec 7<&-
  ls "${M3}/${D}/lease" >/dev/null; ls "${M3}/${D}/lease" >/dev/null
  cat /proc/fs/cifs/open_dirs > "${OUT}/cached-dirs.txt" 2>&1
  check "${P}.cached-rest-put-in-listed-folder" rest_put "${D}/lease/new.txt" /tmp/px-v1
  check "${P}.cached-listing-after-rest-put" sh -c "ls '${M3}/${D}/lease' | grep -qx new.txt"
  check "${P}.cached-rest-delete" rest_delete "${D}/lease/new.txt"
  check "${P}.cached-listing-after-rest-delete" sh -c "! ls '${M3}/${D}/lease' | grep -qx new.txt"
  umount "${M3}"
fi

check "${P}.cleanup" rm -rf "${M}/${D}"
umount "${M}"
exit 0
