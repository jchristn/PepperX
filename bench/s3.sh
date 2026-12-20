#!/usr/bin/env bash
#
# The S3 benchmark (S3_IMPROVEMENTS_PLAN.md S27): PepperX's S3 endpoint before and after the S3 plan, direct to a
# node and through Warden, on this host. It builds the node and Warden from the working tree ("after") and from a
# baseline commit ("before", default 4f7d1814, the last commit before any S3 plan item), starts every process
# natively on 127.0.0.1 with nodes in Durable mode on a private PostgreSQL container, provisions a Warden tenant
# credential, runs Test.Performance --mode s3 in three groups, and stops everything it started.
#
#   bench/s3.sh                                   # defaults: 1024 MiB objects, 3 runs, 1 small-object worker (about 15 minutes)
#   bench/s3.sh --large-mib 256 --runs 1          # a quick look
#   bench/s3.sh --groups core -- --workload get-large
#
# Groups (each one harness run and one results file, bench/results/s3-<commit>-<group>-<stamp>.json):
#   core       after-direct, before-direct, after-warden, before-warden: every workload except put-large-chunksig
#   checksum   after-direct and after-nochecksum (S3.DefaultChecksumAlgorithm None): put-large, put-small-new
#   chunksig   authenticated nodes: after-auth (VerifyChunkSignatures true), after-auth-noverify, before-auth:
#              put-large-chunksig and put-large
#
# Options before "--":
#   --baseline REV     the "before" commit (default 4f7d1814)
#   --large-mib N      large object size (default 1024)
#   --runs N           runs per workload and arm; the median by throughput is reported (default 3)
#   --workers N        small-object workers (default 1: the conditional-write hypothesis is about latency)
#   --warmup S         small-object warmup seconds (default 2)
#   --duration S       small-object measured seconds (default 8)
#   --groups LIST      comma-separated groups (default core,checksum,chunksig)
#   --pg-port N        host port of the private PostgreSQL container (default 55427)
#   --port-base N      first of the ports the nodes and Wardens listen on, 100 in all (default 27700)
#   --tag TEXT         added to the results file names
#   --keep             leave the processes and PostgreSQL running (their PIDs are in the work directory)
# Everything after "--" goes to every Test.Performance run (see its --help).
#
# Every PID is recorded in a private work directory (mktemp -d) and only those processes are stopped. Nothing is
# killed by name. Needs dotnet, docker, curl, python3, and about 4 times --large-mib of free memory.
#
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"

BASELINE="4f7d1814"
LARGE_MIB=1024
RUNS=3
WORKERS=1
WARMUP=2
DURATION=8
GROUPS_LIST="core,checksum,chunksig"
PG_PORT=55427
PORT_BASE=27700
TAG=""
KEEP=0
while [ $# -gt 0 ]; do
  case "$1" in
    --baseline) BASELINE="$2"; shift 2 ;;
    --large-mib) LARGE_MIB="$2"; shift 2 ;;
    --runs) RUNS="$2"; shift 2 ;;
    --workers) WORKERS="$2"; shift 2 ;;
    --warmup) WARMUP="$2"; shift 2 ;;
    --duration) DURATION="$2"; shift 2 ;;
    --groups) GROUPS_LIST="$2"; shift 2 ;;
    --pg-port) PG_PORT="$2"; shift 2 ;;
    --port-base) PORT_BASE="$2"; shift 2 ;;
    --tag) TAG="-$2"; shift 2 ;;
    --keep) KEEP=1; shift ;;
    --) shift; break ;;
    -h|--help) sed -n '2,33p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
HARNESS_ARGS=("$@")

# The physical path (pwd -P): on macOS TMPDIR is under /var, a link to /private/var, and a restore of the baseline
# from the linked path dropped its project reference to PepperX.Core (the "before" build then failed, S31).
WORK="$(cd "$(mktemp -d "${TMPDIR:-/tmp}/pepperx-s3bench.XXXXXX")" && pwd -P)"
PG_NAME="pepperx-s3bench-$$"
echo "==> work directory $WORK"

stop_all() {
  if [ "$KEEP" -eq 1 ]; then
    echo "==> --keep: processes left running (PIDs in $WORK/pids), PostgreSQL container $PG_NAME"
    return
  fi
  for f in "$WORK"/pids/*.pid; do
    [ -f "$f" ] || continue
    pid="$(cat "$f")"
    kill "$pid" 2>/dev/null || true
  done
  for _ in $(seq 1 20); do
    alive=0
    for f in "$WORK"/pids/*.pid; do [ -f "$f" ] && kill -0 "$(cat "$f")" 2>/dev/null && alive=1; done
    [ "$alive" -eq 0 ] && break
    sleep 0.5
  done
  for f in "$WORK"/pids/*.pid; do
    [ -f "$f" ] || continue
    pid="$(cat "$f")"
    kill -9 "$pid" 2>/dev/null || true
  done
  docker rm -f "$PG_NAME" >/dev/null 2>&1 || true
}
trap stop_all EXIT
mkdir -p "$WORK/pids" "$WORK/logs"

# ---- builds -----------------------------------------------------------------------------------------------------
BASE_REV="$(git -C "$ROOT" rev-parse --short "$BASELINE")"
HEAD_REV="$(git -C "$ROOT" rev-parse --short HEAD)$(git -C "$ROOT" diff --quiet HEAD -- src || echo '+dirty')"
echo "==> building after ($HEAD_REV) and before ($BASE_REV)"
mkdir -p "$WORK/base"
git -C "$ROOT" archive "$BASELINE" src | tar -x -C "$WORK/base"
build() { dotnet build "$1" -c Release -v q -nologo -clp:ErrorsOnly -o "$2" >"$WORK/logs/build-$(basename "$2").log" 2>&1 || { cat "$WORK/logs/build-$(basename "$2").log"; exit 1; }; }
build "$ROOT/src/PepperX.Server/PepperX.Server.csproj" "$WORK/bin/after-node"
build "$ROOT/src/PepperX.Warden.Server/PepperX.Warden.Server.csproj" "$WORK/bin/after-warden"
build "$WORK/base/src/PepperX.Server/PepperX.Server.csproj" "$WORK/bin/before-node"
build "$WORK/base/src/PepperX.Warden.Server/PepperX.Warden.Server.csproj" "$WORK/bin/before-warden"
build "$ROOT/src/Test.Performance/Test.Performance.csproj" "$WORK/bin/harness"

# ---- PostgreSQL -------------------------------------------------------------------------------------------------
echo "==> PostgreSQL 17 on 127.0.0.1:$PG_PORT ($PG_NAME)"
docker run -d --rm --name "$PG_NAME" -e POSTGRES_USER=pepperx_test -e POSTGRES_PASSWORD=pepperx_test \
  -p "127.0.0.1:$PG_PORT:5432" postgres:17 -c max_connections=300 >/dev/null
for _ in $(seq 1 60); do docker exec "$PG_NAME" pg_isready -U pepperx_test >/dev/null 2>&1 && break; sleep 1; done
sleep 1

# Provisioning for a Warden: a tenant user and its credential, both granted TenantAdmin, on the bootstrap tenant.
cat >"$WORK/provision.py" <<'PY'
import json, sys, urllib.request
base = sys.argv[1]
def call(method, path, body=None):
    req = urllib.request.Request(base + path, method=method, data=None if body is None else json.dumps(body).encode(),
                                 headers={"x-api-key": "s3bench-admin", "Content-Type": "application/json"})
    with urllib.request.urlopen(req) as r:
        return json.loads(r.read() or b"{}")
tenants = call("GET", "/v1.0/tenants")
tenant = next(t for t in tenants["objects"] if t["name"] == "default")["id"]
user = call("PUT", f"/v1.0/tenants/{tenant}/users", {"firstName": "S3", "lastName": "Bench", "email": "s3bench@example.com", "password": "s3bench-password-1"})
call("PUT", f"/v1.0/tenants/{tenant}/userroleassignments", {"userId": user["id"], "roleName": "TenantAdmin", "resourceScope": "Tenant"})
cred = call("PUT", f"/v1.0/tenants/{tenant}/credentials", {"userId": user["id"], "name": "s3bench", "authMode": "Hybrid"})
call("PUT", f"/v1.0/tenants/{tenant}/credentialscopeassignments", {"credentialId": cred["credential"]["id"], "roleName": "TenantAdmin", "resourceScope": "Tenant"})
print(cred["credential"]["accessKey"], cred["secretKey"])
PY

# ---- processes --------------------------------------------------------------------------------------------------
# start_node NAME BUILD ANONYMOUS INDEX [ENV=VALUE ...]: REST on PORT_BASE+INDEX*10, S3 on +1.
start_node() {
  local name="$1" build="$2" anon="$3" index="$4"; shift 4
  local rest=$((PORT_BASE + index * 10)) s3=$((PORT_BASE + index * 10 + 1)) dir="$WORK/$name"
  mkdir -p "$dir/extents" "$dir/extents-volume"
  docker exec "$PG_NAME" psql -q -U pepperx_test -d postgres -c "CREATE DATABASE \"s3b_${name//-/_}\"" >/dev/null
  python3 - "$dir/pepperx.json" "$PG_PORT" "s3b_${name//-/_}" "$dir/extents" "$rest" "$s3" "$anon" <<'PY'
import json, sys
path, pg, db, root, rest, s3, anon = sys.argv[1:]
off = {"Enabled": False}
json.dump({
  "Logging": {"ConsoleLogging": True, "FileLogging": False, "MinimumSeverity": "Warn"},
  "Database": {"Type": "Postgresql", "Hostname": "127.0.0.1", "Port": int(pg), "DatabaseName": db,
               "Username": "pepperx_test", "Password": "pepperx_test", "MaxPoolSize": 100},
  # No Driver: a build from before the storage nodes takes Disk, a newer one hosts a storage node with one copy.
  "Storage": {"Disk": {"RootDirectory": root}, "Distributed": {"InProcessStorageNode": {"Volumes": [{"Path": root + "-volume"}]}}, "VerifyChecksumOnRead": False, "MaxObjectBytes": 5368709120},
  "Rest": {"Enabled": True, "Hostname": "127.0.0.1", "Port": int(rest)},
  "S3": {"Enabled": True, "Hostname": "127.0.0.1", "Port": int(s3), "Region": "us-west-1",
         "AllowAnonymous": anon == "1", "StaticAccessKey": "pepperx", "StaticSecretKey": "pepperx"},
  "Resp": off, "Websocket": off,
  "Mcp": {"Enabled": False}
}, open(path, "w"), indent=2)
PY
  # exec, so the recorded PID is the server's own (the harness samples its working set and stop_all kills it).
  (cd "$dir" && exec env PEPPERX_SETTINGS_FILE="$dir/pepperx.json" PEPPERX_MODE=durable "$@" \
    dotnet "$WORK/bin/$build/PepperX.Server.dll" >"$WORK/logs/$name.log" 2>&1) &
  echo $! >"$WORK/pids/$name.pid"
  for _ in $(seq 1 120); do
    curl -sS -o /dev/null "http://127.0.0.1:$rest/" 2>/dev/null && break
    kill -0 "$(cat "$WORK/pids/$name.pid")" 2>/dev/null || { echo "$name exited:"; tail -20 "$WORK/logs/$name.log"; exit 1; }
    sleep 0.5
  done
  echo "  $name ($build) pid $(cat "$WORK/pids/$name.pid"): rest $rest, s3 $s3, anonymous $anon $*"
  eval "PID_${name//-/_}=$(cat "$WORK/pids/$name.pid"); S3_${name//-/_}=$s3"
}

# start_warden NAME BUILD NODE_INDEX INDEX: management on PORT_BASE+INDEX*10, REST +1, S3 +2.
start_warden() {
  local name="$1" build="$2" node="$3" index="$4"
  local mgmt=$((PORT_BASE + index * 10)) rest=$((PORT_BASE + index * 10 + 1)) s3=$((PORT_BASE + index * 10 + 2)) dir="$WORK/$name"
  local nrest=$((PORT_BASE + node * 10)) ns3=$((PORT_BASE + node * 10 + 1))
  mkdir -p "$dir"
  python3 - "$dir/warden.json" "$mgmt" "$rest" "$s3" "$nrest" "$ns3" "$((PORT_BASE + 99))" <<'PY'
import base64, json, os, sys
path, mgmt, rest, s3, nrest, ns3, unused = sys.argv[1:]
key = lambda: base64.b64encode(os.urandom(32)).decode()
off = {"enabled": False, "hostname": "127.0.0.1", "port": int(unused)}
json.dump({
  "management": {"hostname": "127.0.0.1", "port": int(mgmt), "ssl": False, "corsOrigins": ["*"]},
  "dataPlane": {
    "rest": {"enabled": True, "hostname": "127.0.0.1", "port": int(rest), "ssl": False},
    "s3": {"enabled": True, "hostname": "127.0.0.1", "port": int(s3), "ssl": False},
    "websockets": off, "mcpHttp": off, "mcpTcp": off, "resp": off},
  "backend": {"nodeHostname": "127.0.0.1", "restPort": int(nrest), "s3Port": int(ns3), "websocketsPort": int(unused),
              "mcpHttpPort": int(unused), "mcpTcpPort": int(unused), "respPort": int(unused), "requestTimeoutMs": 300000},
  "auth": {"tokenEncryptionKey": key(), "secretEncryptionKey": key()},
  "logging": {"consoleLogging": True, "fileLogging": False, "minimumSeverity": "Warn"}
}, open(path, "w"), indent=2)
PY
  (cd "$dir" && exec env PEPPERX_WARDEN_SETTINGS_FILE="$dir/warden.json" PEPPERX_WARDEN_ADMIN_API_KEY=s3bench-admin \
    dotnet "$WORK/bin/$build/PepperX.Warden.dll" >"$WORK/logs/$name.log" 2>&1) &
  echo $! >"$WORK/pids/$name.pid"
  for _ in $(seq 1 120); do
    curl -fsS -o /dev/null -H "x-api-key: s3bench-admin" "http://127.0.0.1:$mgmt/v1.0/whoami" 2>/dev/null && break
    kill -0 "$(cat "$WORK/pids/$name.pid")" 2>/dev/null || { echo "$name exited:"; tail -20 "$WORK/logs/$name.log"; exit 1; }
    sleep 0.5
  done
  read -r AK SK < <(python3 "$WORK/provision.py" "http://127.0.0.1:$mgmt")
  # Ready only once its node is healthy (the first health check runs a few seconds after start).
  for _ in $(seq 1 60); do
    curl -fsS -o /dev/null "http://127.0.0.1:$mgmt/v1.0/api/ready" 2>/dev/null && break
    sleep 0.5
  done
  curl -fsS -o /dev/null "http://127.0.0.1:$mgmt/v1.0/api/ready" || { echo "$name is not ready:"; curl -sS "http://127.0.0.1:$mgmt/v1.0/api/ready"; exit 1; }
  echo "  $name ($build) pid $(cat "$WORK/pids/$name.pid"): management $mgmt, s3 $s3, in front of node index $node"
  eval "PID_${name//-/_}=$(cat "$WORK/pids/$name.pid"); S3_${name//-/_}=$s3; AK_${name//-/_}=$AK; SK_${name//-/_}=$SK"
}

has_group() { case ",$GROUPS_LIST," in *",$1,"*) return 0 ;; *) return 1 ;; esac; }

echo "==> starting processes"
if has_group core || has_group checksum; then start_node after-direct after-node 1 0; fi
if has_group core; then
  start_node before-direct before-node 1 1
  start_node after-wnode after-node 1 2
  start_node before-wnode before-node 1 3
  start_warden after-warden after-warden 2 4
  start_warden before-warden before-warden 3 5
fi
if has_group checksum; then start_node after-nochecksum after-node 1 6 PEPPERX_S3_DEFAULT_CHECKSUM_ALGORITHM=None; fi
if has_group chunksig; then
  start_node after-auth after-node 0 7 PEPPERX_S3_VERIFY_CHUNK_SIGNATURES=true
  start_node after-auth-noverify after-node 0 8 PEPPERX_S3_VERIFY_CHUNK_SIGNATURES=false
  start_node before-auth before-node 0 9
fi

STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
HOST_DESC="$(uname -srm); $(sysctl -n machdep.cpu.brand_string 2>/dev/null || grep -m1 'model name' /proc/cpuinfo | cut -d: -f2); $(sysctl -n hw.ncpu 2>/dev/null || nproc) CPUs; $(( $(sysctl -n hw.memsize 2>/dev/null || echo 0) / 1073741824 )) GiB; $(sw_vers -productName 2>/dev/null) $(sw_vers -productVersion 2>/dev/null); dotnet $(dotnet --version)"
CONFIG_DESC="native processes on 127.0.0.1; nodes Durable (Disk extents under $WORK, PostgreSQL 17 in Docker on 127.0.0.1:$PG_PORT), RESP/WebSockets/MCP off, log level Warn; Warden on SQLite with defaults (shared state, request history, key cache) and RESP/WebSockets/MCP off; raw SigV4 requests with UNSIGNED-PAYLOAD"

run_group() {
  local group="$1"; shift
  local out="$ROOT/bench/results/s3-${HEAD_REV}${TAG}-${group}-${STAMP}.json"
  echo "==> group $group"
  BENCH_COMMIT="$HEAD_REV" BENCH_BASELINE="$BASE_REV" BENCH_HOST="$HOST_DESC" BENCH_CONFIG="$CONFIG_DESC; group $group" \
    dotnet "$WORK/bin/harness/Test.Performance.dll" --mode s3 "$@" \
    --s3-large-mib "$LARGE_MIB" --runs "$RUNS" --connections "$WORKERS" --warmup "$WARMUP" --duration "$DURATION" \
    --results "$out" "${HARNESS_ARGS[@]+"${HARNESS_ARGS[@]}"}" || echo "  (group $group exited non-zero: errors above the threshold)"
  echo "==> results: ${out#$ROOT/}"
}

if has_group core; then
  run_group core \
    --arm "name=after-direct;s3=http://127.0.0.1:$S3_after_direct;pid=node:$PID_after_direct" \
    --arm "name=before-direct;s3=http://127.0.0.1:$S3_before_direct;pid=node:$PID_before_direct" \
    --arm "name=after-warden;s3=http://127.0.0.1:$S3_after_warden;key=$AK_after_warden;secret=$SK_after_warden;pid=node:$PID_after_wnode,warden:$PID_after_warden" \
    --arm "name=before-warden;s3=http://127.0.0.1:$S3_before_warden;key=$AK_before_warden;secret=$SK_before_warden;pid=node:$PID_before_wnode,warden:$PID_before_warden" \
    --workload get-large,put-large,put-large-crc32,put-large-crc32c,put-large-crc64nvme,put-large-sha1,put-large-sha256,put-small-new,put-small-new-ifnonematch,put-small-overwrite,put-small-overwrite-ifmatch,multipart,multipart-crc32
fi
if has_group checksum; then
  run_group checksum \
    --arm "name=after-direct;s3=http://127.0.0.1:$S3_after_direct;pid=node:$PID_after_direct" \
    --arm "name=after-nochecksum;s3=http://127.0.0.1:$S3_after_nochecksum;pid=node:$PID_after_nochecksum" \
    --workload put-large,put-small-new
fi
if has_group chunksig; then
  run_group chunksig \
    --arm "name=after-auth;s3=http://127.0.0.1:$S3_after_auth;pid=node:$PID_after_auth" \
    --arm "name=after-auth-noverify;s3=http://127.0.0.1:$S3_after_auth_noverify;pid=node:$PID_after_auth_noverify" \
    --arm "name=before-auth;s3=http://127.0.0.1:$S3_before_auth;pid=node:$PID_before_auth" \
    --workload put-large,put-large-chunksig
fi
