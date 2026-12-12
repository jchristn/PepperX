#!/usr/bin/env bash
#=============================================================================
# clients.sh - runs every real-client test script (D42) against one PepperX
# node and prints one summary.
#
# Usage:
#   tests/clients.sh <restBaseUrl> [options]
#
# Arguments:
#   restBaseUrl            REST endpoint of the node, for example
#                          http://localhost:8000. Durable or Memory mode.
#
# Options:
#   --resp-port N          RESP port.           Default: 6379
#   --resp-db N            RESP database the redis-cli script flushes. Default: 15
#   --s3-endpoint URL      S3 endpoint.         Default: REST port + 1
#   --ws-endpoint URL      WebSocket endpoint.  Default: REST port + 2
#   --mcp-endpoint URL     MCP endpoint.        Default: REST port + 3, path /mcp
#   --access-key KEY       S3 access key.       Default: $PEPPERX_S3_ACCESS_KEY or pepperx
#   --secret-key KEY       S3 secret key.       Default: $PEPPERX_S3_SECRET_KEY
#                          (mc needs at least 8 characters; without one the
#                          MinIO script fails its argument check)
#   --help                 Show this help.
#
# Scripts: AwsCliTest, MinioClientTest, RcloneClientTest, S3cmdClientTest,
# RedisClientTest, RestClientTest, McpClientTest, WebsocketClientTest. Each
# tool comes from PEPPERX_CLIENT_<TOOL>, the PATH, or its pinned image in
# tests/clients.env; a script whose tool is unavailable is reported as SKIP with
# the reason. Exits 0 when nothing failed, 1 otherwise, 2 on bad arguments.
#=============================================================================
set -u

usage() { sed -n '2,32p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
[ $# -ge 1 ] || usage
case "$1" in --help|-h) usage ;; -*) echo "First argument must be the REST base URL." >&2; usage ;; esac

BASE_URL="${1%/}"; shift
RESP_PORT=6379
RESP_DB=15
S3_URL=""
WS_URL=""
MCP_URL=""
export PEPPERX_S3_ACCESS_KEY="${PEPPERX_S3_ACCESS_KEY:-pepperx}"
export PEPPERX_S3_SECRET_KEY="${PEPPERX_S3_SECRET_KEY:-}"

while [ $# -gt 0 ]; do
  case "$1" in
    --resp-port)    RESP_PORT="$2"; shift 2 ;;
    --resp-db)      RESP_DB="$2"; shift 2 ;;
    --s3-endpoint)  S3_URL="${2%/}"; shift 2 ;;
    --ws-endpoint)  WS_URL="$2"; shift 2 ;;
    --mcp-endpoint) MCP_URL="$2"; shift 2 ;;
    --access-key)   PEPPERX_S3_ACCESS_KEY="$2"; shift 2 ;;
    --secret-key)   PEPPERX_S3_SECRET_KEY="$2"; shift 2 ;;
    --help|-h)      usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done

if [[ ! "$BASE_URL" =~ ^(https?)://([^/:]+):([0-9]+)$ ]]; then
  echo "The REST base URL must look like http://host:port: $BASE_URL" >&2
  exit 2
fi
SCHEME="${BASH_REMATCH[1]}"; HOST="${BASH_REMATCH[2]}"; PORT="${BASH_REMATCH[3]}"
WSSCHEME=ws; [ "$SCHEME" = "https" ] && WSSCHEME=wss
[ -n "$S3_URL" ]  || S3_URL="$SCHEME://$HOST:$(( PORT + 1 ))"
[ -n "$WS_URL" ]  || WS_URL="$WSSCHEME://$HOST:$(( PORT + 2 ))/"
[ -n "$MCP_URL" ] || MCP_URL="$SCHEME://$HOST:$(( PORT + 3 ))/mcp"

DIR="$(cd "$(dirname "$0")" && pwd)"
LOG="$(mktemp -d "${TMPDIR:-/tmp}/pxclients-run.XXXXXX")"
trap 'rm -rf "$LOG"' EXIT

NAMES=()
RESULTS=()
DETAILS=()
ANYFAIL=0

run() {
  local name="$1"; shift
  echo
  echo "################ $name ################"
  "$DIR/$name.sh" "$@" > "$LOG/$name.out" 2> "$LOG/$name.err"
  local status=$?
  cat "$LOG/$name.out"
  grep -v '^SKIP: ' "$LOG/$name.err" >&2
  local counts
  counts="$(grep -E '^  Passed: [0-9]+    Failed: [0-9]+' "$LOG/$name.out" | tail -1 | sed 's/^ *//; s/    / /')"
  NAMES+=("$name")
  case "$status" in
    0) RESULTS+=(PASS); DETAILS+=("$counts") ;;
    3) RESULTS+=(SKIP); DETAILS+=("$(grep '^SKIP: ' "$LOG/$name.err" | head -1 | sed 's/^SKIP: //')") ;;
    *) RESULTS+=(FAIL); DETAILS+=("${counts:-exit code $status}"); ANYFAIL=1 ;;
  esac
}

echo "PepperX real-client tests: REST $BASE_URL, S3 $S3_URL, WS $WS_URL, MCP $MCP_URL, RESP $HOST:$RESP_PORT db $RESP_DB"

run AwsCliTest          --endpoint "$S3_URL"
run MinioClientTest     --endpoint "$S3_URL"
run RcloneClientTest    --endpoint "$S3_URL"
run S3cmdClientTest     --endpoint "$S3_URL"
run RedisClientTest     --host "$HOST" --port "$RESP_PORT" --db "$RESP_DB"
run RestClientTest      --endpoint "$BASE_URL"
run McpClientTest       --endpoint "$MCP_URL"
run WebsocketClientTest --endpoint "$WS_URL" --rest-endpoint "$BASE_URL"

echo
echo "============================================================"
echo "  Real-client summary ($BASE_URL)"
echo "------------------------------------------------------------"
for i in "${!NAMES[@]}"; do
  printf '  %-20s %-5s %s\n' "${NAMES[$i]}" "${RESULTS[$i]}" "${DETAILS[$i]}"
done
echo "============================================================"
exit $ANYFAIL
