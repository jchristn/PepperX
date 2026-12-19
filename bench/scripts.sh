#!/usr/bin/env bash
#
# The full pass takes hours and is not part of normal work or of a release: tests show that scripts work. See bench/README.md.
#
# The benchmark of Lua scripts (archive/EVAL_SUPPORT_PLAN.md E13): one unattended pass that measures every performance target of
# the plan and writes one JSON file and one Markdown summary to bench/results/. The method is in bench/README.md.
#
#   bench/scripts.sh                    # the full pass, on a quiet machine
#   bench/scripts.sh --plan             # print what it would do and how long that takes, and do nothing
#   bench/scripts.sh --smoke            # seconds instead of hours: proves that everything works, its numbers are void
#   bench/scripts.sh --groups memory-scripts,durable-roundtrips
#
# It builds the images first, always: PepperX from a baseline commit ("before") and from this branch ("after"), and the
# load generator. It starts its own containers, volumes, and network, whose names begin with ppx-e13-<run>-, and removes
# them and the images at the end, also after an error or Ctrl-C. It touches nothing else and never prunes. The base
# images (redis, postgres, dotnet) and Docker's build cache stay.
#
# It refuses to start while the machine is busy, and waits before a round when something else uses the CPU.
#
# Groups (a round is one launch of fresh servers; every workload runs on every arm of its group in each round):
#   memory-scripts      shared, exclusive (Resp.Scripting.SharedPathEnabled false), redis (redis:8.12.1)
#   durable-scripts     after (Durable mode on PostgreSQL 17; not compared with Redis)
#   durable-roundtrips  after behind a proxy that counts the round trips to PostgreSQL
#   memory-regression   before, before-again (the same image: the noise), after (scripting on, unused), after-off
#   durable-regression  the same four in Durable mode
#
# Options:
#   --groups LIST               comma-separated groups (default: all)
#   --baseline REV              the build before scripting (default 6725076a, the last commit of main without it)
#   --candidate REV|worktree    the build to judge (default HEAD; worktree takes uncommitted changes too)
#   --rounds N                  rounds of the two script groups (default 7)
#   --regression-rounds N       rounds of the two regression groups (default 12)
#   --max-regression-rounds N   more rounds, up to N, for workloads whose 95% interval is still wider than +-1% (default 30)
#   --warmup S --duration S     seconds before and during each measurement (default 4 and 8)
#   --connections N --scale F   as in Test.Performance (default 50 and 0.1)
#   --cores N --memory MIB      for each server (default 4 and 1536)
#   --regression-workloads LIST, --durable-regression-workloads LIST   other ordinary workloads than the default ones
#   --max-load F                refuse to start above this load average per CPU (default 0.25)
#   --allow-busy                go on although the machine is busy; the results say that they are not valid
#   --out DIR --tag TEXT        where the results go (default bench/results), and a word for their names
#
# Exit codes: 0 done, 1 failed, 2 wrong usage or environment, 3 the machine is busy.
#
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
COMMAND_LINE="bench/scripts.sh $*"

# The wait before a round ends after this many seconds; the round then counts as disturbed.
QUIET_WAIT=300
REDIS_IMAGE="redis:8.12.1"
PG_IMAGE="postgres:17"

ALL_GROUPS="memory-scripts,durable-scripts,durable-roundtrips,memory-regression,durable-regression"
GROUPS_LIST="$ALL_GROUPS"
BASELINE="6725076a"
CANDIDATE="HEAD"
ROUNDS=7
REG_ROUNDS=12
REG_MAX=30
WARMUP=4
DURATION=8
CONNECTIONS=50
SCALE=0.1
CORES=4
MEMORY=1536
CALLS=500
MAX_LOAD=0.25
MAX_CONTAINER_CPU=50
MAX_HOST_CPU=200
ALLOW_BUSY=0
PLAN_ONLY=0
SMOKE=0
OUT_DIR="$HERE/results"
TAG=""
NEIGHBORS="script-neighbor-idle,script-neighbor-shared,script-neighbor-exclusive,script-neighbor-other-db"
MEMORY_SCRIPTS="script-cad-evalsha,script-cad-eval,script-cad-fcall,script-cad-mismatch,script-token-bucket,script-bullmq,script-compute,$NEIGHBORS"
DURABLE_SCRIPTS="script-cad-evalsha,script-cad-eval,script-cad-fcall,script-token-bucket,script-bullmq,script-cmds-5,multi-cmds-5,script-cmds-20,multi-cmds-20,$NEIGHBORS"
REG_WORKLOADS="get-set-small,pipeline-16,hash-session,incr-hot-key,multi-exec,zset-leaderboard,rest-command,rest-put-1k,s3-put-1k"
REG_DURABLE_WORKLOADS="get-set-small,hash-session,multi-exec,rest-put-1k,s3-put-1k"

usage() { sed -n '3,/^set -euo/p' "${BASH_SOURCE[0]}" | sed '$d' | sed 's/^# \{0,1\}//'; }
while [ $# -gt 0 ]; do
  case "$1" in
    --groups) GROUPS_LIST="$2"; shift 2 ;;
    --baseline) BASELINE="$2"; shift 2 ;;
    --candidate) CANDIDATE="$2"; shift 2 ;;
    --rounds) ROUNDS="$2"; shift 2 ;;
    --regression-rounds) REG_ROUNDS="$2"; shift 2 ;;
    --max-regression-rounds) REG_MAX="$2"; shift 2 ;;
    --warmup) WARMUP="$2"; shift 2 ;;
    --duration) DURATION="$2"; shift 2 ;;
    --connections) CONNECTIONS="$2"; shift 2 ;;
    --scale) SCALE="$2"; shift 2 ;;
    --cores) CORES="$2"; shift 2 ;;
    --memory) MEMORY="$2"; shift 2 ;;
    --regression-workloads) REG_WORKLOADS="$2"; shift 2 ;;
    --durable-regression-workloads) REG_DURABLE_WORKLOADS="$2"; shift 2 ;;
    --max-load) MAX_LOAD="$2"; shift 2 ;;
    --allow-busy) ALLOW_BUSY=1; shift ;;
    --plan) PLAN_ONLY=1; shift ;;
    --smoke) SMOKE=1; ALLOW_BUSY=1; ROUNDS=2; REG_ROUNDS=2; REG_MAX=3; WARMUP=1; DURATION=1; CONNECTIONS=16; SCALE=0.01; CALLS=50; shift ;;
    --out) OUT_DIR="$2"; shift 2 ;;
    --tag) TAG="-$2"; shift 2 ;;
    -h|--help) usage; exit 0 ;;
    *) echo "Unknown option: $1 (see --help)" >&2; exit 2 ;;
  esac
done
[ "$REG_MAX" -lt "$REG_ROUNDS" ] && REG_MAX="$REG_ROUNDS"
for group in $(echo "$GROUPS_LIST" | tr ',' ' '); do
  case ",$ALL_GROUPS," in *",$group,"*) ;; *) echo "Unknown group $group (one of $ALL_GROUPS)" >&2; exit 2 ;; esac
done
has_group() { case ",$GROUPS_LIST," in *",$1,"*) return 0 ;; *) return 1 ;; esac; }
count() { echo "$1" | tr ',' '\n' | grep -c .; }

# ---- plan and estimate ------------------------------------------------------------------------------------------
# A measurement takes the warmup, the duration, and about a second for its data; a launch about 20 s.
# In Durable mode loading and flushing the data takes longer, so there a round has 75 s (one arm) or 120 s (four) more.
PER=$(( WARMUP + DURATION + 1 ))
SECONDS_MIN=420   # the three image builds, with a warm cache less
SECONDS_MAX=0
plan_line() { # group rounds workloads arms launch-seconds max-rounds
  local once=$(( $3 * $4 * PER + $5 ))
  SECONDS_MIN=$(( SECONDS_MIN + $2 * once ))
  SECONDS_MAX=$(( SECONDS_MAX + ($6 - $2) * once ))
  printf '  %-20s %3s rounds x %2s workloads x %s arms: %4s min%s\n' "$1" "$2" "$3" "$4" "$(( $2 * once / 60 ))" \
    "$([ "$6" -gt "$2" ] && echo ", up to $(( $6 * once / 60 )) min when the machine is noisy")"
}
echo "==> plan ($WARMUP s warmup, $DURATION s measured)"
if has_group memory-scripts; then plan_line memory-scripts "$ROUNDS" "$(count "$MEMORY_SCRIPTS")" 3 20 "$ROUNDS"; fi
if has_group durable-scripts; then plan_line durable-scripts "$ROUNDS" "$(count "$DURABLE_SCRIPTS")" 1 75 "$ROUNDS"; fi
if has_group durable-roundtrips; then echo "  durable-roundtrips     1 round of $CALLS calls for each of 9 operations: about 2 min"; SECONDS_MIN=$(( SECONDS_MIN + 120 )); fi
if has_group memory-regression; then plan_line memory-regression "$REG_ROUNDS" "$(count "$REG_WORKLOADS")" 4 20 "$REG_MAX"; fi
if has_group durable-regression; then plan_line durable-regression "$REG_ROUNDS" "$(count "$REG_DURABLE_WORKLOADS")" 4 120 "$REG_MAX"; fi
echo "  with the builds: about $(( SECONDS_MIN / 60 )) min, and at most $(( (SECONDS_MIN + SECONDS_MAX) / 60 )) min"
[ "$PLAN_ONLY" -eq 1 ] && exit 0

# ---- checks -----------------------------------------------------------------------------------------------------
for tool in docker git awk tar; do command -v "$tool" >/dev/null || { echo "$tool is missing" >&2; exit 2; }; done
docker info >/dev/null 2>&1 || { echo "Docker does not answer" >&2; exit 2; }
VM_CPUS="$(docker info --format '{{.NCPU}}')"
[ "$VM_CPUS" -ge $(( 3 * CORES + 4 )) ] || { echo "Docker has $VM_CPUS CPUs; --cores $CORES needs $(( 3 * CORES + 4 ))" >&2; exit 2; }
git -C "$ROOT" rev-parse --verify -q "$BASELINE^{commit}" >/dev/null || { echo "No commit $BASELINE" >&2; exit 2; }
[ "$CANDIDATE" = worktree ] || git -C "$ROOT" rev-parse --verify -q "$CANDIDATE^{commit}" >/dev/null || { echo "No commit $CANDIDATE" >&2; exit 2; }

if [ "$(uname -s)" = Darwin ]; then HOST_CPUS="$(sysctl -n hw.ncpu)"; else HOST_CPUS="$(nproc)"; fi
load_average() { if [ -r /proc/loadavg ]; then cut -d' ' -f1 /proc/loadavg; else sysctl -n vm.loadavg | awk '{ print $2 }'; fi; }
# CPU percent of all containers but ours. Docker Desktop's own work is not in it.
container_cpu() {
  docker stats --no-stream --format '{{.Name}} {{.CPUPerc}}' 2>/dev/null \
    | awk -v own="ppx-e13-$RUN-" 'index($1, own) != 1 { gsub("%", "", $2); sum += $2 } END { printf "%.0f", sum }'
}
# CPU percent of the programs on the Mac outside the Docker VM. On Linux, ps only knows averages since the start of a
# process, which say nothing about now, so only the load average at the start and the containers are checked there.
host_cpu() {
  [ "$(uname -s)" = Darwin ] || { echo 0; return; }
  ps -A -o %cpu=,comm= | awk 'tolower($0) !~ /docker|virtualization/ { sum += $1 } END { printf "%.0f", sum }'
}
busy_reason() {
  local c h
  c="$(container_cpu)"; h="$(host_cpu)"
  if [ "$c" -gt "$MAX_CONTAINER_CPU" ]; then echo "other containers use $c% of a CPU (limit $MAX_CONTAINER_CPU%)"; return; fi
  if [ "$h" -gt "$MAX_HOST_CPU" ]; then echo "other programs use $h% of a CPU (limit $MAX_HOST_CPU%)"; return; fi
}

RUN="$(date -u +%m%d%H%M%S)-$$"
PREFIX="ppx-e13-$RUN"
LABEL="pepperx.bench.run=$RUN"
BUSY=""
LOAD_START="$(load_average)"
if awk -v l="$LOAD_START" -v c="$HOST_CPUS" -v m="$MAX_LOAD" 'BEGIN { exit !(l / c > m) }'; then
  BUSY="the load average is $LOAD_START on $HOST_CPUS CPUs (limit $(awk -v c="$HOST_CPUS" -v m="$MAX_LOAD" 'BEGIN { printf "%.1f", c * m }'))"
else
  BUSY="$(busy_reason)"
fi
OTHER="$(docker ps --format '{{.Names}}' --filter label=pepperx.bench.run; docker ps --format '{{.Names}}' --filter 'name=^pepperx-bench-')"
[ -n "$OTHER" ] && BUSY="${BUSY:+$BUSY; }another benchmark is running ($(echo "$OTHER" | tr '\n' ' '))"
if [ -n "$BUSY" ]; then
  echo
  echo "**********************************************************************************************"
  echo "*** THE MACHINE IS BUSY: $BUSY"
  if [ "$ALLOW_BUSY" -eq 0 ]; then
    echo "*** Not started. Stop the other work, or pass --allow-busy for a run whose numbers do not count."
    echo "**********************************************************************************************"
    exit 3
  fi
  echo "*** Going on because of --allow-busy or --smoke. The numbers of this run are worthless."
  echo "**********************************************************************************************"
  echo
fi

# ---- work directory and clean-up --------------------------------------------------------------------------------
WORK="$(cd "$(mktemp -d "${TMPDIR:-/tmp}/ppx-e13.XXXXXX")" && pwd -P)"
mkdir -p "$WORK/rounds" "$WORK/logs" "$OUT_DIR"
chmod 755 "$WORK"
OUT_DIR="$(cd "$OUT_DIR" && pwd -P)"
: >"$WORK/containers"; : >"$WORK/volumes"; : >"$WORK/images"
FACTS="$WORK/rounds/facts.txt"
REPORTED=0
DISTURBED=0
CHILD=""
HARNESS_READY=0
fact() { echo "$1=$(echo "$2" | tr '\n' ' ' | sed 's/ *$//')" >>"$FACTS"; }

# A child in the background, so that a signal is handled at once and not when the child ends.
run_child() {
  local status=0
  "$@" &
  CHILD=$!
  wait "$CHILD" || status=$?
  CHILD=""
  return "$status"
}

remove_servers() {
  local name
  while read -r name; do docker rm -f -v "$name" >/dev/null 2>&1 || true; done <"$WORK/containers"
  while read -r name; do docker volume rm "$name" >/dev/null 2>&1 || true; done <"$WORK/volumes"
  : >"$WORK/containers"; : >"$WORK/volumes"
}

write_report() { # suffix
  local name="scripts-$CANDIDATE_REV$TAG$1-$STAMP"
  docker run --rm --name "$PREFIX-report" --label "$LABEL" --network none --user "$(id -u):$(id -g)" -v "$WORK/rounds:/rounds" "$PREFIX-harness" \
    --mode scripts-report --input /rounds --results /rounds/report.json --markdown /rounds/report.md >"$WORK/logs/report.log" 2>&1 \
    || { tail -20 "$WORK/logs/report.log"; return 1; }
  cp "$WORK/rounds/report.json" "$OUT_DIR/$name.json"
  cp "$WORK/rounds/report.md" "$OUT_DIR/$name.md"
  REPORTED=1
  echo "==> results: $OUT_DIR/$name.json and $OUT_DIR/$name.md"
}

finish() {
  local status=$?
  trap - EXIT
  trap '' INT TERM HUP
  set +e
  [ -n "$CHILD" ] && kill "$CHILD" 2>/dev/null
  echo "==> cleaning up"
  remove_servers
  if [ "$REPORTED" -eq 0 ] && [ "$HARNESS_READY" -eq 1 ] && ls "$WORK"/rounds/round-*.json >/dev/null 2>&1; then
    echo "==> the pass did not finish; writing what it has"
    write_report -partial
  fi
  # Whatever carries this run's label, in case the script was stopped between a start and its note.
  docker ps -aq --filter "label=$LABEL" | while read -r id; do docker rm -f -v "$id" >/dev/null 2>&1; done
  docker volume ls -q --filter "label=$LABEL" | while read -r id; do docker volume rm "$id" >/dev/null 2>&1; done
  docker network rm "$PREFIX" >/dev/null 2>&1
  while read -r image; do docker image rm "$image" >/dev/null 2>&1; done <"$WORK/images"
  if [ "$status" -ne 0 ]; then echo "==> exit $status; logs in $WORK/logs"; rm -rf "$WORK/rounds" "$WORK/context-"*; else rm -rf "$WORK"; fi
  exit "$status"
}
trap finish EXIT
trap 'exit 130' INT
trap 'exit 143' TERM HUP

# Keep a Mac awake for as long as this script runs.
if command -v caffeinate >/dev/null 2>&1; then caffeinate -i -s -w $$ & fi

# ---- images -----------------------------------------------------------------------------------------------------
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
HARNESS_PATHS=(src docker .dockerignore bench/scripts.Dockerfile)
dirty() { [ -z "$(git -C "$ROOT" status --porcelain -- "${HARNESS_PATHS[@]}")" ] || echo '+dirty'; }
HARNESS_REV="$(git -C "$ROOT" rev-parse --short=8 HEAD)$(dirty)"
BASELINE_REV="$(git -C "$ROOT" rev-parse --short=8 "$BASELINE^{commit}")"
if [ "$CANDIDATE" = worktree ]; then CANDIDATE_REV="$HARNESS_REV"; else CANDIDATE_REV="$(git -C "$ROOT" rev-parse --short=8 "$CANDIDATE^{commit}")"; fi
if [ "$CANDIDATE" != worktree ] && [ -n "$(dirty)" ]; then echo "==> note: uncommitted changes are not in the build that is judged ($CANDIDATE_REV)"; fi

copy_worktree() { # target: the files git knows or would add
  mkdir -p "$1"
  (cd "$ROOT" && git ls-files -co --exclude-standard -- "${HARNESS_PATHS[@]}" | while IFS= read -r f; do [ -f "$f" ] && printf '%s\n' "$f"; done | tar -cf - -T -) | tar -xf - -C "$1"
}
copy_commit() { mkdir -p "$2"; git -C "$ROOT" archive "$1" src docker .dockerignore | tar -xf - -C "$2"; }

# The builder of the current context: the default one may be a remote builder, whose result stays remote.
BUILDER="$(docker context show)"
build() { # name dockerfile context
  echo "==> building $1"
  echo "$PREFIX-$1" >>"$WORK/images"
  run_child docker buildx build --builder "$BUILDER" --load --label "$LABEL" -t "$PREFIX-$1" -f "$3/$2" "$3" >"$WORK/logs/build-$1.log" 2>&1 \
    || { tail -40 "$WORK/logs/build-$1.log"; exit 1; }
  fact "image.$1" "$(docker image inspect -f '{{.Id}}' "$PREFIX-$1")"
}
copy_worktree "$WORK/context-harness"
if [ "$CANDIDATE" = worktree ]; then cp -R "$WORK/context-harness" "$WORK/context-after"; else copy_commit "$CANDIDATE" "$WORK/context-after"; fi
build harness bench/scripts.Dockerfile "$WORK/context-harness"
HARNESS_READY=1
build after docker/server/Dockerfile "$WORK/context-after"
if has_group memory-regression || has_group durable-regression; then
  copy_commit "$BASELINE" "$WORK/context-before"
  build before docker/server/Dockerfile "$WORK/context-before"
fi
case "$(docker info --format '{{.Architecture}}')" in aarch64|arm64) ARCH=arm64 ;; x86_64|amd64) ARCH=amd64 ;; *) echo "Unknown architecture" >&2; exit 2 ;; esac
docker image inspect "$PG_IMAGE" >/dev/null 2>&1 || run_child docker pull -q "$PG_IMAGE"
docker image inspect "$REDIS_IMAGE" >/dev/null 2>&1 || run_child docker pull -q --platform "linux/$ARCH" "$REDIS_IMAGE"

# ---- facts ------------------------------------------------------------------------------------------------------
fact commit.after "$CANDIDATE_REV ($(git -C "$ROOT" rev-parse --abbrev-ref HEAD))"
fact commit.before "$BASELINE_REV"
fact commit.harness "$HARNESS_REV"
fact image.redis "$REDIS_IMAGE $(docker image inspect -f '{{join .RepoDigests " "}}' "$REDIS_IMAGE")"
fact image.postgres "$PG_IMAGE $(docker image inspect -f '{{join .RepoDigests " "}}' "$PG_IMAGE")"
if [ "$(uname -s)" = Darwin ]; then
  fact machine.cpu "$(sysctl -n machdep.cpu.brand_string), $HOST_CPUS CPUs ($(sysctl -n hw.perflevel0.physicalcpu 2>/dev/null || echo '?') fast)"
  fact machine.memory "$(( $(sysctl -n hw.memsize) / 1073741824 )) GiB"
  fact machine.os "$(sw_vers -productName) $(sw_vers -productVersion), $(uname -srm)"
  fact machine.power "$(pmset -g ps | head -1)"
else
  fact machine.cpu "$(grep -m1 'model name' /proc/cpuinfo | cut -d: -f2), $HOST_CPUS CPUs"
  fact machine.memory "$(awk '/MemTotal/ { printf "%d GiB", $2 / 1048576 }' /proc/meminfo)"
  fact machine.os "$(uname -srm)"
  fact machine.governor "$(cat /sys/devices/system/cpu/cpu0/cpufreq/scaling_governor 2>/dev/null || echo unknown)"
fi
fact machine.load "$LOAD_START at the start"
fact docker "$(docker info --format '{{.ServerVersion}} on {{.OperatingSystem}}, kernel {{.KernelVersion}}, {{.NCPU}} CPUs, {{.MemTotal}} bytes')"
fact command "$COMMAND_LINE"
fact options "warmup $WARMUP s, duration $DURATION s, $CONNECTIONS connections, scale $SCALE, $CORES cores and $MEMORY MiB for each server, rounds $ROUNDS and $REG_ROUNDS to $REG_MAX"
fact started "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
if [ "$SMOKE" -eq 1 ]; then fact problem "this was a smoke run: measurements of $DURATION s"; fi
if [ -n "$BUSY" ]; then fact problem "the machine was busy at the start: $BUSY"; fi

range() { echo "$1-$(( $1 + $2 - 1 ))"; }
PX_CPUS="$(range 0 "$CORES")"
REDIS_CPUS="$(range "$CORES" "$CORES")"
PG_CPUS="$(range $(( 2 * CORES )) "$CORES")"
HARNESS_CPUS="$(range $(( 3 * CORES )) $(( VM_CPUS - 3 * CORES )))"
fact cpusets "PepperX $PX_CPUS (all arms the same; one is measured at a time), Redis $REDIS_CPUS, PostgreSQL $PG_CPUS, load generator $HARNESS_CPUS"
docker network create --label "$LABEL" "$PREFIX" >/dev/null

# ---- servers ----------------------------------------------------------------------------------------------------
# start_server NAME [docker run arguments ...]: on this run's network. Every published port is a free one of 127.0.0.1.
start_server() {
  local name="$PREFIX-$1"; shift
  echo "$name" >>"$WORK/containers"
  docker run -d --name "$name" --label "$LABEL" --network "$PREFIX" --log-opt max-size=10m "$@" >/dev/null
}
wait_for() { # name command...
  local name="$PREFIX-$1" i; shift
  for i in $(seq 1 120); do
    docker exec "$name" "$@" >/dev/null 2>&1 && return 0
    [ "$(docker inspect -f '{{.State.Running}}' "$name" 2>/dev/null)" = true ] || break
    sleep 0.5
  done
  echo "$name did not start:"; docker logs --tail 30 "$name" 2>&1 || true
  return 1
}
start_node() { # arm image mode database-host [env ...]
  local arm="$1" image="$2" mode="$3" database="$4" config=memory.json; shift 4
  local extra=()
  if [ "$mode" = Durable ]; then
    config=durable.json
    echo "$PREFIX-$arm-data" >>"$WORK/volumes"
    docker volume create --label "$LABEL" "$PREFIX-$arm-data" >/dev/null
    extra=(-v "$PREFIX-$arm-data:/app/data" -e "PEPPERX_DB_HOSTNAME=$database" -e PEPPERX_DB_PORT=5432 -e "PEPPERX_DB_DATABASE=$(echo "$arm" | tr '-' '_')"
      -e PEPPERX_DB_USERNAME=pepperx -e PEPPERX_DB_PASSWORD=pepperx)
  fi
  while [ $# -gt 0 ]; do extra+=(-e "$1"); shift; done
  start_server "$arm" --cpuset-cpus "$PX_CPUS" --memory "${MEMORY}m" -p 127.0.0.1::6379 -v "$HERE/config/$config:/app/pepperx.json:ro" \
    -e "PEPPERX_MODE=$mode" -e PEPPERX_TELEMETRY_ENABLED=false ${extra[@]+"${extra[@]}"} "$PREFIX-$image"
}
start_postgres() { # database ...
  echo "$PREFIX-postgres-data" >>"$WORK/volumes"
  docker volume create --label "$LABEL" "$PREFIX-postgres-data" >/dev/null
  start_server postgres --cpuset-cpus "$PG_CPUS" --memory "${MEMORY}m" -p 127.0.0.1::5432 -v "$PREFIX-postgres-data:/var/lib/postgresql/data" \
    -e POSTGRES_USER=pepperx -e POSTGRES_PASSWORD=pepperx "$PG_IMAGE" -c max_connections=500
  # Over TCP: the server that initializes the directory answers only on its socket.
  wait_for postgres pg_isready -h 127.0.0.1 -U pepperx || return 1
  while [ $# -gt 0 ]; do docker exec "$PREFIX-postgres" createdb -U pepperx "$(echo "$1" | tr '-' '_')" || return 1; shift; done
}
start_redis() {
  # Through the entrypoint, which loads the modules. The platform is explicit: the same tag may be here for another one,
  # and an emulated Redis is several times slower.
  start_server redis --platform "linux/$ARCH" --cpuset-cpus "$REDIS_CPUS" --memory "${MEMORY}m" -p 127.0.0.1::6379 "$REDIS_IMAGE" \
    redis-server --protected-mode no --save '' --appendonly no
  wait_for redis redis-cli ping || return 1
  local machine; machine="$(docker exec "$PREFIX-redis" uname -m)"
  case "$ARCH/$machine" in arm64/aarch64|amd64/x86_64) ;; *) echo "Redis runs emulated ($machine)" >&2; return 1 ;; esac
}
start_arms() { # group round: starts the servers; sets ARMS for the harness
  local group="$1" round="$2" mode=Memory order arm pg="$PREFIX-postgres"
  case "$group" in durable-*) mode=Durable ;; esac
  case "$group" in
    memory-scripts) order="shared exclusive"; start_redis || return 1 ;;
    durable-scripts|durable-roundtrips) order="after" ;;
    *) order="before before-again after after-off"; [ $(( round % 2 )) -eq 0 ] && order="after-off after before-again before" ;;
  esac
  if [ "$mode" = Durable ]; then start_postgres $order || return 1; fi
  if [ "$group" = durable-roundtrips ]; then
    start_server pgproxy --cpuset-cpus "$HARNESS_CPUS" "$PREFIX-harness" --mode pg-proxy --resp '*:5432' --upstream "$pg:5432" --counter '*:5433'
    pg="$PREFIX-pgproxy"
    sleep 2
  fi
  ARMS=()
  for arm in $order; do
    case "$arm" in
      before|before-again) start_node "$arm" before "$mode" "$pg" ;;
      shared) start_node "$arm" after "$mode" "$pg" PEPPERX_RESP_SCRIPTING_SHARED_PATH_ENABLED=true ;;
      exclusive) start_node "$arm" after "$mode" "$pg" PEPPERX_RESP_SCRIPTING_SHARED_PATH_ENABLED=false ;;
      after-off) start_node "$arm" after "$mode" "$pg" PEPPERX_RESP_SCRIPTING_ENABLED=false ;;
      *) start_node "$arm" after "$mode" "$pg" ;;
    esac
  done
  for arm in $order; do wait_for "$arm" curl --fail --silent http://127.0.0.1:8000/v1.0/api/health || return 1; done
  # The same order in every round: the harness changes the order in which it measures by the number of the round.
  case "$group" in memory-scripts) order="shared exclusive redis" ;; *-regression) order="before before-again after after-off" ;; esac
  for arm in $order; do
    local spec="name=$arm;resp=$PREFIX-$arm:6379"
    [ "$arm" = redis ] || spec="$spec;rest=http://$PREFIX-$arm:8000;s3=http://$PREFIX-$arm:8001"
    ARMS+=(--arm "$spec" --container "$arm=$(docker inspect -f '{{.Id}}' "$PREFIX-$arm")")
  done
}

# ---- rounds -----------------------------------------------------------------------------------------------------
harness() { # arguments for Test.Performance
  echo "$PREFIX-load" >>"$WORK/containers"
  docker rm -f "$PREFIX-load" >/dev/null 2>&1 || true
  run_child docker run --name "$PREFIX-load" --label "$LABEL" --network "$PREFIX" --cpuset-cpus "$HARNESS_CPUS" --user "$(id -u):$(id -g)" \
    -v "$WORK/rounds:/rounds" -v /sys/fs/cgroup:/host-cgroup:ro "$PREFIX-harness" "$@"
}
wait_until_quiet() { # label: waits, then counts the round as disturbed
  local reason waited=0
  reason="$(busy_reason)"
  [ -z "$reason" ] && return 0
  if [ "$ALLOW_BUSY" -eq 0 ]; then
    echo "==> waiting: $reason"
    while [ -n "$reason" ] && [ "$waited" -lt "$QUIET_WAIT" ]; do sleep 15; waited=$(( waited + 15 )); reason="$(busy_reason)"; done
  fi
  [ -z "$reason" ] && return 0
  echo "*** $1 runs on a busy machine: $reason"
  DISTURBED=$(( DISTURBED + 1 ))
}
FAILED=0
run_round() { # group round workloads
  local group="$1" round="$2" workloads="$3" name status=0 arm state
  name="round-$group-$(printf '%03d' "$round")"
  wait_until_quiet "$group round $round"
  echo "==> $group round $round: starting servers"
  if start_arms "$group" "$round"; then
    if [ "$group" = durable-roundtrips ]; then
      harness --mode scripts-roundtrips --round "$round" --resp "$PREFIX-after:6379" --counter "$PREFIX-pgproxy:5433" --calls "$CALLS" --results "/rounds/$name.json" || status=$?
    else
      harness --mode scripts --group "$group" --round "$round" --workload "$workloads" "${ARMS[@]}" --cgroup-root /host-cgroup \
        --warmup "$WARMUP" --duration "$DURATION" --connections "$CONNECTIONS" --scale "$SCALE" --results "/rounds/$name.json" || status=$?
    fi
    while read -r arm; do
      state="$(docker inspect -f '{{.State.Running}} {{.State.OOMKilled}}' "$arm" 2>/dev/null || echo gone)"
      case "$arm" in *-load) continue ;; esac
      if [ "$state" != "true false" ]; then echo "*** $arm is not running after the round ($state)"; docker logs "$arm" >"$WORK/logs/$name-$arm.log" 2>&1 || true; tail -20 "$WORK/logs/$name-$arm.log"; status=1; fi
    done <"$WORK/containers"
  else
    status=1
  fi
  remove_servers
  if [ "$status" -ne 0 ]; then
    FAILED=$(( FAILED + 1 ))
    echo "*** $group round $round failed ($FAILED so far)"
    if [ "$FAILED" -ge 3 ]; then echo "*** three rounds failed: giving up"; exit 1; fi
  fi
}
run_regression() { # group workloads
  local round workloads="$2"
  for round in $(seq 1 "$REG_MAX"); do
    if [ "$round" -gt "$REG_ROUNDS" ]; then
      harness --mode scripts-report --input /rounds --group "$1" --imprecise /rounds/imprecise.txt --precision 1
      workloads="$(cat "$WORK/rounds/imprecise.txt")"
      [ -z "$workloads" ] && break
      echo "==> $1: not yet within +-1%: $workloads"
    fi
    run_round "$1" "$round" "$workloads"
  done
}

if has_group memory-scripts; then for r in $(seq 1 "$ROUNDS"); do run_round memory-scripts "$r" "$MEMORY_SCRIPTS"; done; fi
if has_group durable-scripts; then for r in $(seq 1 "$ROUNDS"); do run_round durable-scripts "$r" "$DURABLE_SCRIPTS"; done; fi
if has_group durable-roundtrips; then run_round durable-roundtrips 1 -; fi
if has_group memory-regression; then run_regression memory-regression "$REG_WORKLOADS"; fi
if has_group durable-regression; then run_regression durable-regression "$REG_DURABLE_WORKLOADS"; fi

fact ended "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
fact machine.load_end "$(load_average), with this benchmark in it"
fact rounds.disturbed "$DISTURBED"
if [ "$DISTURBED" -gt 0 ]; then fact problem "$DISTURBED rounds ran while something else used the CPU"; fi
if [ "$FAILED" -gt 0 ]; then fact problem "$FAILED rounds failed"; fi
fact finished true
write_report ""
[ "$FAILED" -eq 0 ]
