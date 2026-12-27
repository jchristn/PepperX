#!/bin/sh
# Runs inside the privileged harness container, started by the WardenNfsKernel suite once Warden is listening on
# 0.0.0.0 with NFS on the standard ports and the identities' certificates are written to PX_DIR:
#   editor.pem/.key  an Editor of tenant A (containers shop and plans)
#   viewer.pem/.key  a Viewer of tenant A
#   other.pem/.key   the administrator of tenant B (container vault)
#   keeper.pem/.key  the administrator of tenant A, who may read snapshots (shop has one, named before)
#
# The kernel cannot do RPC-with-TLS here (no CONFIG_TLS in Docker Desktop's kernel, no tlshd), so a network namespace
# holds one tls_relay.py per identity, each on its own address (10.99.0.2 editor, 10.99.0.3 viewer, 10.99.0.4 other, 10.99.0.5 keeper),
# relaying to Warden at 10.99.0.1 over RPC-with-TLS with that identity's certificate and answering rpcbind for NLM. The
# kernel mounts the relay's address in cleartext; everything from the relay to Warden is TLS 1.3.
#
# PX_WARDEN_NFS_KERNEL_KDC holds the password of the Kerberos users that start-kdc.sh made. Warden has the keytabs. The Kerberos mounts go
# straight to Warden: warden-a.px.test is 10.99.0.1 and warden-b.px.test is 10.99.0.9, and tenant B takes krb5p only.
#
# Checks: NFSv3 (MOUNT, NLM), v4.0, v4.1, v4.2 file operations and a lock conflict as the editor; the pseudo root lists
# exactly tenant A's containers; the viewer reads and cannot write; tenant B cannot mount A's container and sees only its
# own; AUTH_SYS in cleartext straight to Warden mounts nothing; Kerberos tickets of an MIT KDC with krb5, krb5i, and krb5p; .snapshot for the keeper and not for the viewer. Leaves shop/proof/kernel.txt for the suite to read over
# REST. Results: PX_DIR/checks.txt. Exit 0 when every check passed.
set -u
PX_DIR="${PX_DIR:-/work/kernel}"
PX_NFS_PORT="${PX_NFS_PORT:-2049}"
PX_MOUNT_PORT="${PX_MOUNT_PORT:-20048}"
PX_NLM_PORT="${PX_NLM_PORT:-32803}"
NFS_VERSIONS="${NFS_VERSIONS:-3 4.0 4.1 4.2}"
HERE="$(cd "$(dirname "$0")" && pwd)"
WARDEN=10.99.0.1
WARDEN_B=10.99.0.9
EDITOR=10.99.0.2
VIEWER=10.99.0.3
OTHER=10.99.0.4
KEEPER=10.99.0.5
NS=pxwnfs
RESULTS="${PX_DIR}/checks.txt"
fails=0
: > "${RESULTS}"
pass() { echo "PASS $*"; echo "PASS $*" >> "${RESULTS}"; }
fail() { echo "FAIL $*"; echo "FAIL $*" >> "${RESULTS}"; fails=$((fails + 1)); }

cleanup() {
  for m in $(mount -t nfs,nfs4 | awk '{print $3}'); do umount -f -l "$m" 2>/dev/null; done
  pkill rpc.gssd 2>/dev/null
  for p in $(cat "${PX_DIR}"/relay-*.pid 2>/dev/null); do kill "$p" 2>/dev/null; done
  ip netns del "${NS}" 2>/dev/null
  ip link del pxw-host 2>/dev/null
}
trap cleanup EXIT
trap 'exit 130' INT TERM      # docker stop, Ctrl-C: unmount before the node goes

# rpcbind and statd let the kernel's lock manager run NFSv3 locks (NLM).
rpcbind -w 2>/dev/null || rpcbind 2>/dev/null
rpc.statd --no-notify 2>/dev/null || true

ip netns add "${NS}" || { echo "cannot create a network namespace (run privileged)"; exit 3; }
ip link add pxw-host type veth peer name pxw-relay
ip link set pxw-relay netns "${NS}"
ip addr add "${WARDEN}/24" dev pxw-host
ip addr add "${WARDEN_B}/24" dev pxw-host
ip link set pxw-host up
ip netns exec "${NS}" ip link set lo up
for a in "${EDITOR}" "${VIEWER}" "${OTHER}" "${KEEPER}"; do ip netns exec "${NS}" ip addr add "${a}/24" dev pxw-relay; done
ip netns exec "${NS}" ip link set pxw-relay up

start_relay() {
  # $1 address, $2 identity
  ip netns exec "${NS}" python3 "${HERE}/tls_relay.py" --listen "$1" --server "${WARDEN}" \
    --cert "${PX_DIR}/$2.pem" --key "${PX_DIR}/$2.key" --ports "${PX_NFS_PORT},${PX_MOUNT_PORT},${PX_NLM_PORT}" \
    2>"${PX_DIR}/relay-$2.log" &
  echo $! > "${PX_DIR}/relay-$2.pid"
}
start_relay "${EDITOR}" editor
start_relay "${VIEWER}" viewer
start_relay "${OTHER}" other
start_relay "${KEEPER}" keeper
i=0
while [ $i -lt 50 ]; do
  if grep -q listening "${PX_DIR}/relay-editor.log" && grep -q listening "${PX_DIR}/relay-viewer.log" && grep -q listening "${PX_DIR}/relay-other.log" && grep -q listening "${PX_DIR}/relay-keeper.log"; then break; fi
  sleep 0.2; i=$((i + 1))
done

options() {
  # $1 version
  if [ "$1" = "3" ]; then echo "vers=3,proto=tcp,port=${PX_NFS_PORT},mountport=${PX_MOUNT_PORT},mountproto=tcp,hard,timeo=600,actimeo=1"
  else echo "vers=$1,proto=tcp,port=${PX_NFS_PORT},hard,timeo=600,actimeo=1"; fi
}

try_mount() {
  # $1 server:/path, $2 directory, $3 options; quick, for mounts expected to fail
  mkdir -p "$2"
  timeout 60 mount -t nfs -o "$3,soft,retry=0,timeo=50,retrans=1" "$1" "$2" 2>>"${PX_DIR}/mount-refused.err"
}

for v in ${NFS_VERSIONS}; do
  dir="/mnt/editor-v${v}"
  mkdir -p "${dir}"
  if ! mount -t nfs -o "$(options "${v}")" "${EDITOR}:/shop" "${dir}" 2>"${PX_DIR}/mount-${v}.err"; then cat "${PX_DIR}/mount-${v}.err"; fail "${v} mount"; continue; fi
  pass "${v} mount through Warden with a client certificate"
  sub="${dir}/basic-${v}"
  if mkdir "${sub}" && echo "hello ${v}" > "${sub}/a.txt" && [ "$(cat "${sub}/a.txt")" = "hello ${v}" ]; then pass "${v} write-read"; else fail "${v} write-read"; fi
  if mv "${sub}/a.txt" "${sub}/b.txt" && [ -f "${sub}/b.txt" ] && [ ! -e "${sub}/a.txt" ]; then pass "${v} rename"; else fail "${v} rename"; fi
  if ln -s b.txt "${sub}/link" && [ "$(readlink "${sub}/link")" = "b.txt" ] && [ "$(cat "${sub}/link")" = "hello ${v}" ]; then pass "${v} symlink"; else fail "${v} symlink"; fi
  if chmod 0640 "${sub}/b.txt" && [ "$(stat -c %a "${sub}/b.txt")" = "640" ]; then pass "${v} chmod"; else fail "${v} chmod ($(stat -c %a "${sub}/b.txt"))"; fi
  if truncate -s 100000 "${sub}/b.txt" && [ "$(stat -c %s "${sub}/b.txt")" = "100000" ]; then pass "${v} truncate"; else fail "${v} truncate"; fi
  if dd if=/dev/urandom of="${sub}/big" bs=1M count=8 status=none && sync && [ "$(stat -c %s "${sub}/big")" = "8388608" ]; then pass "${v} 8MiB write"; else fail "${v} 8MiB write"; fi
  n=$(ls "${sub}" | wc -l); if [ "${n}" = "3" ]; then pass "${v} readdir"; else fail "${v} readdir (${n} entries)"; fi
  # A lock call the server cannot serve is retried by the kernel forever, so the check has a time limit.
  if timeout -s KILL 60 python3 -c "
import fcntl, os, sys
fd = os.open('${sub}/b.txt', os.O_RDWR)
fcntl.lockf(fd, fcntl.LOCK_EX | fcntl.LOCK_NB, 10, 0)
pid = os.fork()
if pid == 0:
    fd2 = os.open('${sub}/b.txt', os.O_RDWR)
    try:
        fcntl.lockf(fd2, fcntl.LOCK_EX | fcntl.LOCK_NB, 10, 0)
        os._exit(1)
    except OSError:
        os._exit(0)
_, st = os.waitpid(pid, 0)
fcntl.lockf(fd, fcntl.LOCK_UN, 10, 0)
sys.exit(os.waitstatus_to_exitcode(st))
" 2>"${PX_DIR}/lock-${v}.err"; then pass "${v} lock-conflict$( [ "${v}" = "3" ] && echo " (NLM)")"; else fail "${v} lock-conflict ($(head -c 200 "${PX_DIR}/lock-${v}.err"))"; fi
  if rm -rf "${sub}" && [ ! -e "${sub}" ]; then pass "${v} rm -rf"; else fail "${v} rm -rf"; fi
done

# The kernel's write, read back over REST by the suite.
dir=/mnt/editor-v4.2
if mountpoint -q "${dir}" && mkdir -p "${dir}/proof" && echo "written by the Linux kernel client" > "${dir}/proof/kernel.txt" && sync; then pass "proof file written"; else fail "proof file written"; fi

# The pseudo root lists exactly the editor's tenant's containers.
mkdir -p /mnt/editor-root
if mount -t nfs -o "$(options 4.2)" "${EDITOR}:/" /mnt/editor-root 2>"${PX_DIR}/mount-root.err"; then
  listing=$(ls /mnt/editor-root | tr '\n' ' ' | sed 's/ $//')
  if [ "${listing}" = "plans shop" ]; then pass "the root lists only tenant A's containers (${listing})"; else fail "root listing (${listing})"; fi
  umount /mnt/editor-root
else
  fail "mount of the root"; cat "${PX_DIR}/mount-root.err"
fi

# From here each identity mounts alone. The NFSv4.1 and v4.2 client recognizes one server behind several addresses (server
# trunking, RFC 8881 2.10.5) and sends every mount through the session it already has, so with an editor mount left, the
# viewer's, tenant B's, and the cleartext mounts would all travel on the editor's connection and test nothing.
for v in ${NFS_VERSIONS}; do mountpoint -q "/mnt/editor-v${v}" && umount "/mnt/editor-v${v}"; done
if mount -t nfs,nfs4 | grep -q .; then fail "an editor mount is left: $(mount -t nfs,nfs4 | head -1)"; else pass "the editor's mounts are gone"; fi

# The viewer reads and cannot write.
mkdir -p /mnt/viewer
if mount -t nfs -o "$(options 4.2)" "${VIEWER}:/shop" /mnt/viewer 2>"${PX_DIR}/mount-viewer.err"; then
  if [ "$(cat /mnt/viewer/readme.txt)" = "read me" ]; then pass "the viewer reads"; else fail "the viewer reads"; fi
  if touch /mnt/viewer/planted 2>"${PX_DIR}/viewer-write.err"; then fail "the viewer created a file"; else pass "the viewer's create is refused ($(head -c 80 "${PX_DIR}/viewer-write.err" | sed 's/.*: //'))"; fi
  # The kernel writes back later, so only fsync (or a checked close) reports a refused WRITE; then read what the server holds.
  if dd if=/dev/zero of=/mnt/viewer/readme.txt bs=1 count=8 oflag=append conv=notrunc,fsync 2>"${PX_DIR}/viewer-append.err"; then fail "the viewer appended"; else pass "the viewer's write is refused ($(head -1 "${PX_DIR}/viewer-append.err" | sed 's/.*: //'))"; fi
  if ls /mnt/viewer/.snapshot >/dev/null 2>"${PX_DIR}/viewer-snapshot.err"; then fail "the viewer listed the snapshots"; else pass "the viewer cannot open .snapshot ($(head -1 "${PX_DIR}/viewer-snapshot.err" | sed 's/.*: //'))"; fi
  umount /mnt/viewer
  if mount -t nfs -o "$(options 4.2)" "${VIEWER}:/shop" /mnt/viewer && [ "$(cat /mnt/viewer/readme.txt)" = "read me" ] && [ "$(stat -c %s /mnt/viewer/readme.txt)" = "7" ]; then pass "the file is unchanged on the server"; else fail "the file changed on the server"; fi
  umount /mnt/viewer
else
  fail "the viewer's mount"; cat "${PX_DIR}/mount-viewer.err"
fi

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

# Snapshots (FP25): the administrator reads them, and nobody changes them. A mount of each version, one after the other.
mkdir -p /mnt/keeper
for v in ${NFS_VERSIONS}; do
  if ! mount -t nfs -o "$(options "${v}")" "${KEEPER}:/shop" /mnt/keeper 2>"${PX_DIR}/mount-keeper.err"; then cat "${PX_DIR}/mount-keeper.err"; fail "${v} the administrator's mount"; continue; fi
  s=/mnt/keeper/.snapshot/before/old
  if [ "$(ls /mnt/keeper/.snapshot)" = "before" ] && ! ls -A /mnt/keeper | grep -q snapshot; then pass "${v} .snapshot by name, and not listed"; else fail "${v} .snapshot by name, and not listed"; fi
  if [ "$(cat "${s}/note.txt") $(cat /mnt/keeper/old/note.txt)" = "old note new note" ]; then pass "${v} old and live content"; else fail "${v} old and live content"; fi
  if cp "${s}/note.txt" "/mnt/keeper/restored-${v}.txt" && [ "$(cat "/mnt/keeper/restored-${v}.txt")" = "old note" ]; then pass "${v} cp restores a file"; else fail "${v} cp restores a file"; fi
  if dd if=/dev/zero of="${s}/note.txt" bs=1 count=4 conv=notrunc,fsync 2>/dev/null || touch "${s}/planted" 2>/dev/null || rm -f "${s}/note.txt" 2>/dev/null; then fail "${v} a snapshot was changed"; else pass "${v} a snapshot is read-only"; fi
  if [ "$(locks /mnt/keeper/old/note.txt "${s}/note.txt" 2>"${PX_DIR}/snapshot-lock-${v}.err")" = "refused granted " ]; then pass "${v} a lock on the live file does not reach the snapshot"; else fail "${v} a lock on the live file does not reach the snapshot ($(head -c 200 "${PX_DIR}/snapshot-lock-${v}.err"))"; fi
  umount /mnt/keeper || umount -f -l /mnt/keeper
done

# Tenant B cannot reach tenant A's container, and sees only its own.
if try_mount "${OTHER}:/shop" /mnt/other-shop "$(options 4.2)"; then fail "tenant B mounted tenant A's shop"; umount -f -l /mnt/other-shop; else pass "tenant B cannot mount tenant A's container (v4.2)"; fi
if try_mount "${OTHER}:/shop" /mnt/other-shop3 "$(options 3)"; then fail "tenant B mounted tenant A's shop over v3"; umount -f -l /mnt/other-shop3; else pass "tenant B cannot mount tenant A's container (v3)"; fi
mkdir -p /mnt/other-root
if mount -t nfs -o "$(options 4.2)" "${OTHER}:/" /mnt/other-root 2>>"${PX_DIR}/mount-refused.err"; then
  listing=$(ls /mnt/other-root | tr '\n' ' ' | sed 's/ $//')
  if [ "${listing}" = "vault" ]; then pass "tenant B's root lists only its container"; else fail "tenant B's root listing (${listing})"; fi
  umount /mnt/other-root
else
  fail "tenant B's root mount"
fi

# AUTH_SYS in cleartext, straight to Warden, is not an identity.
if try_mount "${WARDEN}:/shop" /mnt/authsys "$(options 4.2)"; then fail "AUTH_SYS mounted shop"; umount -f -l /mnt/authsys; else pass "AUTH_SYS without TLS mounts nothing (v4.2)"; fi
if try_mount "${WARDEN}:/shop" /mnt/authsys3 "$(options 3)"; then fail "AUTH_SYS mounted shop over v3"; umount -f -l /mnt/authsys3; else pass "AUTH_SYS without TLS mounts nothing (v3)"; fi

# Kerberos (FP9.2a). With -n rpc.gssd takes root's own ticket for the mount and the NFSv4 state, so root is whoever kinit says.
echo "${WARDEN} warden-a.px.test other-a.px.test" >> /etc/hosts
echo "${WARDEN_B} warden-b.px.test" >> /etc/hosts
A=warden-a.px.test
B=warden-b.px.test
mkdir -p /run/rpc_pipefs /mnt/krb
mountpoint -q /run/rpc_pipefs || mount -t rpc_pipefs sunrpc /run/rpc_pipefs
rpc.gssd -n -vvv -f > "${PX_DIR}/gssd.log" 2>&1 &
sleep 1
sign_in() { kdestroy -q 2>/dev/null; kinit "$1" < "${PX_WARDEN_NFS_KERNEL_KDC}/password" > /dev/null; }
sec() { echo "$(options "$1"),sec=$2"; }
mounted_as() { grep ' /mnt/krb ' /proc/mounts | grep -Eq "vers=$1[,.0-9]*,.*sec=$2(,| )"; }

sign_in alice@A.PX.TEST
for v in ${NFS_VERSIONS}; do
  if [ "${v}" = "3" ]; then
    # The kernel's MOUNT call is always AUTH_SYS, whatever sec= says, and that is no identity.
    if try_mount "${A}:/shop" /mnt/krb "$(sec 3 krb5p)"; then fail "3: a mount that names no user"; umount -f -l /mnt/krb; else pass "3: sec=krb5p is refused, because Linux asks for the mount without the ticket"; fi
    continue
  fi
  for flavor in krb5 krb5i krb5p; do
    if ! timeout 90 mount -t nfs -o "$(sec "${v}" "${flavor}")" "${A}:/shop" /mnt/krb 2>"${PX_DIR}/mount-krb-${v}-${flavor}.err"; then cat "${PX_DIR}/mount-krb-${v}-${flavor}.err"; fail "${v} ${flavor} mount"; continue; fi
    f="/mnt/krb/${flavor}-${v}.bin"
    if mounted_as "${v}" "${flavor}" && [ "$(cat /mnt/krb/readme.txt)" = "read me" ] && head -c 1000000 /dev/urandom > /tmp/krb.bin && cp /tmp/krb.bin "${f}" && sync && umount /mnt/krb \
      && timeout 90 mount -t nfs -o "$(sec "${v}" "${flavor}")" "${A}:/shop" /mnt/krb && cmp -s /tmp/krb.bin "${f}" && rm "${f}"; then pass "${v} ${flavor}: mount, read, write, remount, compare, remove"; else fail "${v} ${flavor}: mount, read, write, remount, compare, remove"; fi
    umount /mnt/krb || umount -f -l /mnt/krb
  done
done

# Two users of one machine share a mount, each with its own ticket. Without one a user gets nothing.
if timeout 90 mount -t nfs -o "$(sec 4.2 krb5p)" "${A}:/shop" /mnt/krb; then
  mkdir -p /mnt/krb/both && chmod 0777 /mnt/krb/both && echo "by alice" > /mnt/krb/both/alice.txt
  vera="setpriv --reuid 1500 --regid 1500 --clear-groups env KRB5CCNAME=FILE:/tmp/krb5cc_1500"
  if ${vera} cat /mnt/krb/both/alice.txt >/dev/null 2>&1; then fail "a user without a ticket reads"; else pass "a user without a ticket reads nothing"; fi
  ${vera} kinit vera@A.PX.TEST < "${PX_WARDEN_NFS_KERNEL_KDC}/password" > /dev/null
  got=""; i=0
  while [ $i -lt 20 ]; do got="$(${vera} cat /mnt/krb/both/alice.txt 2>"${PX_DIR}/vera.err")"; [ "${got}" = "by alice" ] && break; sleep 1; i=$((i + 1)); done
  if [ "${got}" = "by alice" ]; then pass "the viewer reads with a ticket of its own"; else fail "the viewer reads with a ticket of its own ($(head -1 "${PX_DIR}/vera.err"))"; fi
  if ${vera} touch /mnt/krb/both/vera.txt 2>"${PX_DIR}/vera.err"; then fail "the viewer created a file on the editor's mount"; else pass "and creates nothing on the editor's mount ($(head -1 "${PX_DIR}/vera.err" | sed 's/.*: //'))"; fi
  if [ "$(locks /mnt/krb/both/alice.txt /mnt/krb/readme.txt 2>"${PX_DIR}/krb-lock.err")" = "refused granted " ]; then pass "v4.2 krb5p: a lock conflict"; else fail "v4.2 krb5p: a lock conflict ($(head -c 200 "${PX_DIR}/krb-lock.err"))"; fi
  rm -rf /mnt/krb/both
  umount /mnt/krb || umount -f -l /mnt/krb
else
  fail "the shared krb5p mount"
fi

refused() {
  # $1 what, $2 server:/path, $3 options
  if try_mount "$2" /mnt/krb "$3"; then
    if ls /mnt/krb >/dev/null 2>&1; then fail "$1"; else pass "$1"; fi
    umount /mnt/krb || umount -f -l /mnt/krb
  else pass "$1"; fi
}
for v in 4.0 4.2; do
  refused "${v}: a ticket for tenant A does not open tenant B's container" "${A}:/vault" "$(sec "${v}" krb5p)"
  refused "${v}: tenant A's user gets no ticket that opens tenant B's host" "${B}:/vault" "$(sec "${v}" krb5p)"
  refused "${v}: a ticket for a host without a key is refused" "other-a.px.test:/shop" "$(sec "${v}" krb5p)"
done
sign_in mallory@A.PX.TEST
refused "a principal without a user is refused" "${A}:/shop" "$(sec 4.2 krb5p)"
sign_in bob@B.PX.TEST
for v in 4.0 4.2; do
  refused "${v}: krb5 where the tenant takes only krb5p" "${B}:/vault" "$(sec "${v}" krb5)"
  refused "${v}: krb5i where the tenant takes only krb5p" "${B}:/vault" "$(sec "${v}" krb5i)"
  refused "${v}: tenant B's ticket does not open tenant A's container" "${B}:/shop" "$(sec "${v}" krb5p)"
  if timeout 90 mount -t nfs -o "$(sec "${v}" krb5p)" "${B}:/vault" /mnt/krb && [ "$(ls /mnt/krb)" = "v.txt" ]; then pass "${v}: krb5p opens tenant B's own container"; else fail "${v}: krb5p opens tenant B's own container"; fi
  umount /mnt/krb 2>/dev/null || umount -f -l /mnt/krb 2>/dev/null
done

echo "relayed connections: $(grep -c 'over TLS 1.3' "${PX_DIR}"/relay-*.log | tr '\n' ' ')"
echo "checks: $(grep -c '^PASS' "${RESULTS}") passed, $(grep -c '^FAIL' "${RESULTS}") failed"
[ "${fails}" -eq 0 ] && exit 0 || exit 1
