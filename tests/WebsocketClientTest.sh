#!/usr/bin/env bash
#=============================================================================
# WebsocketClientTest.sh - exercises the PepperX WebSockets API via websocat,
# with cURL for the REST write a subscription must see.
#
# Usage:
#   WebsocketClientTest.sh [--endpoint URL] [--rest-endpoint URL]
#
# Arguments (all optional):
#   --endpoint URL        WebSocket endpoint. Default: ws://localhost:8002/
#   --rest-endpoint URL   REST endpoint used to write the object a subscription
#                         must see. Default: the WebSocket host, port minus 2
#                         (http://localhost:8000).
#
# websocat comes from PEPPERX_CLIENT_WEBSOCAT, the PATH, or the image pinned in
# tests/clients.env; cURL and jq likewise. From a container on macOS or
# Windows websocat connects to host.docker.internal but keeps the handshake
# Host as written in --endpoint (--ws-c-uri), because the listener answers 404
# to a Host header that does not match its configured hostname. Exits 0 when
# every step passes, 1 on a mismatch, 2 on bad arguments, and 3 when websocat,
# cURL, or jq is unavailable.
#=============================================================================
set -u
. "$(dirname "$0")/clients-lib.sh"

ENDPOINT="ws://localhost:8002/"
REST=""

usage() { sed -n '2,23p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --endpoint)      ENDPOINT="$2"; shift 2 ;;
    --rest-endpoint) REST="${2%/}"; shift 2 ;;
    --help|-h)       usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done
if [[ ! "$ENDPOINT" =~ ^(wss?)://([^/:]+):([0-9]+)(/.*)?$ ]]; then
  echo "The endpoint must look like ws://host:port/: $ENDPOINT" >&2; exit 2
fi
WSSCHEME="${BASH_REMATCH[1]}"; WSHOST="${BASH_REMATCH[2]}"; WSPORT="${BASH_REMATCH[3]}"; WSPATH="${BASH_REMATCH[4]:-/}"
[ -n "$REST" ] || REST="http://$WSHOST:$(( WSPORT - 2 ))"

px_require WEBSOCAT
px_require CURL
px_require JQ
px_make_work

URI="$WSSCHEME://$WSHOST:$WSPORT$WSPATH"
TARGET_HOST="$(px_host WEBSOCAT "$WSHOST")"
if [ "$TARGET_HOST" != "$WSHOST" ]; then
  WSARGS=(--text "--ws-c-uri=$URI" - "ws-c:tcp:$TARGET_HOST:$WSPORT")
else
  WSARGS=(--text "$URI")
fi
RESTEP="$(px_url CURL "$REST")"

# ws1 JSON: send one request on a new connection and print the one reply.
ws1() { printf '%s\n' "$1" | px_exec WEBSOCAT -n1 "${WSARGS[@]}" 2>/dev/null; }
jq_() { px_exec JQ -r "$@" 2>/dev/null; }

CT="wstest$(px_rand)"

echo "Running WebSocket client tests against $URI (REST $REST)"
echo "websocat: $(px_describe WEBSOCAT)    curl: $(px_describe CURL)    jq: $(px_describe JQ)"
echo "Test container: $CT"
echo

OUT="$(ws1 '{"RequestId":"h1","Operation":"Health"}')"
px_eq "connect and Health" "h1 Response true 200 PepperX" "$(printf '%s' "$OUT" | jq_ '"\(.RequestId) \(.Type) \(.Success) \(.StatusCode) \(.Result.Name)"')"
MODE="$(printf '%s' "$OUT" | jq_ .Result.Mode)"
echo "       node mode: $MODE"

OUT="$(ws1 "{\"RequestId\":\"c1\",\"Operation\":\"ContainerCreate\",\"Body\":{\"Name\":\"$CT\"}}")"
px_eq "ContainerCreate" "true 201 $CT" "$(printf '%s' "$OUT" | jq_ '"\(.Success) \(.StatusCode) \(.Result.Name)"')"

OUT="$(ws1 "{\"RequestId\":\"w1\",\"Operation\":\"ObjectWrite\",\"Container\":\"$CT\",\"Key\":\"hello.txt\",\"Body\":{\"ContentType\":\"text/plain\",\"DataBase64\":\"aGVsbG8gd3M=\"}}")"
px_eq "ObjectWrite" "true 201 String" "$(printf '%s' "$OUT" | jq_ '"\(.Success) \(.StatusCode) \(.Result.ValueType)"')"
OUT="$(ws1 "{\"RequestId\":\"r1\",\"Operation\":\"ObjectRead\",\"Container\":\"$CT\",\"Key\":\"hello.txt\"}")"
px_eq "ObjectRead returns the bytes" "aGVsbG8gd3M=" "$(printf '%s' "$OUT" | jq_ .DataBase64)"

OUT="$(ws1 "{\"RequestId\":\"k1\",\"Operation\":\"Command\",\"Container\":\"$CT\",\"Key\":\"user:1\",\"Body\":{\"Command\":\"HSET\",\"Arguments\":[\"name\",\"Ada\",\"visits\",42]}}")"
px_eq "Command HSET" '{"Reply":2}' "$(printf '%s' "$OUT" | jq_ -c .Result)"
OUT="$(ws1 "{\"RequestId\":\"k2\",\"Operation\":\"Command\",\"Container\":\"$CT\",\"Key\":\"user:1\",\"Body\":{\"Command\":\"HGETALL\"}}")"
px_eq "Command HGETALL" '{"Reply":{"name":"Ada","visits":"42"}}' "$(printf '%s' "$OUT" | jq_ -c .Result)"
OUT="$(ws1 "{\"RequestId\":\"k3\",\"Operation\":\"Command\",\"Container\":\"$CT\",\"Key\":\"user:1\",\"Body\":{\"Command\":\"GET\"}}")"
px_eq "Command WRONGTYPE" "false 400 CommandError" "$(printf '%s' "$OUT" | jq_ '"\(.Success) \(.StatusCode) \(.Error.Error)"')"

OUT="$(ws1 '{"RequestId":"m1","Operation":"Memory"}')"
if [ "$MODE" = "Memory" ]; then
  px_eq "Memory operation" "true 200 true" "$(printf '%s' "$OUT" | jq_ '"\(.Success) \(.StatusCode) \(.Result.Applicable)"')"
else
  px_eq "Memory operation (Durable)" "true 200 false" "$(printf '%s' "$OUT" | jq_ '"\(.Success) \(.StatusCode) \(.Result.Applicable)"')"
fi

# --- a subscription sees a write made over REST -------------------------------
SUB="{\"RequestId\":\"s1x9\",\"Operation\":\"Subscribe\",\"Body\":{\"Containers\":[\"$CT\"],\"EventTypes\":[\"Written\"]}}"
{ printf '%s\n' "$SUB"; sleep 6; } | px_exec WEBSOCAT "${WSARGS[@]}" > "$PX_WORK/sub.out" 2>/dev/null &
SUBPID=$!
for _ in $(seq 1 50); do
  grep -q '"RequestId":"s1x9"' "$PX_WORK/sub.out" 2>/dev/null && break
  sleep 0.2
done
px_eq "Subscribe" "true 201" "$(grep '"RequestId":"s1x9"' "$PX_WORK/sub.out" | head -1 | jq_ '"\(.Success) \(.StatusCode)"')"
printf 'from rest' > "$PX_WORK/rest.txt"
CODE="$(px_run CURL -s -o /dev/null -w '%{http_code}' -X PUT --data-binary @rest.txt "$RESTEP/v1.0/containers/$CT/object?key=event.txt" 2>/dev/null)"
px_eq "REST write" "201" "$CODE"
for _ in $(seq 1 50); do
  grep -q '"Type":"Notification"' "$PX_WORK/sub.out" 2>/dev/null && break
  sleep 0.2
done
px_eq "Notification for the REST write" "Written $CT event.txt String" "$(grep '"Type":"Notification"' "$PX_WORK/sub.out" | head -1 | jq_ '"\(.Event.EventType) \(.Event.ContainerName) \(.Event.Key) \(.Event.ValueType)"')"
wait "$SUBPID" 2>/dev/null

# --- cleanup ------------------------------------------------------------------
for k in hello.txt event.txt user:1; do
  ws1 "{\"RequestId\":\"d\",\"Operation\":\"ObjectDelete\",\"Container\":\"$CT\",\"Key\":\"$k\"}" > "$PX_WORK/del.out"
done
OUT="$(ws1 "{\"RequestId\":\"x1\",\"Operation\":\"ContainerDelete\",\"Container\":\"$CT\"}")"
px_eq "ContainerDelete (empty)" "true 204" "$(printf '%s' "$OUT" | jq_ '"\(.Success) \(.StatusCode)"')"

px_summary
