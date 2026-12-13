#!/usr/bin/env bash
#
# Run one scenario of docs/REDIS_PERFORMANCE_COMPARISON.md on the bench/ stack and write the JSON results to
# bench/results/.
#
#   bench/run.sh s1                                   # Memory vs Redis (no persistence), 4 cores each, every workload
#   bench/run.sh s1 --cores 2 -- --workload get-set-small,hash-session --runs 5
#   bench/run.sh s2                                   # Memory vs Redis with io-threads = cores
#   bench/run.sh s3                                   # Durable vs Redis AOF everysec
#   bench/run.sh s4                                   # Durable vs Redis AOF always
#   bench/run.sh s1 -- --rate 50000                   # open loop at 50,000 calls/s
#   bench/run.sh down                                 # remove the stack and its volumes
#
# Each run starts the stack fresh and removes it afterwards: run one bench script at a time.
#
# Options before "--":
#   --cores N     cores for each server (default 4). PepperX gets cores 0..N-1, Redis the next N, PostgreSQL
#                 (Durable scenarios) the next N, and the harness the rest. Needs at least 4 cores left over.
#   --no-build    reuse the pepperx-server:bench image instead of rebuilding it from the working tree
#   --keep        leave the stack running afterwards
#   --tag TEXT    added to the results file name
# Everything after "--" goes to Test.Performance (see its --help). The defaults are --warmup 10 --duration 30
# --runs 3 --pick median.
#
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
COMPOSE=(docker compose -f "$HERE/compose.yaml")

SCENARIO="${1:-}"
[ -z "$SCENARIO" ] && { sed -n '2,27p' "${BASH_SOURCE[0]}"; exit 2; }
shift

if [ "$SCENARIO" = "down" ]; then
  "${COMPOSE[@]}" --profile '*' down -v --remove-orphans
  exit 0
fi

CORES=4
BUILD=1
KEEP=0
TAG=""
while [ $# -gt 0 ]; do
  case "$1" in
    --cores) CORES="$2"; shift 2 ;;
    --no-build) BUILD=0; shift ;;
    --keep) KEEP=1; shift ;;
    --tag) TAG="-$2"; shift 2 ;;
    --) shift; break ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
HARNESS_ARGS=("$@")

TOTAL="$(docker info --format '{{.NCPU}}')"
case "$SCENARIO" in
  s1) MODE=Memory;  PROFILE=nopersist;    CONFIG=memory.json;  REDIS_ARGS="--save '' --appendonly no" ;;
  s2) MODE=Memory;  PROFILE=iothreads;    CONFIG=memory.json;  REDIS_ARGS="--save '' --appendonly no --io-threads $CORES" ;;
  s3) MODE=Durable; PROFILE=aof-everysec; CONFIG=durable.json; REDIS_ARGS="--save '' --appendonly yes --appendfsync everysec" ;;
  s4) MODE=Durable; PROFILE=aof-always;   CONFIG=durable.json; REDIS_ARGS="--save '' --appendonly yes --appendfsync always" ;;
  *) echo "Unknown scenario $SCENARIO (s1, s2, s3, s4, down)" >&2; exit 2 ;;
esac

range() { echo "$1-$(( $1 + $2 - 1 ))"; }
export BENCH_PX_CPUS BENCH_REDIS_CPUS BENCH_PG_CPUS BENCH_HARNESS_CPUS BENCH_REDIS_ARGS BENCH_PX_MODE BENCH_PX_CONFIG
BENCH_PX_CPUS="$(range 0 "$CORES")"
BENCH_REDIS_CPUS="$(range "$CORES" "$CORES")"
NEXT=$(( 2 * CORES ))
PROFILES=(--profile harness)
if [ "$MODE" = "Durable" ]; then
  BENCH_PG_CPUS="$(range "$NEXT" "$CORES")"
  NEXT=$(( NEXT + CORES ))
  PROFILES+=(--profile durable)
else
  BENCH_PG_CPUS="$(range "$NEXT" 1)"
fi
LEFT=$(( TOTAL - NEXT ))
if [ "$LEFT" -lt 4 ]; then
  echo "Only $LEFT cores left for the harness with --cores $CORES on $TOTAL CPUs; need 4" >&2
  exit 2
fi
BENCH_HARNESS_CPUS="$(range "$NEXT" "$LEFT")"
BENCH_REDIS_ARGS="$REDIS_ARGS"
BENCH_PX_MODE="$MODE"
BENCH_PX_CONFIG="$CONFIG"

COMMIT="$(git -C "$ROOT" rev-parse --short HEAD)$(git -C "$ROOT" diff --quiet HEAD -- src || echo '+dirty')"
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
OUT="${SCENARIO}-${CORES}c-${COMMIT}${TAG}-${STAMP}.json"

echo "==> $SCENARIO: PepperX $MODE on cpus $BENCH_PX_CPUS, Redis ($PROFILE) on $BENCH_REDIS_CPUS, harness on $BENCH_HARNESS_CPUS"

# Fresh servers for every scenario: no data or warm state carried over.
"${COMPOSE[@]}" --profile '*' down -v --remove-orphans >/dev/null 2>&1 || true
if [ "$BUILD" -eq 1 ]; then "${COMPOSE[@]}" build pepperx; fi
"${COMPOSE[@]}" "${PROFILES[@]}" up -d --wait pepperx redis $([ "$MODE" = "Durable" ] && echo postgres)

PX_ID="$(docker inspect -f '{{.Id}}' pepperx-bench-pepperx)"
REDIS_ID="$(docker inspect -f '{{.Id}}' pepperx-bench-redis)"

cleanup() { [ "$KEEP" -eq 1 ] || "${COMPOSE[@]}" --profile '*' down -v --remove-orphans >/dev/null 2>&1 || true; }
trap cleanup EXIT

LOWER_MODE="$(echo "$MODE" | tr '[:upper:]' '[:lower:]')"
# Build the harness inside the container from a copy of src/ (the host's bin/ and obj/ are left alone).
SCRIPT='set -e
mkdir -p /work/src
tar -C /repo/src --exclude=bin --exclude=obj -cf - . | tar -C /work/src -xf -
dotnet build /work/src/Test.Performance/Test.Performance.csproj -c Release -v q -nologo -clp:ErrorsOnly >/dev/null
exec dotnet /work/src/Test.Performance/bin/Release/net10.0/Test.Performance.dll "$@"'

"${COMPOSE[@]}" "${PROFILES[@]}" run --rm --no-deps \
  -e BENCH_SCENARIO="$SCENARIO" -e BENCH_CORES="$CORES" -e BENCH_COMMIT="$COMMIT" -e BENCH_REDIS_PROFILE="$PROFILE" \
  -e BENCH_PX_CPUS="$BENCH_PX_CPUS" -e BENCH_REDIS_CPUS="$BENCH_REDIS_CPUS" -e BENCH_PG_CPUS="$BENCH_PG_CPUS" -e BENCH_HARNESS_CPUS="$BENCH_HARNESS_CPUS" \
  -e BENCH_REDIS_ARGS="$REDIS_ARGS" -e BENCH_DOCKER="$(docker info --format '{{.OperatingSystem}} {{.KernelVersion}} {{.NCPU}} CPUs')" \
  -e BENCH_HOST="$(uname -srm)" \
  harness "$SCRIPT" harness \
  --mode "$LOWER_MODE" --resp pepperx:6379 --rest http://pepperx:8000 \
  --compare-redis redis:6379 --flush-reference --redis-profile "$PROFILE" \
  --cgroup-root /host-cgroup --container "PepperX=$PX_ID" --container "Redis=$REDIS_ID" \
  --warmup 10 --duration 30 --runs 3 --pick median \
  --results "/results/$OUT" \
  "${HARNESS_ARGS[@]+"${HARNESS_ARGS[@]}"}"

echo "==> results: bench/results/$OUT"
