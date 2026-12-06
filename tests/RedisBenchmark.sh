#!/usr/bin/env bash
#
# redis-benchmark against a PepperX node (M20-07, T-RIO): runs redis-benchmark's default tests and fails when any
# request errors or a default test is missing from the output. With --compare it runs the same tests against a
# reference Redis and prints PepperX's throughput as a fraction of Redis's, next to the Memory-mode targets of
# V020_PLAN.md Appendix B (get-set-small: 0.6 of Redis without pipelining, 0.4 with 16 commands per pipeline).
#
#   tests/RedisBenchmark.sh                                   # localhost:6379, database 15
#   tests/RedisBenchmark.sh -p 6381 --compare 127.0.0.1:6391  # Memory stack against the test compose's Redis
#   tests/RedisBenchmark.sh -p 6381 -P 16 --compare 127.0.0.1:6391 --enforce
#
# Options:
#   -h HOST          target host (default 127.0.0.1)
#   -p PORT          target port (default 6379)
#   -n REQUESTS      requests per test (default 100000)
#   -c CLIENTS       parallel connections (default 50)
#   -P PIPELINE      commands per pipeline (default 1)
#   --db N           database to use (default 15)
#   -t TESTS         comma-separated subset of tests (default: redis-benchmark's default set)
#   --compare H:P    also benchmark a reference Redis and print ratios
#   --enforce        with --compare, fail when SET or GET is below its Appendix B ratio
#
# Exits 0 when every test completed with no errors, 1 otherwise (an error, a missing test, a test past its time
# limit, or with --enforce a ratio below target), and 2 on bad arguments.
#
# redis-benchmark writes fixed key names (key:__rand_int__, counter:__rand_int__, mylist, myset, myzset, myhash,
# mystream). The script deletes exactly those keys from the chosen database afterwards on every server it
# benchmarked, so point it at a database that holds nothing else under those names. It never runs FLUSHDB.
#
# redis-benchmark and redis-cli are used from PATH when present; otherwise they run from the redis:8.12.1 image, and
# 127.0.0.1 or localhost become host.docker.internal.
#
set -euo pipefail

HOST=127.0.0.1
PORT=6379
REQUESTS=100000
CLIENTS=50
PIPELINE=1
DB=15
TESTS=""
COMPARE=""
ENFORCE=0
IMAGE="redis:8.12.1"

while [ $# -gt 0 ]; do
  case "$1" in
    -h) HOST="$2"; shift 2 ;;
    -p) PORT="$2"; shift 2 ;;
    -n) REQUESTS="$2"; shift 2 ;;
    -c) CLIENTS="$2"; shift 2 ;;
    -P) PIPELINE="$2"; shift 2 ;;
    --db) DB="$2"; shift 2 ;;
    -t) TESTS="$2"; shift 2 ;;
    --compare) COMPARE="$2"; shift 2 ;;
    --enforce) ENFORCE=1; shift ;;
    --help) sed -n '2,37p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

# The default tests of redis-benchmark 8.x, as named in its CSV output. PING_INLINE sends an inline command (plain
# text, not a RESP array); it runs on its own with a short time limit so a server without inline support fails the
# check instead of hanging it.
DEFAULT_TESTS="PING_INLINE
PING_MBULK
SET
GET
INCR
LPUSH
RPUSH
LPOP
RPOP
SADD
HSET
SPOP
ZADD
ZPOPMIN
LPUSH (needed to benchmark LRANGE)
LRANGE_100 (first 100 elements)
LRANGE_300 (first 300 elements)
LRANGE_500 (first 500 elements)
LRANGE_600 (first 600 elements)
MSET (10 keys)
XADD"
DEFAULT_RESP_TESTS="ping_mbulk,set,get,incr,lpush,rpush,lpop,rpop,sadd,hset,spop,zadd,zpopmin,lrange,mset,xadd"
BENCH_KEYS="key:__rand_int__ counter:__rand_int__ mylist myset myzset myhash mystream"
INLINE_TIMEOUT=30
RUN_TIMEOUT=900
CONTAINER=""

tool() {
  # tool NAME HOST ARGS...: run redis-benchmark or redis-cli against HOST. In docker mode the container is named
  # $CONTAINER when set, so a run past its time limit can be removed.
  local name="$1" host="$2"; shift 2
  if command -v "$name" >/dev/null 2>&1; then
    "$name" -h "$host" "$@"
  else
    case "$host" in 127.0.0.1|localhost) host=host.docker.internal ;; esac
    local naming=()
    if [ -n "$CONTAINER" ]; then naming=(--name "$CONTAINER"); fi
    docker run --rm ${naming[@]+"${naming[@]}"} --add-host=host.docker.internal:host-gateway "$IMAGE" "$name" -h "$host" "$@"
  fi
}

cleanup_keys() {
  local host="$1" port="$2"
  # shellcheck disable=SC2086
  tool redis-cli "$host" -p "$port" -n "$DB" DEL $BENCH_KEYS >/dev/null 2>&1 || true
}

# limited SECONDS OUTFILE HOST ARGS...: run redis-benchmark with a time limit; returns 124 when it ran out of time.
limited() {
  local seconds="$1" out="$2" host="$3"; shift 3
  CONTAINER="pepperx-bench-$$-$RANDOM"
  tool redis-benchmark "$host" "$@" >"$out" 2>&1 &
  local pid=$! waited=0
  while kill -0 "$pid" 2>/dev/null; do
    if [ "$waited" -ge "$seconds" ]; then
      kill "$pid" 2>/dev/null || true
      docker rm -f "$CONTAINER" >/dev/null 2>&1 || true
      wait "$pid" 2>/dev/null || true
      CONTAINER=""
      return 124
    fi
    sleep 1
    waited=$((waited + 1))
  done
  local status=0
  wait "$pid" || status=$?
  CONTAINER=""
  return "$status"
}

# bench HOST PORT OUTFILE: run the benchmark in CSV mode; returns non-zero on errors (redis-benchmark 8 stops at
# the first server error, so an error also leaves tests missing from the output).
bench() {
  local host="$1" port="$2" out="$3" status=0 failed=0
  local args=(-p "$port" -n "$REQUESTS" -c "$CLIENTS" -P "$PIPELINE" --dbnum "$DB" --csv)
  echo "==> redis-benchmark against ${host}:${port} (n=${REQUESTS} c=${CLIENTS} P=${PIPELINE} db=${DB})"
  : >"$out"
  if [ -z "$TESTS" ]; then
    limited "$INLINE_TIMEOUT" "$out.inline" "$host" "${args[@]}" -t ping_inline || status=$?
    if [ "$status" -eq 124 ]; then
      echo "PING_INLINE did not finish within ${INLINE_TIMEOUT} s against ${host}:${port}: the server does not answer inline commands" >&2
      failed=1
    fi
    cat "$out.inline" >>"$out"
    status=0
    limited "$RUN_TIMEOUT" "$out.resp" "$host" "${args[@]}" -t "$DEFAULT_RESP_TESTS" || status=$?
  else
    limited "$RUN_TIMEOUT" "$out.resp" "$host" "${args[@]}" -t "$TESTS" || status=$?
  fi
  grep -v '^"test"' "$out.resp" >>"$out" || true
  cleanup_keys "$host" "$port"
  if [ "$status" -eq 124 ]; then
    echo "redis-benchmark did not finish within ${RUN_TIMEOUT} s against ${host}:${port}" >&2
    failed=1
  elif [ "$status" -ne 0 ]; then
    echo "redis-benchmark exited with status ${status} against ${host}:${port}:" >&2
    tail -n 5 "$out.resp" >&2
    failed=1
  fi
  local errors
  errors="$(grep -iE 'error|^ERR|WRONGTYPE|unknown command' "$out" || true)"
  if [ -n "$errors" ]; then
    echo "Server errors against ${host}:${port}:" >&2
    echo "$errors" | sort | uniq -c | head -20 >&2
    failed=1
  fi
  return "$failed"
}

# rps FILE TEST: the requests per second of one test in a CSV file.
rps() {
  awk -F'","' -v t="$2" '{ gsub(/"/, "", $1); gsub(/"/, "", $2); if ($1 == t) print $2 }' "$1" | head -n 1
}

WORK="$(mktemp -d)"
trap 'rm -rf "$WORK"' EXIT
FAILED=0

bench "$HOST" "$PORT" "$WORK/target.csv" || FAILED=1

if [ -z "$TESTS" ]; then
  while IFS= read -r t; do
    if [ -z "$(rps "$WORK/target.csv" "$t")" ]; then
      echo "Missing result for ${t} against ${HOST}:${PORT}" >&2
      FAILED=1
    fi
  done <<< "$DEFAULT_TESTS"
fi

if [ -n "$COMPARE" ]; then
  CHOST="${COMPARE%:*}"
  CPORT="${COMPARE##*:}"
  bench "$CHOST" "$CPORT" "$WORK/reference.csv" || FAILED=1
  echo
  printf '%-40s %14s %14s %8s %8s\n' "test" "PepperX rps" "Redis rps" "ratio" "target"
  while IFS= read -r line; do
    t="$(echo "$line" | awk -F'","' '{ gsub(/"/, "", $1); print $1 }')"
    [ "$t" = "test" ] && continue
    a="$(rps "$WORK/target.csv" "$t")"
    b="$(rps "$WORK/reference.csv" "$t")"
    [ -z "$a" ] || [ -z "$b" ] && continue
    target="-"
    case "$t" in
      SET|GET) if [ "$PIPELINE" -ge 16 ]; then target="0.40"; else target="0.60"; fi ;;
    esac
    ratio="$(awk -v a="$a" -v b="$b" 'BEGIN { if (b > 0) printf "%.2f", a / b; else print "n/a" }')"
    flag=""
    if [ "$target" != "-" ] && awk -v r="$ratio" -v t="$target" 'BEGIN { exit !(r < t) }'; then
      flag=" below target"
      if [ "$ENFORCE" -eq 1 ]; then FAILED=1; fi
    fi
    printf '%-40s %14s %14s %8s %8s%s\n' "$t" "$a" "$b" "$ratio" "$target" "$flag"
  done < "$WORK/target.csv"
else
  echo
  cat "$WORK/target.csv"
fi

if [ "$FAILED" -ne 0 ]; then
  echo "FAILED" >&2
  exit 1
fi
echo "OK: every test completed with no errors"
