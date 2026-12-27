#!/usr/bin/env bash
#
# The benchmark of NFS and SMB (archive/FILE_PROTOCOLS_PLAN.md FP17), one arm per call. The method is in bench/README.md.
#
#   bench/files.sh ARM            # the full measurement, on a quiet machine
#   bench/files.sh ARM --smoke    # minutes: proves that the arm works end to end; its numbers are void
#
# Arms, and what each can prove wrong:
#   sequential   H-F1, H-F2, H-F6: one large object written and read over S3, NFS 4.1, and encrypted SMB 3.1.1
#   random       H-F3: 4 KiB random writes with one COMMIT for each MiB; and the same writes synchronous
#   git          H-F4: git clone of a repository of 50,000 files, against knfsd on ext4
#   rename       H-F5: rename of a folder with 100,000 descendants
#   metadata     H-F7: single operations through Warden against the node
#   telemetry    FP14.4: the same operations before and after FP14.2, in Durable mode, with a second copy of the old build
#   regression   H-F0 and FP1.9: whole objects over S3, REST, RESP, WebSockets, and MCP, and search, against 0.6.0
#
# The first five run on a cluster of two controllers and three storage nodes, with Warden in front of the controller that is
# measured directly too. The last two start two builds anew for every round. Images are built on every pass and removed.
# Everything runs in containers of a compose project of its own, px-fp17-<run>, without published ports.
#
# Options:
#   --rounds N         rounds (each arm has its own default)
#   --paths LIST       of a cluster arm: s3-node, nfs-node, nfs-node-tls, smb-node, s3-warden, nfs-warden, smb-warden, knfsd
#   --groups LIST      of regression: durable-objects, durable-large, durable-search, memory-objects, memory-search (default: all)
#   --before REV       the old build of telemetry (default c6105b54) or regression (default v0.6.0)
#   --after REV        the new build of telemetry (default f771c1c2, the end of FP14.2) or regression (default: the working tree)
#   --max-load F       refuse to start above this load average per CPU (default 0.25)
#   --allow-busy       go on although the machine is busy; the results say that they are not valid
#   --out DIR --tag T  where the results go (default bench/results), and a word for their names
#   --keep             leave the stack running, and say how to remove it
#
# Exit codes: 0 done, 1 failed or with problems, 2 wrong usage or environment, 3 the machine is busy or short of memory.
#
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
COMMAND_LINE="bench/files.sh $*"
usage() { sed -n '3,/^set -euo/p' "${BASH_SOURCE[0]}" | sed '$d' | sed 's/^# \{0,1\}//'; }

ARM="${1:-}"
case "$ARM" in
  sequential|random|git|rename|metadata|telemetry|regression) shift ;;
  -h|--help) usage; exit 0 ;;
  *) usage; exit 2 ;;
esac
SMOKE=0; ALLOW_BUSY=0; KEEP=0; MAX_LOAD=0.25; ROUNDS=""; PATHS=""; BEFORE=""; AFTER=""; TAG=""; OUT_DIR="$HERE/results"
GROUPS_LIST="durable-objects,durable-large,durable-search,memory-objects,memory-search"
while [ $# -gt 0 ]; do
  case "$1" in
    --smoke) SMOKE=1; ALLOW_BUSY=1; shift ;;
    --allow-busy) ALLOW_BUSY=1; shift ;;
    --keep) KEEP=1; shift ;;
    --rounds) ROUNDS="$2"; shift 2 ;;
    --paths) PATHS="$2"; shift 2 ;;
    --groups) GROUPS_LIST="$2"; shift 2 ;;
    --before) BEFORE="$2"; shift 2 ;;
    --after) AFTER="$2"; shift 2 ;;
    --max-load) MAX_LOAD="$2"; shift 2 ;;
    --out) OUT_DIR="$2"; shift 2 ;;
    --tag) TAG="-$2"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1 (see --help)" >&2; exit 2 ;;
  esac
done

# ---- what each arm does -------------------------------------------------------------------------------------------
STACK=cluster
pick() { if [ "$SMOKE" -eq 1 ]; then echo "$2"; else echo "$1"; fi; }     # full, smoke
case "$ARM" in
  sequential) DEFAULT_ROUNDS="$(pick 5 2)"; SIZE="\"mib\":$(pick 1024 64)"
              DEFAULT_PATHS="s3-node,nfs-node,smb-node,nfs-node-tls,s3-warden,nfs-warden,smb-warden,knfsd" ;;
  random)     DEFAULT_ROUNDS="$(pick 5 2)"; SIZE="\"mib\":$(pick 256 32),\"seconds\":$(pick 60 5)"
              DEFAULT_PATHS="nfs-node,smb-node,nfs-node-tls,nfs-warden,smb-warden,knfsd" ;;
  git)        DEFAULT_ROUNDS="$(pick 3 2)"; SIZE="\"files\":$(pick 50000 300)"; DEFAULT_PATHS="nfs-node,knfsd" ;;
  rename)     DEFAULT_ROUNDS="$(pick 5 2)"; SIZE="\"files\":$(pick 100000 1000),\"repeat\":$(pick 5 2)"
              DEFAULT_PATHS="nfs-node,smb-node,nfs-warden,smb-warden" ;;
  metadata)   DEFAULT_ROUNDS="$(pick 5 2)"; SIZE="\"count\":$(pick 300 30)"
              DEFAULT_PATHS="nfs-node-tls,nfs-warden,nfs-node,smb-node,smb-warden,knfsd" ;;
  telemetry)  STACK=builds; DEFAULT_ROUNDS="$(pick 10 2)"; SIZE="\"count\":$(pick 100 20),\"turns\":$(pick 2 1)"; DEFAULT_PATHS=""
              : "${BEFORE:=c6105b54}" "${AFTER:=f771c1c2}" ;;
  regression) STACK=builds; DEFAULT_ROUNDS="$(pick 8 1)"; DEFAULT_PATHS=""
              WARMUP="$(pick 4 1)"; DURATION="$(pick 8 2)"; SCALE="$(pick 0.1 0.002)"; CONNECTIONS=16
              SIZE="\"warmup\":$WARMUP,\"duration\":$DURATION,\"scale\":$SCALE,\"connections\":$CONNECTIONS"
              : "${BEFORE:=v0.6.0}" ;;
esac
: "${ROUNDS:=$DEFAULT_ROUNDS}" "${PATHS:=$DEFAULT_PATHS}"
SERVERS="before before-again after after-off"
[ "$ARM" = regression ] && SERVERS="before before-again after"
json_list() { echo "$1" | tr ', ' '\n\n' | sed '/^$/d; s/.*/"&"/' | paste -sd, -; }
OPTIONS="{\"rounds\":$ROUNDS,$SIZE,\"paths\":[$(json_list "$PATHS")]"
[ "$ARM" = telemetry ] && OPTIONS="$OPTIONS,\"servers\":[$(json_list "$SERVERS")]"
[ "$ARM" = regression ] && OPTIONS="$OPTIONS,\"groups\":[$(json_list "$GROUPS_LIST")]"
OPTIONS="$OPTIONS}"
OBJECTS="rest-put-1k,rest-get-1k,rest-put-16m,rest-get-16m,s3-put-1k,s3-get-1k,s3-put-16m,s3-get-16m,value-size-1k,value-size-1m,ws-put-1k,ws-get-1k,mcp-put-1k,mcp-get-1k,rest-search"
LARGE_WRITES="rest-put-16m,s3-put-16m"
SEARCH="ft-search-text,ft-search-hybrid,ft-aggregate"
for group in $(echo "$GROUPS_LIST" | tr ',' ' '); do
  case "$group" in durable-objects|durable-large|durable-search|memory-objects|memory-search) ;; *) echo "Unknown group $group" >&2; exit 2 ;; esac
done

# ---- checks -------------------------------------------------------------------------------------------------------
for tool in docker git awk tar openssl; do command -v "$tool" >/dev/null || { echo "$tool is missing" >&2; exit 2; }; done
docker info >/dev/null 2>&1 || { echo "Docker does not answer" >&2; exit 2; }
for rev in $BEFORE $AFTER; do git -C "$ROOT" rev-parse --verify -q "$rev^{commit}" >/dev/null || { echo "No commit $rev" >&2; exit 2; }; done

RUN="$(date -u +%m%d%H%M%S)-$$"
PROJECT="px-fp17-$RUN"
LABEL="pepperx.bench.run=$RUN"

# The same limits as bench/scripts.sh, and for the same reasons (bench/README.md).
if [ "$(uname -s)" = Darwin ]; then HOST_CPUS="$(sysctl -n hw.ncpu)"; else HOST_CPUS="$(nproc)"; fi
load_average() { if [ -r /proc/loadavg ]; then cut -d' ' -f1 /proc/loadavg; else sysctl -n vm.loadavg | awk '{ print $2 }'; fi; }
container_cpu() {
  docker stats --no-stream --format '{{.Name}} {{.CPUPerc}}' 2>/dev/null \
    | awk -v own="$PROJECT-" 'index($1, own) != 1 { gsub("%", "", $2); sum += $2 } END { printf "%.0f", sum }'
}
host_cpu() {
  [ "$(uname -s)" = Darwin ] || { echo 0; return; }
  ps -A -o %cpu=,comm= | awk 'tolower($0) !~ /docker|virtualization/ { sum += $1 } END { printf "%.0f", sum }'
}
CONTAINERS_CPU=0; PROGRAMS_CPU=0
look() { CONTAINERS_CPU="$(container_cpu)"; PROGRAMS_CPU="$(host_cpu)"; }
busy_reason() { # of the last look
  if [ "$CONTAINERS_CPU" -gt 50 ]; then echo "other containers use $CONTAINERS_CPU% of a CPU (limit 50%)"
  elif [ "$PROGRAMS_CPU" -gt 200 ]; then echo "other programs use $PROGRAMS_CPU% of a CPU (limit 200%)"; fi
}
LOAD_START="$(load_average)"
look
BUSY="$(busy_reason)"
if awk -v l="$LOAD_START" -v c="$HOST_CPUS" -v m="$MAX_LOAD" 'BEGIN { exit !(l / c > m) }'; then BUSY="${BUSY:+$BUSY; }the load average is $LOAD_START on $HOST_CPUS CPUs"; fi
OTHER="$(docker ps --format '{{.Names}}' --filter label=pepperx.bench.run; docker ps --format '{{.Names}}' --filter 'name=^pepperx-bench-'; docker ps --format '{{.Names}}' --filter 'name=^px-fp17-')"
[ -n "$OTHER" ] && BUSY="${BUSY:+$BUSY; }another benchmark is running ($(echo "$OTHER" | tr '\n' ' '))"
if [ -n "$BUSY" ]; then
  echo "*** THE MACHINE IS BUSY: $BUSY"
  if [ "$ALLOW_BUSY" -eq 0 ]; then echo "*** Not started. Stop the other work, or pass --allow-busy for a run whose numbers do not count."; exit 3; fi
  echo "*** Going on because of --allow-busy or --smoke. The numbers of this run are worthless."
fi

# ---- work directory and clean-up ----------------------------------------------------------------------------------
WORK="$(cd "$(mktemp -d "${TMPDIR:-/tmp}/px-fp17.XXXXXX")" && pwd -P)"
mkdir -p "$WORK/rounds" "$WORK/certs" "$WORK/logs" "$OUT_DIR"
OUT_DIR="$(cd "$OUT_DIR" && pwd -P)"
: >"$WORK/rounds/problems.txt"; : >"$WORK/rounds/load.jsonl"; : >"$WORK/images"
fact() { echo "$1=$(echo "$2" | tr '\n' ' ' | sed 's/ *$//')" >>"$WORK/rounds/facts.txt"; }
problem() { echo "*** $1"; echo "$1" >>"$WORK/rounds/problems.txt"; }

CPUS="$(docker info --format '{{.NCPU}}')"
if [ "$CPUS" -ge 16 ]; then
  export BENCH_NODE_CPUS=0-3 BENCH_STORAGE_CPUS=4-6 BENCH_POSTGRES_CPUS=7-9 BENCH_WARDEN_CPUS=10-11 BENCH_CLIENT_CPUS="12-$(( CPUS - 1 ))"
else
  echo "==> note: Docker has $CPUS CPUs, too few to give each server its own (16)"
  all="0-$(( CPUS - 1 ))"
  export BENCH_NODE_CPUS="$all" BENCH_STORAGE_CPUS="$all" BENCH_POSTGRES_CPUS="$all" BENCH_WARDEN_CPUS="$all" BENCH_CLIENT_CPUS="$all"
fi
export BENCH_WORK="$WORK" BENCH_IMAGES="$PROJECT" BENCH_TELEMETRY=false BENCH_FILES=true BENCH_MODE=Durable BENCH_CONFIG=durable.json BENCH_NODE_MEMORY="$(pick 1536m 640m)"
[ "$ARM" = telemetry ] && BENCH_TELEMETRY=true
[ "$ARM" = regression ] && BENCH_FILES=false
BENCH_ADMIN_KEY="$(openssl rand -hex 24)"; BENCH_TOKEN_KEY="$(openssl rand -base64 32)"; BENCH_SECRET_KEY="$(openssl rand -base64 32)"
export BENCH_ADMIN_KEY BENCH_TOKEN_KEY BENCH_SECRET_KEY
compose() { docker compose -p "$PROJECT" -f "$HERE/files/compose.yaml" --profile "$STACK" "$@"; }

UP=0
down() {
  [ "$UP" -eq 1 ] || return 0
  # Unmount first: a mount whose server is gone hangs sync for all of Docker.
  compose exec -T client sh -c 'pkill -f arms.py; sleep 1; umount -f /mnt/bench || umount -l /mnt/bench' >/dev/null 2>&1 || true
  compose down -v --remove-orphans --timeout 20 >"$WORK/logs/down.log" 2>&1 || { echo "WARNING: compose project $PROJECT was not removed:"; tail -5 "$WORK/logs/down.log"; }
  UP=0
}
finish() {
  local status=$?
  trap - EXIT; trap '' INT TERM HUP
  set +e
  if [ "$KEEP" -eq 1 ] && [ "$UP" -eq 1 ]; then
    echo "==> kept. Remove it with: docker exec $PROJECT-client-1 umount -l /mnt/bench; docker stop $PROJECT-knfsd-1; docker ps -aq --filter label=com.docker.compose.project=$PROJECT | xargs docker rm -f -v; docker network rm ${PROJECT}_default; docker images -q --filter label=$LABEL | xargs docker rmi -f; rm -rf $WORK"
    exit "$status"
  fi
  down
  while read -r image; do docker image rm "$image" >/dev/null 2>&1; done <"$WORK/images"
  if [ "$status" -ne 0 ]; then echo "==> exit $status; logs in $WORK/logs"; rm -rf "$WORK"/context-* "$WORK/certs"; else rm -rf "$WORK"; fi
  exit "$status"
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM HUP
# Keep a Mac awake for as long as this script runs.
if command -v caffeinate >/dev/null 2>&1; then caffeinate -i -s -w $$ & fi

# ---- images -------------------------------------------------------------------------------------------------------
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
SOURCES=(src docker .dockerignore bench/scripts.Dockerfile)
COMMIT="$(git -C "$ROOT" rev-parse --short=8 HEAD)$([ -z "$(git -C "$ROOT" status --porcelain -- "${SOURCES[@]}" bench/files bench/files.sh)" ] || echo '+dirty')"
copy_worktree() { # target: the files git knows or would add
  mkdir -p "$1"
  (cd "$ROOT" && git ls-files -co --exclude-standard -- "${SOURCES[@]}" | while IFS= read -r f; do [ -f "$f" ] && printf '%s\n' "$f"; done | tar -cf - -T -) | tar -xf - -C "$1"
}
copy_commit() { mkdir -p "$2"; git -C "$ROOT" archive "$1" src docker .dockerignore | tar -xf - -C "$2"; }
# The builder of the current context, and --load: the default builder may be remote, and nothing is to be pushed.
BUILDER="$(docker context show)"
IMAGES=""
build() { # name dockerfile context
  echo "==> building $1"
  echo "$PROJECT-$1" >>"$WORK/images"
  docker buildx build --builder "$BUILDER" --load --label "$LABEL" -t "$PROJECT-$1" -f "$3/$2" "$3" >"$WORK/logs/build-$1.log" 2>&1 \
    || { tail -40 "$WORK/logs/build-$1.log"; exit 1; }
  IMAGES="$IMAGES$1=$(docker image inspect -f '{{.Id}}' "$PROJECT-$1") "
}
BUILD_START="$(date +%s)"
mkdir -p "$WORK/context-client"
cp "$HERE"/files/Dockerfile "$HERE"/files/knfsd.sh "$HERE"/files/*.py "$ROOT/tests/files/warden-nfs/tls_relay.py" "$WORK/context-client/"
build client Dockerfile "$WORK/context-client"
# No option goes past this one: when Docker runs out of memory, the kernel kills a process of any container, not only of these.
WANTED_MEMORY="$(pick 6144 4096)"
enough_memory() {
  local free
  free="$(docker run --rm --network none "$PROJECT-client" awk '/MemAvailable/ { printf "%d", $2 / 1024 }' /proc/meminfo)"
  [ "$free" -ge "$WANTED_MEMORY" ] && return 0
  echo "*** Docker has $free MiB of free memory, and this needs $WANTED_MEMORY. Stop other containers."
  return 1
}
enough_memory || exit 3
if [ "$STACK" = cluster ]; then
  copy_worktree "$WORK/context-tree"
  build node docker/server/Dockerfile "$WORK/context-tree"
  build storage docker/storage/Dockerfile "$WORK/context-tree"
  build warden docker/warden/server/Dockerfile "$WORK/context-tree"
  # A throwaway certificate, readable by the users the servers run as.
  openssl req -x509 -newkey rsa:2048 -sha256 -nodes -days 30 -subj /CN=files-bench -keyout "$WORK/certs/server.key" -out "$WORK/certs/server.pem" 2>/dev/null
  chmod 644 "$WORK/certs/server.key"
else
  copy_commit "$BEFORE" "$WORK/context-before"
  build before docker/server/Dockerfile "$WORK/context-before"
  if [ -n "$AFTER" ]; then copy_commit "$AFTER" "$WORK/context-after"; else copy_worktree "$WORK/context-after"; fi
  build after docker/server/Dockerfile "$WORK/context-after"
  if [ "$ARM" = regression ]; then copy_worktree "$WORK/context-load"; build load bench/scripts.Dockerfile "$WORK/context-load"; fi
fi
START="$(date +%s)"
echo "==> images built in $(( START - BUILD_START )) s"

fact arm "$ARM"
fact smoke "$SMOKE"
fact busy "$BUSY"
fact command "$COMMAND_LINE"
fact options "$OPTIONS"
fact commit "$COMMIT"
[ -n "$BEFORE" ] && fact before "$BEFORE ($(git -C "$ROOT" rev-parse --short=8 "$BEFORE^{commit}"))"
[ "$STACK" = builds ] && fact after "$(if [ -n "$AFTER" ]; then echo "$AFTER ($(git -C "$ROOT" rev-parse --short=8 "$AFTER^{commit}"))"; else echo "$COMMIT"; fi)"
fact host "$(uname -srm); $(sysctl -n machdep.cpu.brand_string 2>/dev/null || grep -m1 'model name' /proc/cpuinfo | cut -d: -f2); $HOST_CPUS CPUs; $(sw_vers -productVersion 2>/dev/null || true)"
fact docker "$(docker info --format '{{.OperatingSystem}} {{.ServerVersion}}, kernel {{.KernelVersion}}, {{.NCPU}} CPUs, {{.MemTotal}} bytes')"
fact images "$IMAGES"
fact cpus "node $BENCH_NODE_CPUS, storage and second node $BENCH_STORAGE_CPUS, postgres $BENCH_POSTGRES_CPUS, warden $BENCH_WARDEN_CPUS, client $BENCH_CLIENT_CPUS"

# ---- rounds -------------------------------------------------------------------------------------------------------
up() { # service...
  UP=1
  compose up -d --wait "$@" >"$WORK/logs/up.log" 2>&1 && return 0
  tail -5 "$WORK/logs/up.log"
  for service in "$@"; do compose logs --no-color --tail 200 "$service" >"$WORK/logs/$service.log" 2>&1 || true; done
  return 1
}
record_load() { # round, when
  local free disk stalled
  free="$(compose exec -T client awk '/MemAvailable/ { printf "%d", $2 / 1024 }' /proc/meminfo </dev/null 2>/dev/null || echo 0)"
  disk="$(compose exec -T client df -Pm /scratch </dev/null 2>/dev/null | awk 'NR == 2 { printf "%d", $4 / 1024 }')"
  # The share of the last minute in which every program of Docker's machine waited for memory.
  stalled="$(compose exec -T client awk '/^full/ { sub("avg60=", "", $3); printf "%d", $3 }' /proc/pressure/memory </dev/null 2>/dev/null || echo 0)"
  if [ "${stalled:-0}" -gt 5 ]; then
    if [ "$ALLOW_BUSY" -eq 0 ]; then problem "round $1 on a busy machine: Docker stood still for lack of memory $stalled% of a minute"; else echo "*** round $1: Docker stood still for lack of memory $stalled% of a minute"; fi
  fi
  echo "{\"Round\":\"$1\",\"When\":\"$2\",\"LoadAverage\":$(load_average),\"OtherContainersCpuPercent\":$CONTAINERS_CPU,\"OtherProgramsCpuPercent\":$PROGRAMS_CPU,\"DockerFreeMemoryMiB\":${free:-0},\"DockerFreeDiskGiB\":${disk:-0},\"MemoryStallPercent\":${stalled:-0}}" >>"$WORK/rounds/load.jsonl"
  if [ "${disk:-0}" -lt 15 ]; then problem "round $1: Docker has only ${disk:-0} GiB of disk left"; exit 1; fi
}
before_round() { # round: waits up to 5 minutes for a quiet machine
  local waited=0
  look
  # The servers of the builds stack start anew for each round.
  if [ "$STACK" = builds ] && ! enough_memory; then problem "round $1: not enough memory"; exit 3; fi
  if [ "$ALLOW_BUSY" -eq 0 ]; then
    while [ -n "$(busy_reason)" ] && [ "$waited" -lt 300 ]; do echo "==> waiting: $(busy_reason)"; sleep 15; waited=$(( waited + 15 )); look; done
  fi
  if [ -n "$(busy_reason)" ]; then
    if [ "$ALLOW_BUSY" -eq 0 ]; then problem "round $1 ran on a busy machine: $(busy_reason)"; else echo "*** round $1 runs on a busy machine: $(busy_reason)"; fi
  fi
}
after_round() { # round: work that came in the middle of it counts too
  look; record_load "$1" after
  if [ "$ALLOW_BUSY" -eq 0 ] && [ -n "$(busy_reason)" ]; then problem "round $1 ended on a busy machine: $(busy_reason)"; fi
}
FAILED=0
failed() { # round, what
  problem "round $1: $2"
  FAILED=$(( FAILED + 1 ))
  if [ "$FAILED" -ge 3 ]; then echo "*** three rounds failed: giving up"; return 1; fi
}
measure() { # round: the client's part of an arm
  compose exec -T client python3 /bench/arms.py "$ARM" --round "$1" --options "$OPTIONS" </dev/null
}
rounds_of() { seq 1 "$ROUNDS"; }

cluster_rounds() {
  echo "==> starting the cluster"
  up postgres storage-1 storage-2 storage-3 node-a node-b warden knfsd client || return 1
  compose exec -T client python3 /bench/arms.py setup </dev/null || return 1
  local r
  for r in $(rounds_of); do
    before_round "$r"; record_load "$r" before
    echo "==> $ARM round $r of $ROUNDS"
    measure "$r" || failed "$r" "had problems" || break
    after_round "$r"
  done
  for r in node-a warden; do compose logs --no-color "$r" >"$WORK/logs/$r.log" 2>&1 || true; done
}
telemetry_rounds() {
  local r
  for r in $(rounds_of); do
    before_round "$r"
    echo "==> telemetry round $r of $ROUNDS: starting servers"
    # shellcheck disable=SC2086
    if up postgres otel client $SERVERS && compose exec -T client python3 /bench/arms.py setup-build $SERVERS </dev/null; then
      record_load "$r" before
      measure "$r" || failed "$r" "had problems" || break
      after_round "$r"
    else
      failed "$r" "the servers did not start" || break
    fi
    [ "$KEEP" -eq 1 ] && [ "$r" -eq "$ROUNDS" ] || down
  done
}
regression_rounds() {
  local r group workloads warmup duration server address name
  for r in $(rounds_of); do
    for group in $(echo "$GROUPS_LIST" | tr ',' ' '); do
      name="$group round $r"
      before_round "$name"
      case "$group" in memory-*) export BENCH_MODE=Memory BENCH_CONFIG=memory.json ;; *) export BENCH_MODE=Durable BENCH_CONFIG=durable.json ;; esac
      # Apart, because the harness empties a node after an object workload, and the search ones share their documents.
      # Writes of 16 MiB in Durable mode have a stack of their own and are short: they put a gigabyte a second on the disk.
      warmup="$WARMUP"; duration="$DURATION"
      case "$group" in
        *-search) workloads="$SEARCH" ;;
        durable-large) workloads="$LARGE_WRITES"; warmup=1; duration="$(pick 4 2)" ;;
        durable-objects) workloads="$(echo "$OBJECTS" | sed 's/[a-z0-9]*-put-16m,//g')" ;;
        *) workloads="$OBJECTS" ;;
      esac
      echo "==> $name of $ROUNDS: starting servers"
      # shellcheck disable=SC2086
      if up postgres client $SERVERS; then
        record_load "$name" before
        local arms=()
        for server in $SERVERS; do
          # Addresses and not names: Docker's name server gives up now and then under load.
          address="$(docker inspect -f '{{range .NetworkSettings.Networks}}{{.IPAddress}}{{end}}' "$(compose ps -q "$server")")"
          arms+=(--arm "name=$server;resp=$address:6379;rest=http://$address:8000;s3=http://$address:8001;ws=ws://$address:8002/;mcp=http://$address:8003/mcp"
                 --container "$server=$(compose ps -q --no-trunc "$server")")
        done
        compose run --rm -T --no-deps --user "$(id -u):$(id -g)" load --mode scripts --group "$group" --round "$r" --workload "$workloads" "${arms[@]}" \
          --cgroup-root /host-cgroup --sync --warmup "$warmup" --duration "$duration" --connections "$CONNECTIONS" --scale "$SCALE" \
          --results "/rounds/round-$group-$(printf '%03d' "$r").json" </dev/null || failed "$name" "had problems" || return 0
        after_round "$name"
      else
        failed "$name" "the servers did not start" || return 0
      fi
      down
    done
  done
}

case "$ARM" in
  telemetry) telemetry_rounds ;;
  regression) regression_rounds ;;
  *) cluster_rounds || problem "the cluster did not start" ;;
esac

STATUS=0
fact elapsed "$(( $(date +%s) - START ))"
NAME="files-$COMMIT-$ARM$TAG$([ "$SMOKE" -eq 1 ] && echo -smoke || true)-$STAMP.json"
echo "==> $ARM: $(( $(date +%s) - START )) s after the builds"
docker run --rm --network none --user "$(id -u):$(id -g)" -v "$WORK/rounds:/rounds" "$PROJECT-client" python3 /bench/report.py /rounds /rounds/report.out || STATUS=1
cp "$WORK/rounds/report.out" "$OUT_DIR/$NAME"
echo "==> results: $OUT_DIR/$NAME"
exit "$STATUS"
