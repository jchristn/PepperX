#!/usr/bin/env bash
#
# Cross-check with memtier_benchmark (docs/REDIS_PERFORMANCE_COMPARISON.md section 5): the same load from an
# independent C client against PepperX and Redis, so a weakness in the .NET harness cannot pass for a server
# result. Uses the bench/ stack's cpusets (see run.sh); the stack is started fresh and removed afterwards, so
# run one bench script at a time.
#
#   bench/memtier.sh                          # cache-aside: 1:10 SET:GET, Gaussian keys over 1M, 100-4096 B values
#   bench/memtier.sh --cores 4 --pipeline 16
#   bench/memtier.sh --rate 20000             # open loop: requests per second per connection x connections
#
# Options:
#   --cores N        cores per server (default 4)
#   --pipeline N     memtier --pipeline (default 1)
#   --clients N      connections per thread (default 10; 4 threads)
#   --seconds N      test time (default 30)
#   --ratio S:G      SET:GET ratio (default 1:10)
#   --rate N         total requests per second (open loop, memtier --rate-limiting); default closed loop
#   --no-build       reuse the pepperx-server:bench image
#
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
COMPOSE=(docker compose -f "$HERE/compose.yaml")

CORES=4
PIPELINE=1
CLIENTS=10
THREADS=4
SECONDS_=30
RATIO="1:10"
RATE=0
BUILD=1
while [ $# -gt 0 ]; do
  case "$1" in
    --cores) CORES="$2"; shift 2 ;;
    --pipeline) PIPELINE="$2"; shift 2 ;;
    --clients) CLIENTS="$2"; shift 2 ;;
    --seconds) SECONDS_="$2"; shift 2 ;;
    --ratio) RATIO="$2"; shift 2 ;;
    --rate) RATE="$2"; shift 2 ;;
    --no-build) BUILD=0; shift ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

TOTAL="$(docker info --format '{{.NCPU}}')"
range() { echo "$1-$(( $1 + $2 - 1 ))"; }
export BENCH_PX_CPUS BENCH_REDIS_CPUS BENCH_HARNESS_CPUS BENCH_REDIS_ARGS BENCH_PX_MODE BENCH_PX_CONFIG
BENCH_PX_CPUS="$(range 0 "$CORES")"
BENCH_REDIS_CPUS="$(range "$CORES" "$CORES")"
BENCH_HARNESS_CPUS="$(range $(( 2 * CORES )) $(( TOTAL - 2 * CORES )))"
BENCH_REDIS_ARGS="--save '' --appendonly no"
BENCH_PX_MODE=Memory
BENCH_PX_CONFIG=memory.json

COMMIT="$(git -C "$ROOT" rev-parse --short HEAD)$(git -C "$ROOT" diff --quiet HEAD -- src || echo '+dirty')"
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"

"${COMPOSE[@]}" --profile '*' down -v --remove-orphans >/dev/null 2>&1 || true
if [ "$BUILD" -eq 1 ]; then "${COMPOSE[@]}" build pepperx; fi
"${COMPOSE[@]}" up -d --wait pepperx redis
trap '"${COMPOSE[@]}" --profile "*" down -v --remove-orphans >/dev/null 2>&1 || true' EXIT

RATE_ARGS=()
if [ "$RATE" -gt 0 ]; then
  PER_CONN=$(( RATE / (THREADS * CLIENTS) ))
  [ "$PER_CONN" -lt 1 ] && PER_CONN=1
  RATE_ARGS=(--rate-limiting="$PER_CONN")
fi

for TARGET in pepperx redis; do
  NAME="memtier-${TARGET}-${CORES}c-P${PIPELINE}-${COMMIT}-${STAMP}"
  echo "==> memtier against $TARGET (ratio $RATIO, pipeline $PIPELINE, $THREADS x $CLIENTS connections, ${SECONDS_}s$([ "$RATE" -gt 0 ] && echo ", rate $RATE/s"))"
  # Prefill every key once so GETs hit, then the measured run.
  "${COMPOSE[@]}" --profile memtier run --rm --no-deps memtier \
    -s "$TARGET" -p 6379 --protocol=redis --hide-histogram -n allkeys --ratio=1:0 \
    --key-pattern=P:P --key-maximum=1000000 --data-size-range=100-4096 -t 4 -c 10 --pipeline=32 >/dev/null
  "${COMPOSE[@]}" --profile memtier run --rm --no-deps memtier \
    -s "$TARGET" -p 6379 --protocol=redis --ratio="$RATIO" --key-pattern=G:G --key-maximum=1000000 \
    --data-size-range=100-4096 -t "$THREADS" -c "$CLIENTS" --pipeline="$PIPELINE" --test-time="$SECONDS_" \
    --distinct-client-seed --hide-histogram --print-percentiles=50,99,99.9 \
    --json-out-file="/results/${NAME}.json" "${RATE_ARGS[@]+"${RATE_ARGS[@]}"}" | tail -n 8
done
echo "==> results: bench/results/memtier-*-${STAMP}.json"
