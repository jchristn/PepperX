#!/usr/bin/env bash
#=============================================================================
# RedisClientTest.sh - exercises the PepperX RESP (Redis) surface via redis-cli.
#
# Usage:
#   RedisClientTest.sh [--host HOST] [--port PORT] [--user USER] [--password PW] [--db N]
#
# Arguments (all optional):
#   --host HOST      RESP host.        Default: 127.0.0.1
#   --port PORT      RESP port.        Default: 6379
#   --user USER      AUTH user name.   Default: none. Through PepperX.Warden, a
#                    credential's access key, with its secret key as --password.
#   --password PW    AUTH password.    Default: none (passed as REDISCLI_AUTH)
#   --db N           Database index.   Default: 15  (maps to container resp15)
#
# The chosen database is FLUSHDB'd at the start and end for isolation, so pick a
# dedicated index (default 15) rather than one holding data you care about.
# Every reply is compared exactly with what Redis 8 returns: output lines are
# joined with single spaces; RESP3 checks use -3 with --no-raw so the reply
# types (maps, doubles) show. redis-cli comes from PEPPERX_CLIENT_REDIS_CLI,
# the PATH, or the redis image pinned in tests/clients.env. Exits 0 when every
# step passes, 1 on a mismatch, 2 on bad arguments, and 3 when redis-cli is
# unavailable.
#=============================================================================
set -u
. "$(dirname "$0")/clients-lib.sh"

RHOST="127.0.0.1"
RPORT="6379"
RPASS=""
RDB="15"

RUSER=""

usage() { sed -n '2,26p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --host)     RHOST="$2"; shift 2 ;;
    --port)     RPORT="$2"; shift 2 ;;
    --user)     RUSER="$2"; shift 2 ;;
    --password) RPASS="$2"; shift 2 ;;
    --db)       RDB="$2"; shift 2 ;;
    --help|-h)  usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done

px_require REDIS_CLI
if [ -n "$RPASS" ]; then
  export REDISCLI_AUTH="$RPASS"
  PX_DOCKER_ENV=(REDISCLI_AUTH)
fi
H="$(px_host REDIS_CLI "$RHOST")"
RCOPTS=(-h "$H" -p "$RPORT" -n "$RDB")
[ -n "$RUSER" ] && RCOPTS+=(--user "$RUSER")
px_make_work

# rc ARGS...: redis-cli output with lines joined by single spaces.
rc() { px_run REDIS_CLI "${RCOPTS[@]}" "$@" 2>&1 | tr -d '\r' | paste -sd ' ' - ; }
# rcin ARGS...: as rc, reading commands from stdin.
rcin() { px_exec REDIS_CLI "${RCOPTS[@]}" "$@" 2>&1 | tr -d '\r' | paste -sd ' ' - ; }
# t NAME EXPECTED ARGS...: run one command and compare.
t() { local name="$1" expected="$2"; shift 2; px_eq "$name" "$expected" "$(rc "$@")"; }

echo "Running RESP (redis-cli) tests against $RHOST:$RPORT (db $RDB)"
echo "redis-cli: $(px_describe REDIS_CLI)"
echo

# --- connection -------------------------------------------------------------
t "PING"                    "PONG"  PING
t "ECHO"                    "hello" ECHO hello
t "FLUSHDB (setup)"         "OK"    FLUSHDB

# --- strings ----------------------------------------------------------------
t "SET"                     "OK"          SET pxk hello
t "GET"                     "hello"       GET pxk
t "STRLEN"                  "5"           STRLEN pxk
t "APPEND"                  "11"          APPEND pxk " world"
t "GETRANGE"                "world"       GETRANGE pxk 6 -1
t "EXISTS"                  "1"           EXISTS pxk
t "TYPE"                    "string"      TYPE pxk
t "SETNX (new)"             "1"           SETNX pxk2 v
t "SETNX (existing)"        "0"           SETNX pxk2 v2
t "GETSET"                  "hello world" GETSET pxk world
t "GET (after GETSET)"      "world"       GET pxk
t "MSET"                    "OK"          MSET m1 a m2 b
t "MGET"                    "a b"         MGET m1 m2
t "GET (missing) is nil"    "(nil)"       --no-raw GET nosuch

# --- counters -----------------------------------------------------------------
t "INCR"                    "1"    INCR cnt
t "INCRBY"                  "6"    INCRBY cnt 5
t "DECR"                    "5"    DECR cnt
t "DECRBY"                  "3"    DECRBY cnt 2
t "INCRBYFLOAT"             "3.5"  INCRBYFLOAT cnt 0.5
t "INCR (not an integer)"   "(error) ERR value is not an integer or out of range" --no-raw INCR pxk

# --- keys and expiry ----------------------------------------------------------
t "EXPIRE"                  "1"    EXPIRE pxk 100
t "TTL"                     "100"  TTL pxk
t "PERSIST"                 "1"    PERSIST pxk
t "TTL (persisted)"         "-1"   TTL pxk
t "TTL (missing)"           "-2"   TTL nosuch
t "RENAME"                  "OK"   RENAME pxk2 pxk3
t "GETDEL"                  "a"    GETDEL m1
t "DEL"                     "1"    DEL m2
t "UNLINK"                  "1"    UNLINK pxk3
t "EXISTS (deleted)"        "0"    EXISTS m2

# --- hashes -------------------------------------------------------------------
t "HSET"                    "2"         HSET h f1 v1 f2 v2
t "HGET"                    "v1"        HGET h f1
t "HGETALL"                 "f1 v1 f2 v2" HGETALL h
t "HINCRBY"                 "5"         HINCRBY h n 5
t "HLEN"                    "3"         HLEN h
t "HDEL"                    "1"         HDEL h n
t "TYPE (hash)"             "hash"      TYPE h
t "GET on a hash is WRONGTYPE" "(error) WRONGTYPE Operation against a key holding the wrong kind of value" --no-raw GET h

# --- lists --------------------------------------------------------------------
t "RPUSH"                   "3"      RPUSH l a b c
t "LPUSH"                   "4"      LPUSH l z
t "LRANGE"                  "z a b c" LRANGE l 0 -1
t "LPOP"                    "z"      LPOP l
t "RPOP"                    "c"      RPOP l
t "LLEN"                    "2"      LLEN l
t "LINDEX"                  "b"      LINDEX l 1

# --- sets ---------------------------------------------------------------------
t "SADD"                    "3"      SADD s x y z
t "SISMEMBER"               "1"      SISMEMBER s y
t "SCARD"                   "3"      SCARD s
t "SREM"                    "1"      SREM s x
t "SINTERCARD"              "2"      SINTERCARD 2 s s
t "SMEMBERS (sorted)"       "y z"    SORT s ALPHA

# --- sorted sets --------------------------------------------------------------
t "ZADD"                    "3"            ZADD z 1 a 2 b 3.5 c
t "ZSCORE"                  "3.5"          ZSCORE z c
t "ZRANGE WITHSCORES"       "a 1 b 2 c 3.5" ZRANGE z 0 -1 WITHSCORES
t "ZRANK"                   "1"            ZRANK z b
t "ZINCRBY"                 "4"            ZINCRBY z 3 a
t "ZREVRANGE"               "a c b"        ZREVRANGE z 0 -1
t "ZCARD"                   "3"            ZCARD z

# --- streams ------------------------------------------------------------------
t "XADD"                    "1-1"          XADD st 1-1 f v
t "XADD (second)"           "2-0"          XADD st 2-0 g w
t "XLEN"                    "2"            XLEN st
t "XRANGE"                  "1-1 f v 2-0 g w" XRANGE st - +

# --- HyperLogLog and bits -----------------------------------------------------
t "PFADD"                   "1"     PFADD hll a b c
t "PFCOUNT"                 "3"     PFCOUNT hll
t "SETBIT"                  "0"     SETBIT bits 7 1
t "BITCOUNT"                "1"     BITCOUNT bits
t "GETBIT"                  "1"     GETBIT bits 7

# --- geo ----------------------------------------------------------------------
t "GEOADD"                  "2"         GEOADD geo 13.361389 38.115556 Palermo 15.087269 37.502669 Catania
t "GEODIST"                 "166.2742"  GEODIST geo Palermo Catania km

# --- JSON ---------------------------------------------------------------------
# The document goes through stdin, where redis-cli parses quotes itself.
OUT="$(printf '%s\n' "JSON.SET doc \$ '{\"a\":1,\"b\":[1,2]}'" | rcin)"
px_eq "JSON.SET" "OK" "$OUT"
t "JSON.GET"                '{"a":1,"b":[1,2]}'  JSON.GET doc
t "JSON.NUMINCRBY"          "[3]"                JSON.NUMINCRBY doc '$.a' 2
t "JSON.ARRLEN"             "2"                  JSON.ARRLEN doc '$.b'

# --- RESP3 (-3) ---------------------------------------------------------------
t "RESP3 HGETALL is a map"  '1# "f1" => "v1" 2# "f2" => "v2"' -3 --no-raw HGETALL h
t "RESP3 ZSCORE is a double" "(double) 3.5"  -3 --no-raw ZSCORE z c
t "RESP2 ZSCORE is a string" '"3.5"'         -2 --no-raw ZSCORE z c
t "RESP3 GET (missing) is nil" "(nil)"       -3 --no-raw GET nosuch

# --- MULTI/EXEC (commands on stdin) ------------------------------------------
OUT="$(printf 'MULTI\nSET tx 1\nINCR tx\nEXEC\n' | rcin)"
px_eq "MULTI/EXEC" "OK QUEUED QUEUED OK 2" "$OUT"
OUT="$(printf 'MULTI\nINCR tx\nDISCARD\nGET tx\n' | rcin)"
px_eq "MULTI/DISCARD" "OK QUEUED OK 2" "$OUT"

# --- --scan --pattern -----------------------------------------------------------
t "MSET (scan keys)"        "OK" MSET scan:1 a scan:2 b scan:3 c other d
OUT="$(px_run REDIS_CLI "${RCOPTS[@]}" --scan --pattern 'scan:*' 2>&1 | tr -d '\r' | sort | paste -sd ' ' -)"
px_eq "--scan --pattern" "scan:1 scan:2 scan:3" "$OUT"

# --- mass insert from stdin ----------------------------------------------------
# redis-cli --pipe is not used: it ends its stream with a bare CRLF (an empty
# inline command) that PepperX answers by closing the connection, because inline
# commands are not supported yet (docs/RESP_API.md). Plain stdin mode sends each line
# as a RESP array.
: > "$PX_WORK/mass.txt"
for i in $(seq 1 1000); do printf 'SET pipe:%d %d\n' "$i" "$i" >> "$PX_WORK/mass.txt"; done
OUT="$(px_exec REDIS_CLI "${RCOPTS[@]}" < "$PX_WORK/mass.txt" 2>&1 | tr -d '\r' | grep -c '^OK$')"
px_eq "mass insert (1000 SETs from stdin)" "1000" "$OUT"
t "GET (piped key)"         "777" GET pipe:777

# --- --raw binary value -------------------------------------------------------
printf 'a\000b\377c' > "$PX_WORK/bin.dat"
OUT="$(px_exec REDIS_CLI "${RCOPTS[@]}" -x SET binkey < "$PX_WORK/bin.dat" 2>&1)"
px_eq "SET -x (binary value from stdin)" "OK" "$OUT"
px_run REDIS_CLI "${RCOPTS[@]}" --raw GET binkey > "$PX_WORK/bin.out" 2>/dev/null
# --raw adds a trailing newline after the value.
printf '\n' >> "$PX_WORK/bin.dat"
cmp -s "$PX_WORK/bin.dat" "$PX_WORK/bin.out"; px_ok "--raw GET returns the exact bytes" $?

# --- redis-benchmark (short runs, no errors) ---------------------------------
if px_resolve REDIS_BENCHMARK; then
  BH="$(px_host REDIS_BENCHMARK "$RHOST")"
  # redis-benchmark does not read REDISCLI_AUTH, so through Warden the password goes on its command line. Warden
  # answers CONFIG GET for tenants with a short list that leaves out save and appendonly, so redis-benchmark prints
  # a WARNING line before its CSV; that line is not a result.
  BAUTH=()
  [ -n "$RPASS" ] && BAUTH=(-a "$RPASS")
  [ -n "$RPASS" ] && [ -n "$RUSER" ] && BAUTH+=(--user "$RUSER")
  for P in 1 16; do
    OUT="$(px_run REDIS_BENCHMARK -h "$BH" -p "$RPORT" ${BAUTH[@]+"${BAUTH[@]}"} --dbnum "$RDB" -t set,get,incr,lpush,hset -n 2000 -P "$P" --csv 2>&1 | tr -d '\r' | grep -v -e '^"test"' -e '^WARNING' | cut -d, -f1 | tr -d '"' | paste -sd ' ' -)"
    px_eq "redis-benchmark -P $P (SET GET INCR LPUSH HSET)" "SET GET INCR LPUSH HSET" "$OUT"
  done
else
  echo "[SKIP] redis-benchmark: $PX_REASON"
fi

# --- teardown -----------------------------------------------------------------
t "FLUSHDB (teardown)"      "OK" FLUSHDB
t "DBSIZE (empty)"          "0"  DBSIZE

px_summary
