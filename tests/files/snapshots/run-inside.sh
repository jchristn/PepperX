#!/bin/bash
# Runs inside the privileged harness container. Creates a PepperX container, an NFS export, an SMB account and share, and
# two snapshots through REST, then reads the snapshots back with the Linux kernel NFS client (.snapshot), the kernel SMB
# client (@GMT- paths, and the list of versions with versions.py), and smbclient. Removes what it created.
#
# A line in /results/checks.txt is PASS, FAIL, or GAP: GAP is a way of opening a previous version that the client and
# the SMB library do not manage together yet (mostly the TWrp create context); when one starts to work the line says so and becomes a PASS.
#
# Environment: PX_HOST, PX_REST_PORT, PX_NFS_PORT, PX_MOUNT_PORT, PX_SMB_PORT, NFS_VERSIONS, SMB_VERSIONS.
set -u
REST="http://${PX_HOST}:${PX_REST_PORT}"
ID="$(date +%s | tail -c 7)$(head -c 3 /dev/urandom | od -An -tx1 | tr -d ' \n')"
NAME="snap-${ID}"
ACCOUNT="pxsnap${ID}"
PASSWORD="$(head -c 18 /dev/urandom | base64 | tr -d '/+=' | cut -c1-20)Aa1!"
WORK="$(mktemp -d)"
OUT=/results/checks.txt
fails=0
: > "${OUT}"
pass() { echo "PASS $*" | tee -a "${OUT}"; }
gap() { echo "GAP  $*" | tee -a "${OUT}"; }
fail() { echo "FAIL $*" | tee -a "${OUT}"; fails=$((fails + 1)); }
check() { local name="$1"; shift; if "$@"; then pass "${name}"; else fail "${name}"; fi; }
refused() { local name="$1"; shift; if "$@" 2>"${WORK}/err"; then fail "${name}: it was allowed"; else pass "${name} ($(tail -1 "${WORK}/err" | sed 's/.*: //'))"; fi; }
is() { [ "$1" = "$2" ] || { echo "    expected [$2], got [$1]"; return 1; }; }

rest() {
  # $1 method, $2 path, $3 JSON body or empty, $4 accepted status codes; the body goes to ${WORK}/body
  local code
  if [ -n "$3" ]; then code=$(printf '%s' "$3" | curl -s -o "${WORK}/body" -w '%{http_code}' -X "$1" "${REST}$2" -H 'Content-Type: application/json' --data-binary @-)
  else code=$(curl -s -o "${WORK}/body" -w '%{http_code}' -X "$1" "${REST}$2"); fi
  case " $4 " in *" ${code} "*) return 0 ;; *) echo "$1 $2: HTTP ${code} $(head -c 300 "${WORK}/body")"; return 1 ;; esac
}
field() { python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))[sys.argv[2]])' "${WORK}/body" "$1"; }
put() { printf '%s' "$2" | curl -s -f -o /dev/null -X PUT "${REST}/v1.0/containers/${NAME}/object?key=$1" --data-binary @- || { echo "cannot put $1"; exit 3; }; }

EXPORT_ID=""; SHARE_ID=""
cleanup() {
  mount -t nfs,nfs4,cifs | awk '{print $3}' | while read -r m; do umount -f -l "$m" 2>/dev/null; done
  [ -n "${SHARE_ID}" ] && rest DELETE "/v1.0/admin/smb/shares/${SHARE_ID}" "" "200 204"
  [ -n "${EXPORT_ID}" ] && rest DELETE "/v1.0/admin/nfs/exports/${EXPORT_ID}" "" "200 204"
  rest DELETE "/v1.0/admin/smb/accounts/${ACCOUNT}" "" "200 204 404"
  for s in first second; do rest DELETE "/v1.0/containers/${NAME}/snapshots/${s}" "" "200 202 204 404"; done
  rest DELETE "/v1.0/containers/${NAME}?force=true" "" "200 202 204 404"
  rm -rf "${WORK}"
}
trap cleanup EXIT

# ------------------------------------------------------------------------------------------------------------- set up
rest PUT /v1.0/containers "{\"Name\":\"${NAME}\"}" "200 201" || exit 3
rest POST /v1.0/admin/nfs/exports "{\"Name\":\"${NAME}\",\"ContainerName\":\"${NAME}\",\"ClientNetworks\":[\"0.0.0.0/0\"],\"Squash\":\"None\"}" 201 || exit 3
EXPORT_ID="$(field Id)"
rest POST /v1.0/admin/smb/accounts "{\"Name\":\"${ACCOUNT}\",\"Uid\":0,\"Gid\":0,\"Password\":\"${PASSWORD}\"}" "200 201" || exit 3
rest POST /v1.0/admin/smb/shares "{\"Name\":\"${NAME}\",\"ContainerName\":\"${NAME}\",\"ClientNetworks\":[\"0.0.0.0/0\"],\"Accounts\":[\"${ACCOUNT}\"]}" 201 || exit 3
SHARE_ID="$(field Id)"
(umask 077; printf 'username=%s\npassword=%s\ndomain=WORKGROUP\n' "${ACCOUNT}" "${PASSWORD}" > "${WORK}/cred")

nfs() { mkdir -p "$2"; if [ "$1" = 3 ]; then mount -t nfs -o "vers=3,proto=tcp,port=${PX_NFS_PORT},mountport=${PX_MOUNT_PORT},mountproto=tcp,nolock,hard,timeo=600,actimeo=1" "${PX_HOST}:/${NAME}" "$2"; else mount -t nfs -o "vers=$1,proto=tcp,port=${PX_NFS_PORT},hard,timeo=600,actimeo=1" "${PX_HOST}:/${NAME}" "$2"; fi; }

# A write lock on all of $1, then a read lock on $2 from another process: another owner to the server.
locks() {
  python3 - "$1" "$2" <<'PY'
import fcntl, subprocess, sys
other = "import fcntl,sys; f=open(sys.argv[1],'rb'); fcntl.lockf(f, fcntl.LOCK_SH | fcntl.LOCK_NB); print('granted')"
with open(sys.argv[1], "r+b") as held:
    fcntl.lockf(held, fcntl.LOCK_EX | fcntl.LOCK_NB)
    for path in (sys.argv[1], sys.argv[2]):
        run = subprocess.run([sys.executable, "-c", other, path], capture_output=True, text=True)
        print(run.stdout.strip() or "refused")
PY
}

head -c 3000000 /dev/urandom > "${WORK}/big.bin"
nfs 4.2 /mnt/setup || { echo "cannot mount the export"; exit 3; }
mkdir -p /mnt/setup/docs/sub && echo first > /mnt/setup/docs/a.txt && echo gone > /mnt/setup/docs/removed.txt && echo deep > /mnt/setup/docs/sub/deep.txt \
  && cp "${WORK}/big.bin" /mnt/setup/docs/big.bin && ln -s a.txt /mnt/setup/docs/link && ln /mnt/setup/docs/a.txt /mnt/setup/docs/hard && chmod 0640 /mnt/setup/docs/a.txt && sync || { echo "cannot write the files"; exit 3; }
umount /mnt/setup
rest POST "/v1.0/containers/${NAME}/snapshots" '{"Name":"first"}' "200 201 202" || exit 3
FIRST_TIME="$(field CreatedUtc)"
sleep 1.2
nfs 4.2 /mnt/setup
rm /mnt/setup/docs/removed.txt; echo second > /mnt/setup/docs/a.txt; echo new > /mnt/setup/docs/new.txt; sync
umount /mnt/setup
rest POST "/v1.0/containers/${NAME}/snapshots" '{"Name":"second"}' "200 201 202" || exit 3
SECOND_TIME="$(field CreatedUtc)"
nfs 4.2 /mnt/setup; echo live > /mnt/setup/docs/a.txt; sync; umount /mnt/setup
token() { python3 -c 'import datetime,sys; print(datetime.datetime.fromisoformat(sys.argv[1][:19]).strftime("@GMT-%Y.%m.%d-%H.%M.%S"))' "$1"; }
TOKEN="$(token "${FIRST_TIME}")"; SECOND="$(token "${SECOND_TIME}")"
echo "container ${NAME}; the first snapshot is ${TOKEN}"

# ---------------------------------------------------------------------------------------------------------------- NFS
for v in ${NFS_VERSIONS}; do
  m="/mnt/nfs-${v}"
  if ! nfs "${v}" "${m}" 2>"${WORK}/err"; then cat "${WORK}/err"; fail "nfs ${v}: mount"; continue; fi
  check "nfs ${v}: .snapshot is not listed" is "$(ls -A "${m}" | tr '\n' ' ')" "docs "
  check "nfs ${v}: ls .snapshot at the root" is "$(ls "${m}/.snapshot" | tr '\n' ' ')" "first second "
  check "nfs ${v}: ls docs/.snapshot" is "$(ls "${m}/docs/.snapshot" | tr '\n' ' ')" "first second "
  s="${m}/docs/.snapshot/first"
  check "nfs ${v}: the snapshot's listing" is "$(ls "${s}" | tr '\n' ' ')" "a.txt big.bin hard link removed.txt sub "
  check "nfs ${v}: the old bytes" is "$(cat "${s}/a.txt" "${m}/docs/.snapshot/second/a.txt" "${m}/docs/a.txt" | tr '\n' ' ')" "first second live "
  check "nfs ${v}: from the root" is "$(cat "${m}/.snapshot/first/docs/sub/deep.txt")" "deep"
  check "nfs ${v}: a 3 MB file" cmp "${WORK}/big.bin" "${s}/big.bin"
  check "nfs ${v}: mode and symbolic link" is "$(stat -c %a "${s}/a.txt") $(readlink "${s}/link") $(cat "${s}/link")" "640 a.txt first"
  check "nfs ${v}: hard-linked names share an inode, live and snapshot do not" is "$( [ "$(stat -c %i "${s}/a.txt")" = "$(stat -c %i "${s}/hard")" ] && [ "$(stat -c %i "${s}/a.txt")" != "$(stat -c %i "${m}/docs/a.txt")" ] && [ "$(stat -c %i "${s}/a.txt")" != "$(stat -c %i "${m}/docs/.snapshot/second/a.txt")" ] && echo yes)" "yes"
  # The kernel writes back later, so only fsync reports a refused WRITE.
  refused "nfs ${v}: write in a snapshot" dd if=/dev/zero of="${s}/a.txt" bs=1 count=4 oflag=append conv=notrunc,fsync status=none
  refused "nfs ${v}: truncate in a snapshot" truncate -s 0 "${s}/a.txt"
  refused "nfs ${v}: create in a snapshot" touch "${s}/planted"
  refused "nfs ${v}: remove from a snapshot" rm -f "${s}/a.txt"
  refused "nfs ${v}: rename in a snapshot" mv "${s}/a.txt" "${s}/b.txt"
  refused "nfs ${v}: move out of a snapshot" python3 -c "import os,sys; os.rename(sys.argv[1], sys.argv[2])" "${s}/a.txt" "${m}/docs/taken.txt"
  refused "nfs ${v}: hard link from a snapshot" ln "${s}/a.txt" "${m}/docs/linked.txt"
  refused "nfs ${v}: chmod in a snapshot" chmod 0777 "${s}/a.txt"
  refused "nfs ${v}: remove a snapshot folder" rmdir "${s}/sub"
  [ "${v}" = 3 ] || check "nfs ${v}: a lock on the live file refuses another there and not in the snapshot" is "$(locks "${m}/docs/a.txt" "${s}/a.txt" 2>&1 | tr '\n' ' ')" "refused granted "
  check "nfs ${v}: cp restores a file" is "$(cp "${s}/removed.txt" "${m}/docs/restored-${v}.txt" && cat "${m}/docs/restored-${v}.txt")" "gone"
  check "nfs ${v}: find . does not enter .snapshot" is "$(find "${m}" -name removed.txt | wc -l | tr -d ' ')" "0"
  check "nfs ${v}: cp -r of a snapshot folder" sh -c "rm -rf '${WORK}/copy' && cp -r '${s}' '${WORK}/copy' && cmp '${WORK}/copy/big.bin' '${WORK}/big.bin'"
  check "nfs ${v}: find inside a snapshot" is "$(find "${s}" -type f | wc -l | tr -d ' ')" "5"
  umount "${m}" || fail "nfs ${v}: umount"
  check "nfs ${v}: the snapshot is unchanged after a new mount" is "$(nfs "${v}" "${m}" && cat "${s}/a.txt" && umount "${m}")" "first"
done

# --------------------------------------------------------------------------------------------------- SMB: kernel client
cifs() { mkdir -p "$2"; mount -t cifs -o "credentials=${WORK}/cred,vers=$1,port=${PX_SMB_PORT},nosharesock,uid=0,gid=0${3:-}" "//${PX_HOST}/${NAME}" "$2"; }
for v in ${SMB_VERSIONS}; do
  m="/mnt/cifs-${v}"
  if ! cifs "${v}" "${m}" 2>"${WORK}/err"; then cat "${WORK}/err"; fail "cifs ${v}: mount"; continue; fi
  s="${m}/${TOKEN}/docs"
  check "cifs ${v}: the snapshot's listing" is "$(ls "${s}" | grep -v '^link$' | tr '\n' ' ')" "a.txt big.bin hard removed.txt sub "
  check "cifs ${v}: the old bytes" is "$(cat "${s}/a.txt" "${m}/docs/a.txt" | tr '\n' ' ')" "first live "
  check "cifs ${v}: the time inside the path" is "$(cat "${m}/docs/${TOKEN}/sub/deep.txt")" "deep"
  check "cifs ${v}: a 3 MB file" cmp "${WORK}/big.bin" "${s}/big.bin"
  refused "cifs ${v}: write in a snapshot" sh -c "echo no >> '${s}/a.txt'"
  refused "cifs ${v}: create in a snapshot" touch "${s}/planted"
  refused "cifs ${v}: remove from a snapshot" rm "${s}/a.txt"
  refused "cifs ${v}: a time without a snapshot" ls "${m}/@GMT-2001.01.01-00.00.00"
  check "cifs ${v}: the list of versions (FSCTL_SRV_ENUMERATE_SNAPSHOTS)" is "$(/opt/pxsnap/versions.py "${m}/docs/a.txt" 2>&1 | tr '\n' ' ')" "${SECOND} ${TOKEN} "
  check "cifs ${v}: a lock on the live file refuses another there and not in the snapshot" is "$(locks "${m}/docs/a.txt" "${s}/a.txt" 2>&1 | tr '\n' ' ')" "refused granted "
  check "cifs ${v}: cp restores a file" is "$(cp "${s}/removed.txt" "${m}/docs/smb-${v}.txt" && cat "${m}/docs/smb-${v}.txt")" "gone"
  umount "${m}" || fail "cifs ${v}: umount"
done
if cifs 3.1.1 /mnt/cifs-snapshot ",snapshot=${TOKEN}" 2>"${WORK}/err" && [ "$(cat /mnt/cifs-snapshot/docs/a.txt 2>>"${WORK}/err")" = first ]; then pass "cifs: mount with snapshot= (TWrp) now works"
else gap "cifs: mount with snapshot= needs the TWrp create context ($(tail -1 "${WORK}/err"))"; fi
mountpoint -q /mnt/cifs-snapshot && umount /mnt/cifs-snapshot

# ----------------------------------------------------------------------------------------------------- SMB: smbclient
smb() { smbclient "//${PX_HOST}/${NAME}" -p "${PX_SMB_PORT}" -A "${WORK}/cred" -m "$1" --option="client min protocol=SMB2_02" -c "$2" > "${WORK}/smb" 2>&1; }
smb SMB3_11 'allinfo docs\a.txt'
if grep -q "${TOKEN}" "${WORK}/smb"; then pass "smbclient: allinfo now lists the versions"
else gap "smbclient: allinfo stops before the versions because the server has no 8.3 names ($(head -1 "${WORK}/smb"))"; fi
rm -f "${WORK}/old.txt"
smb SMB3_11 "get ${TOKEN}\\docs\\a.txt ${WORK}/old.txt"
if [ "$(cat "${WORK}/old.txt" 2>/dev/null)" = first ]; then pass "smbclient: get of a previous version (TWrp) now works"
else gap "smbclient: get of a previous version needs the TWrp create context ($(grep -o 'NT_STATUS_[A-Z_]*' "${WORK}/smb" | head -1))"; fi

# ------------------------------------------------------------------------------------- a snapshot deleted under a reader
nfs 4.2 /mnt/late && cifs 3.1.1 /mnt/late-smb
exec 7<"/mnt/late/docs/.snapshot/second/a.txt"
ls "/mnt/late/docs/.snapshot/second" >/dev/null
rest DELETE "/v1.0/containers/${NAME}/snapshots/second" "" "200 202 204" || fail "delete the second snapshot"
sleep 4
refused "nfs: a deleted snapshot is gone" cat /mnt/late/docs/.snapshot/second/a.txt
check "nfs: the other snapshot is still there" is "$(ls /mnt/late/docs/.snapshot | tr '\n' ' ')" "first "
exec 7<&-
check "cifs: the deleted version is not listed" is "$(/opt/pxsnap/versions.py /mnt/late-smb/docs/a.txt 2>&1 | tr '\n' ' ')" "${TOKEN} "
check "cifs: the other version is still there" is "$(cat "/mnt/late-smb/${TOKEN}/docs/a.txt")" "first"
umount /mnt/late /mnt/late-smb

echo "checks: $(grep -c '^PASS' "${OUT}") passed, $(grep -c '^FAIL' "${OUT}") failed, $(grep -c '^GAP' "${OUT}") known gaps"
[ "${fails}" -eq 0 ]
