#!/bin/sh
# Runs inside the privileged harness container, started by the WardenSmbClients suite once Warden is listening for SMB on
# PX_SMB_PORT. PX_SECRETS holds one credentials file (username=, password=) per identity:
#   editor  an Editor of tenant A (container shop, encryption required), by access key
#   person  the same user, by user ID and SMB password
#   viewer  a Viewer of tenant A
#   keeper  the administrator of tenant A, who may read snapshots; PX_VERSION is the time of shop's one snapshot
#   other   the administrator of tenant B (container vault, encryption preferred, the default)
#   plain   the administrator of a tenant without encryption (container open)
#   wrong   the editor's access key with a wrong secret key
# PX_WARDEN_SMB_CLIENTS_KDC holds the password of the Kerberos users that start-kdc.sh made. Warden has the keytabs.
#
# Checks smbclient with SMB 2.0.2 to 3.1.1 and the kernel client with 2.1 to 3.1.1: files, folders, renames, a large
# write, a long listing, a lock conflict, roles, tenants, encryption, previous versions, Kerberos tickets of an MIT KDC, and refused sign-ins. Leaves shop/proof/kernel.txt
# for the suite to read over REST. Results: PX_DIR/checks.txt. Exit 0 when every check passed.
set -u
PX_DIR="${PX_DIR:-/work/clients}"
PX_SMB_PORT="${PX_SMB_PORT:-445}"
HOST=127.0.0.1
RESULTS="${PX_DIR}/checks.txt"
WORK="$(mktemp -d)"
fails=0
: > "${RESULTS}"
pass() { echo "PASS $*"; echo "PASS $*" >> "${RESULTS}"; }
fail() { echo "FAIL $*"; echo "FAIL $*" >> "${RESULTS}"; fails=$((fails + 1)); }
check() { name="$1"; shift; if "$@"; then pass "${name}"; else fail "${name}"; fi; }

cleanup() {
  for m in $(mount -t cifs | awk '{print $3}'); do umount -f -l "$m" 2>/dev/null; done
  rm -rf "${WORK}"
}
trap cleanup EXIT
trap 'exit 130' INT TERM      # docker stop, Ctrl-C: unmount before the node goes

head -c 3000000 /dev/urandom > "${WORK}/up.bin"

# ----------------------------------------------------------------------------------------------------------- smbclient
client() {
  # $1 identity, $2 share, $3 protocol, $4 commands; output in ${WORK}/out
  timeout 60 smbclient "//${HOST}/$2" -p "${PX_SMB_PORT}" -A "${PX_SECRETS}/$1" -m "$3" --option="client min protocol=SMB2_02" -c "$4" > "${WORK}/out" 2>&1
}
says() { if grep -q "$1" "${WORK}/out"; then return 0; fi; sed 's/^/    /' "${WORK}/out"; return 1; }

for p in SMB2_02 SMB2_10 SMB3_00 SMB3_02 SMB3_11; do
  rm -f "${WORK}/down.bin"
  if client editor shop "${p}" "mkdir sc-${p}; cd sc-${p}; put ${WORK}/up.bin a.bin; rename a.bin b.bin; get b.bin ${WORK}/down.bin; ls" && cmp -s "${WORK}/up.bin" "${WORK}/down.bin" && says "b.bin"; then
    pass "smbclient ${p}: mkdir, put, rename, get, ls"
  else fail "smbclient ${p}: mkdir, put, rename, get, ls"; sed 's/^/    /' "${WORK}/out"; fi
  if client editor shop "${p}" "cd sc-${p}; del b.bin; cd ..; rmdir sc-${p}; ls" && ! grep -q "sc-${p}" "${WORK}/out"; then pass "smbclient ${p}: del, rmdir"; else fail "smbclient ${p}: del, rmdir"; sed 's/^/    /' "${WORK}/out"; fi
done

client person shop SMB3_11 "get readme.txt ${WORK}/readme.txt"
check "smbclient: user ID and SMB password" grep -q "read me" "${WORK}/readme.txt"
client viewer shop SMB3_11 "get readme.txt ${WORK}/viewer.txt; put ${WORK}/up.bin viewer.bin"
check "smbclient: the viewer reads" grep -q "read me" "${WORK}/viewer.txt"
check "smbclient: the viewer cannot write" says NT_STATUS_ACCESS_DENIED
client viewer shop SMB3_11 "del readme.txt; ls"
check "smbclient: the viewer cannot delete" says "readme.txt  "
client other shop SMB3_11 "ls"; check "smbclient: another tenant's share does not exist" says NT_STATUS_BAD_NETWORK_NAME
client other nothing SMB3_11 "ls"; check "smbclient: a missing share answers the same" says NT_STATUS_BAD_NETWORK_NAME
client other vault SMB3_11 "put ${WORK}/up.bin v.bin; ls"; check "smbclient: tenant B opens its own" says "v.bin"
client wrong shop SMB3_11 "ls"; check "smbclient: a wrong secret key is refused" says NT_STATUS_LOGON_FAILURE
timeout 60 smbclient "//${HOST}/shop" -p "${PX_SMB_PORT}" -N -U % -c ls > "${WORK}/out" 2>&1 && fail "smbclient: anonymous is refused" || pass "smbclient: anonymous is refused"
timeout 60 smbclient "//${HOST}/shop" -p "${PX_SMB_PORT}" -A "${PX_SECRETS}/editor" -m NT1 --option="client min protocol=NT1" -c ls > "${WORK}/out" 2>&1 && fail "smbclient: SMB 1 is refused" || pass "smbclient: SMB 1 is refused"
# The default policy asks nothing of a client. (Samba has no way to be a client that cannot encrypt; WardenSmbSuite has one.)
timeout 60 smbclient "//${HOST}/vault" -p "${PX_SMB_PORT}" -A "${PX_SECRETS}/other" -m SMB3_11 --option="client smb encrypt=off" -c "put ${WORK}/up.bin u.bin; ls" > "${WORK}/out" 2>&1
check "smbclient: preferred encryption serves a client set not to ask for it" says "u.bin"
client plain open SMB3_11 "put ${WORK}/up.bin p.bin; ls"; check "smbclient: a tenant without encryption" says "p.bin"

# ----------------------------------------------------------------------------------------------------------- Kerberos
ticket() {
  # $1 host, $2 share, $3 protocol, $4 commands; signs in with the ticket cache KRB5CCNAME alone
  timeout 60 smbclient "//$1/$2" -p "${PX_SMB_PORT}" --use-kerberos=required -m "$3" -c "$4" > "${WORK}/out" 2>&1
}
for user in alice@A.PX.TEST mallory@A.PX.TEST bob@B.PX.TEST; do
  KRB5CCNAME="FILE:${WORK}/cc-${user%%@*}" kinit "${user}" < "${PX_WARDEN_SMB_CLIENTS_KDC}/password" > "${WORK}/out" 2>&1 && pass "kinit ${user}" || { sed 's/^/    /' "${WORK}/out"; fail "kinit ${user}"; }
done
export KRB5CCNAME="FILE:${WORK}/cc-alice"
for p in SMB2_10 SMB3_00 SMB3_11; do
  rm -f "${WORK}/down.bin"
  if ticket warden-a.px.test shop "${p}" "put ${WORK}/up.bin krb.bin; get krb.bin ${WORK}/down.bin; del krb.bin" && cmp -s "${WORK}/up.bin" "${WORK}/down.bin"; then pass "Kerberos ${p}: put, get, del"; else fail "Kerberos ${p}: put, get, del"; sed 's/^/    /' "${WORK}/out"; fi
done
ticket warden-a.px.test vault SMB3_11 "ls"; check "Kerberos: another tenant's share does not exist" says NT_STATUS_BAD_NETWORK_NAME
ticket other-a.px.test shop SMB3_11 "ls" && fail "Kerberos: a ticket for a host without a key is refused" || pass "Kerberos: a ticket for a host without a key is refused"
export KRB5CCNAME="FILE:${WORK}/cc-mallory"
ticket warden-a.px.test shop SMB3_11 "ls"; check "Kerberos: a principal without a user is refused" says NT_STATUS_LOGON_FAILURE
export KRB5CCNAME="FILE:${WORK}/cc-bob"
ticket warden-b.px.test vault SMB3_11 "ls"; check "Kerberos: tenant B's realm opens its own share" says "v.bin"
ticket warden-b.px.test shop SMB3_11 "ls"; check "Kerberos: and not tenant A's" says NT_STATUS_BAD_NETWORK_NAME
unset KRB5CCNAME

# --------------------------------------------------------------------------------------------------------- mount.cifs
cifs() {
  # $1 identity, $2 share, $3 directory, $4 version, $5 more options
  mkdir -p "$3"
  seal=""; case "$4" in 3*) [ "$1" = plain ] || [ "$1" = other ] || seal=",seal" ;; esac
  timeout 60 mount -t cifs -o "credentials=${PX_SECRETS}/$1,vers=$4,port=${PX_SMB_PORT},nosharesock${seal}${5:-}" "//${HOST}/$2" "$3" 2>"${WORK}/mount.err"
}

lock_conflict() {
  # Two mounts are two clients: the second must not get a lock the first holds.
  python3 - "$1" "$2" <<'PY'
import fcntl, sys
first = open(sys.argv[1], "r+b"); second = open(sys.argv[2], "r+b")
fcntl.lockf(first, fcntl.LOCK_EX | fcntl.LOCK_NB, 10, 0)
try:
    fcntl.lockf(second, fcntl.LOCK_EX | fcntl.LOCK_NB, 10, 5)
    sys.exit("the overlapping lock was granted")
except OSError:
    pass
fcntl.lockf(second, fcntl.LOCK_EX | fcntl.LOCK_NB, 10, 100)
fcntl.lockf(first, fcntl.LOCK_UN, 10, 0)
fcntl.lockf(second, fcntl.LOCK_EX | fcntl.LOCK_NB, 10, 5)
PY
}

# A write lock on all of $1, then a read lock on $1 and on $2 from other processes: other owners to the server.
locks() {
  timeout -s KILL 60 python3 - "$1" "$2" <<'PY'
import fcntl, subprocess, sys
other = "import fcntl,sys; f=open(sys.argv[1],'rb'); fcntl.lockf(f, fcntl.LOCK_SH | fcntl.LOCK_NB); print('granted')"
with open(sys.argv[1], "r+b") as held:
    fcntl.lockf(held, fcntl.LOCK_EX | fcntl.LOCK_NB)
    for path in (sys.argv[1], sys.argv[2]):
        run = subprocess.run([sys.executable, "-c", other, path], capture_output=True, text=True)
        print(run.stdout.strip() or "refused", end=" ")
PY
}

for v in 2.1 3.0 3.0.2 3.1.1; do
  dir="/mnt/editor-${v}"
  if ! cifs editor shop "${dir}" "${v}"; then sed 's/^/    /' "${WORK}/mount.err"; dmesg 2>/dev/null | tail -5; fail "mount ${v}"; continue; fi
  pass "mount ${v}"
  sub="${dir}/k-${v}"
  if mkdir "${sub}" && echo "hello ${v}" > "${sub}/a.txt" && echo "more" >> "${sub}/a.txt" && [ "$(cat "${sub}/a.txt")" = "$(printf 'hello %s\nmore' "${v}")" ]; then pass "mount ${v}: write, append, read"; else fail "mount ${v}: write, append, read"; fi
  if mv "${sub}/a.txt" "${sub}/b.txt" && echo x > "${sub}/c.txt" && mv -f "${sub}/c.txt" "${sub}/b.txt" && [ "$(cat "${sub}/b.txt")" = x ] && [ ! -e "${sub}/a.txt" ]; then pass "mount ${v}: rename, and over an existing name"; else fail "mount ${v}: rename, and over an existing name"; fi
  if truncate -s 5 "${sub}/b.txt" && [ "$(stat -c %s "${sub}/b.txt")" = 5 ]; then pass "mount ${v}: truncate"; else fail "mount ${v}: truncate"; fi
  if dd if="${WORK}/up.bin" of="${sub}/big.bin" bs=1M conv=fsync 2>/dev/null && umount "${dir}" && cifs editor shop "${dir}" "${v}" && cmp "${WORK}/up.bin" "${sub}/big.bin"; then pass "mount ${v}: a large file after a new mount"; else fail "mount ${v}: a large file after a new mount"; fi
  if mkdir "${sub}/many" && (cd "${sub}/many" && seq 1 300 | xargs touch) && [ "$(ls "${sub}/many" | wc -l)" = 300 ]; then pass "mount ${v}: a folder of 300"; else fail "mount ${v}: a folder of 300"; fi
  if cifs person shop "${dir}-second" "${v}" && lock_conflict "${sub}/big.bin" "${dir}-second/k-${v}/big.bin"; then pass "mount ${v}: locks conflict on one connection each"; else fail "mount ${v}: locks conflict on one connection each"; fi
  umount "${dir}-second" 2>/dev/null
  if rm -rf "${sub}" && [ ! -e "${sub}" ]; then pass "mount ${v}: rm -rf"; else fail "mount ${v}: rm -rf"; fi
done

if mkdir -p /mnt/editor-3.1.1/proof && echo "written by the Linux kernel client" > /mnt/editor-3.1.1/proof/kernel.txt && sync; then pass "proof written"; else fail "proof written"; fi

if cifs viewer shop /mnt/viewer 3.1.1; then
  check "viewer mount: reads" grep -q "read me" /mnt/viewer/readme.txt
  if echo no > /mnt/viewer/no.txt 2>/dev/null; then fail "viewer mount: cannot create"; else pass "viewer mount: cannot create"; fi
  if echo no >> /mnt/viewer/readme.txt 2>/dev/null; then fail "viewer mount: cannot write"; else pass "viewer mount: cannot write"; fi
  if rm -f /mnt/viewer/readme.txt 2>/dev/null; then fail "viewer mount: cannot delete"; else pass "viewer mount: cannot delete"; fi
  if mv /mnt/viewer/readme.txt /mnt/viewer/r2.txt 2>/dev/null; then fail "viewer mount: cannot rename"; else pass "viewer mount: cannot rename"; fi
  if cat "/mnt/viewer/${PX_VERSION}/old/note.txt" >/dev/null 2>&1; then fail "viewer mount: cannot open a previous version"; else pass "viewer mount: cannot open a previous version"; fi
  check "the file is untouched" grep -qx "read me" /mnt/editor-3.1.1/readme.txt
else fail "viewer mount"; sed 's/^/    /' "${WORK}/mount.err"; fi

# Previous versions (FP25): the administrator reads them by a time in the path, and nobody changes them.
for v in 2.1 3.0 3.0.2 3.1.1; do
  if ! cifs keeper shop /mnt/keeper "${v}"; then sed 's/^/    /' "${WORK}/mount.err"; fail "mount ${v}: as the administrator"; continue; fi
  s="/mnt/keeper/${PX_VERSION}/old"
  if [ "$(cat "${s}/note.txt") $(cat /mnt/keeper/old/note.txt)" = "old note new note" ] && [ "$(ls "${s}")" = "note.txt" ]; then pass "mount ${v}: a previous version and the live file"; else fail "mount ${v}: a previous version and the live file"; fi
  if cp "${s}/note.txt" "/mnt/keeper/restored-${v}.txt" && [ "$(cat "/mnt/keeper/restored-${v}.txt")" = "old note" ]; then pass "mount ${v}: cp restores a file"; else fail "mount ${v}: cp restores a file"; fi
  if (echo no >> "${s}/note.txt") 2>/dev/null || touch "${s}/planted" 2>/dev/null || rm -f "${s}/note.txt" 2>/dev/null; then fail "mount ${v}: a previous version was changed"; else pass "mount ${v}: a previous version is read-only"; fi
  if [ "$(locks /mnt/keeper/old/note.txt "${s}/note.txt" 2>"${WORK}/locks.err")" = "refused granted " ]; then pass "mount ${v}: a lock on the live file does not reach its version"; else sed 's/^/    /' "${WORK}/locks.err"; fail "mount ${v}: a lock on the live file does not reach its version"; fi
  umount /mnt/keeper || umount -f -l /mnt/keeper
done

if cifs other shop /mnt/other 3.1.1; then fail "tenant B cannot mount tenant A's share"; else pass "tenant B cannot mount tenant A's share"; fi
check "tenant B mounts its own, without seal" cifs other vault /mnt/vault 3.1.1
# Warden turns encryption on for a client that can: the kernel lists the session as encrypted.
if grep -q "encrypted" /proc/fs/cifs/DebugData; then pass "preferred encryption encrypts a kernel mount without seal"; else sed 's/^/    /' /proc/fs/cifs/DebugData; fail "preferred encryption encrypts a kernel mount without seal"; fi
if cifs wrong shop /mnt/wrong 3.1.1; then fail "a wrong secret key does not mount"; else pass "a wrong secret key does not mount"; fi
if cifs plain open /mnt/plain 3.1.1 && echo open > /mnt/plain/o.txt && [ "$(cat /mnt/plain/o.txt)" = open ]; then pass "a tenant without encryption mounts without seal"; else fail "a tenant without encryption mounts without seal"; fi

echo "${fails} failed"
[ "${fails}" -eq 0 ]
