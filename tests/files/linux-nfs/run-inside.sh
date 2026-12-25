#!/bin/sh
# Runs inside the privileged harness container. Creates a PepperX container and an NFS export through REST, then:
#   1. mounts the export with NFS v3, v4.0, v4.1, and v4.2 and runs basic file, folder, and lock checks on each;
#   2. runs the cross-protocol checks (cross_protocol.py) against the S3 listener on each version;
#   3. untars Lua and builds it on the v4.2 mount;
#   4. runs pjdfstest over the PJD_VERSION mount, writing TAP logs and a summary to /results.
#
# Environment: PX_HOST (server host name), PX_REST_PORT, PX_S3_PORT, NFS_VERSIONS (default "3 4.0 4.1 4.2"),
# PJD_VERSION (default 4.2; "none" skips pjdfstest), PJD_DIRS, PJD_JOBS, PJD_TIMEOUT, PJD_LABEL, SKIP_BUILD (1 skips 3),
# PX_MODE (Durable or Memory; the checks are the same in both), PX_TLS_CA (a CA certificate: the mounts go through
# tls_relay.py, which speaks RPC-with-TLS to the node and verifies its certificate, and the export has RequireTls).
set -u
PX_HOST="${PX_HOST:-px-fp7-server}"
PX_REST_PORT="${PX_REST_PORT:-8000}"
PX_S3_PORT="${PX_S3_PORT:-8001}"
NFS_VERSIONS="${NFS_VERSIONS:-3 4.0 4.1 4.2}"
PJD_VERSION="${PJD_VERSION:-4.2}"
PJD_DIRS="${PJD_DIRS:-chflags chmod chown ftruncate granular link mkdir mkfifo mknod open rename rmdir symlink truncate unlink utimensat}"
PJD_JOBS="${PJD_JOBS:-4}"
PJD_TIMEOUT="${PJD_TIMEOUT:-900}"
PJD_LABEL="${PJD_LABEL:-nfs}"
SKIP_BUILD="${SKIP_BUILD:-0}"
PX_MODE="${PX_MODE:-Durable}"
PX_TLS_CA="${PX_TLS_CA:-}"
REQUIRE_TLS=false
[ -n "${PX_TLS_CA}" ] && REQUIRE_TLS=true
REST="http://${PX_HOST}:${PX_REST_PORT}"
S3="http://${PX_HOST}:${PX_S3_PORT}"
NAME="nfs$(date +%s)$$"
mkdir -p /results/tap
fails=0
pass() { echo "PASS $*"; echo "PASS $*" >> /results/checks.txt; }
fail() { echo "FAIL $*"; echo "FAIL $*" >> /results/checks.txt; fails=$((fails + 1)); }
: > /results/checks.txt

# rpcbind and statd let the kernel's lock manager run NFSv3 locks (NLM) and receive the server's callbacks.
rpcbind -w 2>/dev/null || rpcbind 2>/dev/null
rpc.statd --no-notify 2>/dev/null || true

code=$(curl -s -o /results/container.json -w '%{http_code}' -X PUT "${REST}/v1.0/containers" -H 'Content-Type: application/json' -d "{\"Name\":\"${NAME}\"}")
case "${code}" in 200|201) ;; *) echo "cannot create container ${NAME} (HTTP ${code})"; cat /results/container.json; exit 3 ;; esac
code=$(curl -s -o /results/export.json -w '%{http_code}' -X POST "${REST}/v1.0/admin/nfs/exports" -H 'Content-Type: application/json' \
  -d "{\"Name\":\"${NAME}\",\"ContainerName\":\"${NAME}\",\"ClientNetworks\":[\"0.0.0.0/0\"],\"Squash\":\"None\",\"RequireTls\":${REQUIRE_TLS}}")
case "${code}" in 201) ;; *) echo "cannot create export ${NAME} (HTTP ${code})"; cat /results/export.json; exit 3 ;; esac
echo "container and export ${NAME} on ${PX_HOST}"

NFS_SERVER="${PX_HOST}"
if [ -n "${PX_TLS_CA}" ]; then
  # Without the relay the export must not mount. NFSv4 has no MOUNT; the lookup of the export is what is refused.
  mkdir -p /mnt/plain
  for v in ${NFS_VERSIONS}; do
    if timeout 30 mount -t nfs -o "vers=${v},proto=tcp,soft,timeo=50,retrans=1,retry=0" "${PX_HOST}:/${NAME}" /mnt/plain 2>/dev/null && ls /mnt/plain >/dev/null 2>&1; then
      fail "${v} cleartext mount of an export with RequireTls"; umount /mnt/plain
    else
      pass "${v} cleartext mount refused"; mountpoint -q /mnt/plain && umount -l /mnt/plain
    fi
  done
  # A certificate the CA did not sign for that name ends the handshake.
  python3 /opt/pxnfs/tls_relay.py --listen 127.0.0.3 --server "${PX_HOST}" --server-name wrong.example --ca "${PX_TLS_CA}" --ports 2049 --rpcbind-port 0 2>/results/relay-wrong-name.log &
  wrong=$!
  sleep 1
  if timeout 30 mount -t nfs -o "vers=4.1,proto=tcp,soft,timeo=50,retrans=1,retry=0" "127.0.0.3:/${NAME}" /mnt/plain 2>/dev/null; then fail "tls wrong server name"; umount -l /mnt/plain; else pass "tls wrong server name refused"; fi
  kill "${wrong}"
  python3 /opt/pxnfs/tls_relay.py --listen 127.0.0.2 --server "${PX_HOST}" --server-name "${PX_HOST}" --ca "${PX_TLS_CA}" --ports 2049 --rpcbind-port 0 2>/results/relay.log &
  sleep 1
  NFS_SERVER="127.0.0.2"
fi

mount_one() {
  # $1 version, $2 directory, $3 extra options
  mkdir -p "$2"
  if mount -t nfs -o "vers=$1,proto=tcp,hard,timeo=600${3:+,$3}" "${NFS_SERVER}:/${NAME}" "$2" 2>/results/mount-$1.err; then return 0; fi
  cat /results/mount-$1.err
  return 1
}

for v in ${NFS_VERSIONS}; do
  dir="/mnt/v${v}"
  if ! mount_one "${v}" "${dir}" "actimeo=1"; then fail "${v} mount"; continue; fi
  pass "${v} mount"
  sub="${dir}/basic-${v}"
  if mkdir "${sub}" && echo "hello ${v}" > "${sub}/a.txt" && [ "$(cat "${sub}/a.txt")" = "hello ${v}" ]; then pass "${v} write-read"; else fail "${v} write-read"; fi
  if mv "${sub}/a.txt" "${sub}/b.txt" && [ -f "${sub}/b.txt" ] && [ ! -e "${sub}/a.txt" ]; then pass "${v} rename"; else fail "${v} rename"; fi
  if ln -s b.txt "${sub}/link" && [ "$(readlink "${sub}/link")" = "b.txt" ] && [ "$(cat "${sub}/link")" = "hello ${v}" ]; then pass "${v} symlink"; else fail "${v} symlink"; fi
  entries=4
  if ln "${sub}/b.txt" "${sub}/hard" && [ "$(stat -c %h "${sub}/b.txt")" = "2" ]; then pass "${v} hardlink"; else fail "${v} hardlink"; fi
  if chmod 0640 "${sub}/b.txt" && [ "$(stat -c %a "${sub}/b.txt")" = "640" ]; then pass "${v} chmod"; else fail "${v} chmod"; fi
  if [ "${v}" = "3" ]; then
    # OpenNFS 0.3.1 reports uid and gid 0 in every NFSv3 fattr3; the change is stored (the NFSv4 mounts show it).
    if chown 1234:5678 "${sub}/b.txt"; then pass "${v} chown accepted (v3 attributes report 0:0, OpenNFS 0.3.1)"; else fail "${v} chown"; fi
  elif chown 1234:5678 "${sub}/b.txt" && [ "$(stat -c %u:%g "${sub}/b.txt")" = "1234:5678" ]; then pass "${v} chown"; else fail "${v} chown ($(stat -c %u:%g "${sub}/b.txt"))"; fi
  if truncate -s 100000 "${sub}/b.txt" && [ "$(stat -c %s "${sub}/b.txt")" = "100000" ]; then pass "${v} truncate"; else fail "${v} truncate"; fi
  if dd if=/dev/urandom of="${sub}/big" bs=1M count=8 status=none && sync && [ "$(stat -c %s "${sub}/big")" = "8388608" ]; then pass "${v} 8MiB write"; else fail "${v} 8MiB write"; fi
  n=$(ls "${sub}" | wc -l); if [ "${n}" = "${entries}" ]; then pass "${v} readdir"; else fail "${v} readdir (${n} entries)"; fi
  if python3 -c "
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
" 2>/results/lock-${v}.err; then pass "${v} lock-conflict"; else fail "${v} lock-conflict ($(head -c 200 /results/lock-${v}.err))"; fi
  if rm -rf "${sub}" && [ ! -e "${sub}" ]; then pass "${v} rm -rf"; else fail "${v} rm -rf"; fi
  python3 /opt/pxnfs/cross_protocol.py "${S3}" "${NAME}" "${dir}" "${v}" | tee -a /results/checks.txt | grep -q "^FAIL" && fails=$((fails + 1))
done

if [ "${SKIP_BUILD}" != "1" ] && [ -d /mnt/v4.2 ] && mountpoint -q /mnt/v4.2; then
  b=/mnt/v4.2/build
  mkdir -p "${b}"
  start=$(date +%s)
  if tar -xzf /opt/lua.tgz -C "${b}" && make -C "${b}/lua-5.4.6" -j4 linux >/results/build.log 2>&1 && [ "$("${b}/lua-5.4.6/src/lua" -e 'print(6*7)')" = "42" ]; then
    pass "4.2 untar-and-build lua ($(( $(date +%s) - start )) s)"
  else
    fail "4.2 untar-and-build lua (see build.log)"
  fi
fi

for v in ${NFS_VERSIONS}; do mountpoint -q "/mnt/v${v}" && umount "/mnt/v${v}"; done

if [ "${PJD_VERSION}" != "none" ]; then
  dir=/mnt/pjd
  if mount_one "${PJD_VERSION}" "${dir}" ""; then
    mkdir -p "${dir}/pjd" && cd "${dir}/pjd" || exit 3
    list=/results/files.txt
    : > "${list}"
    for d in ${PJD_DIRS}; do for t in /opt/pjdfstest/tests/${d}/*.t; do [ -f "${t}" ] && echo "${t}" >> "${list}"; done; done
    export PJD_TIMEOUT
    xargs -P "${PJD_JOBS}" -I{} sh -c '
      t="{}"; d=$(basename "$(dirname "$t")"); out="/results/tap/${d}_$(basename "$t" .t).tap"
      start=$(date +%s); timeout "${PJD_TIMEOUT}" prove -v "$t" > "$out.raw" 2>/dev/null; rc=$?
      grep -E "^(1\.\.|ok |not ok )" "$out.raw" > "$out"; rm -f "$out.raw"
      echo "# exit $rc seconds $(( $(date +%s) - start ))" >> "$out"; echo "done $d/$(basename "$t")"' < "${list}"
    cd /
    python3 /opt/pxnfs/summarize.py /results "${PJD_LABEL} (NFS ${PJD_VERSION})" "${NAME}"
    umount "${dir}"
  else
    fail "${PJD_VERSION} mount for pjdfstest"
  fi
fi

echo "checks: $(grep -c '^PASS' /results/checks.txt) passed, $(grep -c '^FAIL' /results/checks.txt) failed"
[ "${fails}" -eq 0 ] && exit 0 || exit 1
