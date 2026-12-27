#!/bin/sh
# Runs inside the privileged harness container. Creates a PepperX container and an NFS export through REST, then:
#   1. mounts the export with NFS v3, v4.0, v4.1, and v4.2 and runs basic file, folder, and lock checks on each;
#   2. runs the cross-protocol checks (cross_protocol.py) against the S3 listener on each version, and releases what the client
#      holds as an administrator does (hold_release.py);
#   3. runs fio on each version: 128 MiB sequential and 2 MiB of 4 KiB random writes, each read back and verified (crc32c);
#   4. on the v4.2 mount, untars Lua and builds it, and clones zlib with git, checks the clone, builds it, and runs its tests;
#   5. runs pjdfstest over the PJD_VERSION mount, writing TAP logs and a summary to /results.
#
# Environment: PX_HOST (server host name), PX_REST_PORT, PX_S3_PORT, NFS_VERSIONS (default "3 4.0 4.1 4.2"),
# PJD_VERSION (default 4.2; "none" skips pjdfstest), PJD_DIRS, PJD_JOBS, PJD_TIMEOUT, PJD_LABEL, SKIP_BUILD (1 skips 4), FIO_MIB (the
# sequential size, default 128; 0 skips 3), KEEP (1 leaves the container and the export),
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
skip() { echo "SKIP $*"; echo "SKIP $*" >> /results/checks.txt; }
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
cleanup() {
  cd /
  umount -a -f -t nfs,nfs4 2>/dev/null; umount -a -l -t nfs,nfs4 2>/dev/null
  if [ "${KEEP:-0}" = "1" ]; then echo "kept: container and export ${NAME}"; return; fi
  id=$(python3 -c 'import json; print(json.load(open("/results/export.json"))["Id"])')
  curl -s -o /dev/null -X DELETE "${REST}/v1.0/admin/nfs/exports/${id}"
  code=$(curl -s -m 900 -o /dev/null -w '%{http_code}' -X DELETE "${REST}/v1.0/containers/${NAME}?force=true")
  case "${code}" in 2??|404) echo "removed container and export ${NAME}" ;; *) echo "WARNING: container ${NAME} was not removed (HTTP ${code})" ;; esac
}
trap cleanup EXIT
trap 'exit 130' INT TERM      # docker stop, Ctrl-C: unmount before the node goes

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
  if chown 1234:5678 "${sub}/b.txt" && [ "$(stat -c %u:%g "${sub}/b.txt")" = "1234:5678" ]; then pass "${v} chown"; else fail "${v} chown ($(stat -c %u:%g "${sub}/b.txt"))"; fi
  # The kernel asks ACCESS before it opens, and the owner's bits are for another user now.
  if setpriv --reuid 4321 --regid 4321 --clear-groups cat "${sub}/b.txt" >/dev/null 2>"/results/access-${v}.err"; then fail "${v} another user opened a 0640 file"; else pass "${v} another user cannot open a 0640 file"; fi
  if setpriv --reuid 4321 --regid 4321 --clear-groups chmod 0777 "${sub}/b.txt" 2>"/results/eperm-${v}.err"; then fail "${v} another user changed the mode"; elif grep -q "Operation not permitted" "/results/eperm-${v}.err"; then pass "${v} chmod by another user: EPERM"; else fail "${v} chmod by another user ($(head -1 "/results/eperm-${v}.err"))"; fi
  if [ "$(df --output=size "${dir}" | tail -1 | tr -d ' ')" -gt 0 ]; then pass "${v} df shows a size"; else fail "${v} df shows a size"; fi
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
  python3 /opt/pxnfs/hold_release.py "${REST}" "${NAME}" "${dir}" "${v}" 2>&1 | tee -a /results/checks.txt | grep -q "^FAIL\|^Traceback" && fails=$((fails + 1))
done

FIO_MIB="${FIO_MIB:-128}"
: > /results/fio.txt
for v in ${NFS_VERSIONS}; do
  if [ "${FIO_MIB}" = "0" ]; then skip "${v} fio (--fio-mib 0)"; continue; fi
  mountpoint -q "/mnt/v${v}" || { skip "${v} fio (the mount failed)"; continue; }
  d="/mnt/v${v}/fio"; mkdir -p "${d}"
  # Direct I/O, so that what is verified came back from the node and not from the client's page cache.
  for job in "seq write 1M ${FIO_MIB}" "rand randwrite 4k 2"; do
    set -- ${job}
    if fio --name="$1" --directory="${d}" --rw="$2" --bs="$3" --size="${4}M" --direct=1 --ioengine=libaio --iodepth=8 --end_fsync=1 \
        --verify=crc32c --verify_fatal=1 --do_verify=1 --output-format=json --output="/results/fio-${v}-$1.json" >/dev/null 2>"/results/fio-${v}-$1.err"; then
      line=$(python3 - "/results/fio-${v}-$1.json" <<'PY'
import json, sys
text = open(sys.argv[1]).read()
job = json.loads(text[text.index("{"):])["jobs"][0]
print("write %.0f MiB/s %.0f IOPS, read back %.0f MiB/s %.0f IOPS" % (job["write"]["bw"] / 1024, job["write"]["iops"], job["read"]["bw"] / 1024, job["read"]["iops"]))
PY
)
      echo "${v} $1: ${line}" >> /results/fio.txt
      pass "${v} fio $1 ${4} MiB in $3 blocks, verified (${line})"
    else
      fail "${v} fio $1 ($(head -c 300 "/results/fio-${v}-$1.err" | tr '\n' ' '))"
    fi
  done
  rm -rf "${d}"
done

if [ "${SKIP_BUILD}" = "1" ]; then skip "4.2 build and git (--skip-build)"
elif ! mountpoint -q /mnt/v4.2; then skip "4.2 build and git (4.2 is not mounted: not in --versions, or its mount failed)"
else
  b=/mnt/v4.2/build
  mkdir -p "${b}"
  start=$(date +%s)
  if tar -xzf /opt/lua.tgz -C "${b}" && make -C "${b}/lua-5.4.6" -j4 linux >/results/build.log 2>&1 && [ "$("${b}/lua-5.4.6/src/lua" -e 'print(6*7)')" = "42" ]; then
    pass "4.2 untar-and-build lua ($(( $(date +%s) - start )) s)"
  else
    fail "4.2 untar-and-build lua (see build.log)"
  fi
  start=$(date +%s)
  if git clone -q --no-hardlinks -b pinned /opt/zlib.git "${b}/zlib" >/results/git.log 2>&1 && git -C "${b}/zlib" fsck --full --strict >>/results/git.log 2>&1 \
      && [ -z "$(git -C "${b}/zlib" status --porcelain)" ]; then
    pass "4.2 git clone and fsck zlib ($(( $(date +%s) - start )) s)"
    start=$(date +%s)
    if (cd "${b}/zlib" && ./configure && make -j4 && make test) >>/results/git.log 2>&1 && git -C "${b}/zlib" checkout -q -f v1.2.13 >>/results/git.log 2>&1; then
      pass "4.2 build, test, and checkout zlib ($(( $(date +%s) - start )) s)"
    else
      fail "4.2 build, test, and checkout zlib (see git.log)"
    fi
  else
    fail "4.2 git clone and fsck zlib (see git.log)"
  fi
fi

for v in ${NFS_VERSIONS}; do mountpoint -q "/mnt/v${v}" && umount "/mnt/v${v}"; done

if [ "${PJD_VERSION}" = "none" ]; then skip "pjdfstest (--pjd-version none)"; else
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

echo "checks: $(grep -c '^PASS' /results/checks.txt) passed, $(grep -c '^FAIL' /results/checks.txt) failed, $(grep -c '^SKIP' /results/checks.txt) skipped"
[ "${fails}" -eq 0 ] && exit 0 || exit 1
