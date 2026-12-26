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
# Checks: NFSv3 (MOUNT, NLM), v4.0, v4.1, v4.2 file operations and a lock conflict as the editor; the pseudo root lists
# exactly tenant A's containers; the viewer reads and cannot write; tenant B cannot mount A's container and sees only its
# own; AUTH_SYS in cleartext straight to Warden mounts nothing; .snapshot for the keeper and not for the viewer. Leaves shop/proof/kernel.txt for the suite to read over
# REST. Results: PX_DIR/checks.txt. Exit 0 when every check passed.
set -u
PX_DIR="${PX_DIR:-/work/kernel}"
PX_NFS_PORT="${PX_NFS_PORT:-2049}"
PX_MOUNT_PORT="${PX_MOUNT_PORT:-20048}"
PX_NLM_PORT="${PX_NLM_PORT:-32803}"
NFS_VERSIONS="${NFS_VERSIONS:-3 4.0 4.1 4.2}"
HERE="$(cd "$(dirname "$0")" && pwd)"
WARDEN=10.99.0.1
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

echo "relayed connections: $(grep -c 'over TLS 1.3' "${PX_DIR}"/relay-*.log | tr '\n' ' ')"
echo "checks: $(grep -c '^PASS' "${RESULTS}") passed, $(grep -c '^FAIL' "${RESULTS}") failed"
[ "${fails}" -eq 0 ] && exit 0 || exit 1
