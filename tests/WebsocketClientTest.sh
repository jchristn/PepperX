#!/usr/bin/env bash
#=============================================================================
# WebsocketClientTest.sh - exercises the PepperX WebSockets API via websocat,
# with cURL for the REST write a subscription must see. Runs against a PepperX
# node directly or through PepperX.Warden.
#
# Usage:
#   WebsocketClientTest.sh [--endpoint URL] [--rest-endpoint URL]
#                          [--token TOKEN [--query-token] | --access-key KEY --secret-key SECRET]
#                          [--tenant TENANT_GUID]
#
# Arguments (all optional):
#   --endpoint URL        WebSocket endpoint. Default: ws://localhost:8002/
#   --rest-endpoint URL   REST endpoint used to write the object a subscription
#                         must see. Default: the WebSocket host, port minus 2
#                         (http://localhost:8000).
#   --token TOKEN         Warden session token (POST /v1.0/token).
#   --query-token         Send the token as ?access_token= on every upgrade, as
#                         a browser does, instead of Authorization: Bearer.
#   --access-key KEY      Warden credential access key (with --secret-key).
#   --secret-key SECRET   Warden credential secret key.
#   --tenant GUID         Tenant a Warden system administrator acts in.
#
# Without credentials the endpoint is a PepperX node, which is unauthenticated
# by design. With --token or --access-key the endpoints are PepperX.Warden's
# WebSocket and REST data ports: every upgrade carries the credentials
# (websocat --header, or the access_token query parameter), and so does the
# REST write (read by cURL from a header file, so it is not on cURL's command
# line; websocat has no such option, so a short-lived token is the better
# choice). The principal must be able to create containers and subscribe in
# its tenant (TenantAdmin, for example). Through Warden the script also checks
# that an upgrade without or with bad credentials is 401, that a plain HTTP
# request is 426, that the access_token query parameter works, and that a
# tenant principal is refused the system administrator Memory operation.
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
TOKEN=""
QUERY_TOKEN=0
ACCESS_KEY=""
SECRET_KEY=""
TENANT=""

usage() { sed -n '2,43p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --endpoint)      ENDPOINT="$2"; shift 2 ;;
    --rest-endpoint) REST="${2%/}"; shift 2 ;;
    --token)         TOKEN="$2"; shift 2 ;;
    --query-token)   QUERY_TOKEN=1; shift ;;
    --access-key)    ACCESS_KEY="$2"; shift 2 ;;
    --secret-key)    SECRET_KEY="$2"; shift 2 ;;
    --tenant)        TENANT="$2"; shift 2 ;;
    --help|-h)       usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done
if [[ ! "$ENDPOINT" =~ ^(wss?)://([^/:]+):([0-9]+)(/.*)?$ ]]; then
  echo "The endpoint must look like ws://host:port/: $ENDPOINT" >&2; exit 2
fi
WSSCHEME="${BASH_REMATCH[1]}"; WSHOST="${BASH_REMATCH[2]}"; WSPORT="${BASH_REMATCH[3]}"; WSPATH="${BASH_REMATCH[4]:-/}"
[ -n "$REST" ] || REST="http://$WSHOST:$(( WSPORT - 2 ))"
if [ -n "$TOKEN" ] && [ -n "$ACCESS_KEY" ]; then
  echo "Use --token or --access-key, not both." >&2; exit 2
fi
if [ -n "$ACCESS_KEY" ] && [ -z "$SECRET_KEY" ]; then
  echo "--access-key needs --secret-key." >&2; exit 2
fi
if [ "$QUERY_TOKEN" = "1" ] && [ -z "$TOKEN" ]; then
  echo "--query-token needs --token." >&2; exit 2
fi
WARDEN=0
[ -n "$TOKEN" ] || [ -n "$ACCESS_KEY" ] && WARDEN=1
if [ "$WARDEN" = "0" ] && [ -n "$TENANT" ]; then
  echo "--tenant needs --token or --access-key." >&2; exit 2
fi

px_require WEBSOCAT
px_require CURL
px_require JQ
px_make_work

URI="$WSSCHEME://$WSHOST:$WSPORT$WSPATH"
TARGET_HOST="$(px_host WEBSOCAT "$WSHOST")"
# wsargs URI HEADER_OPTIONS...: websocat arguments for one upgrade.
wsargs() {
  local uri="$1"; shift
  if [ "$TARGET_HOST" != "$WSHOST" ]; then
    WSARGS=(--text "$@" "--ws-c-uri=$uri" - "ws-c:tcp:$TARGET_HOST:$WSPORT")
  else
    WSARGS=(--text "$@" "$uri")
  fi
}
# Credentials for the upgrade (websocat) and for the REST write (cURL, from a
# header file in the work directory, mode 600).
WSAUTH=()
CURLAUTH=()
if [ "$WARDEN" = "1" ]; then
  ( umask 077; : > "$PX_WORK/auth.hdr" )
  if [ -n "$TOKEN" ]; then
    printf 'Authorization: Bearer %s\n' "$TOKEN" >> "$PX_WORK/auth.hdr"
    [ "$QUERY_TOKEN" = "1" ] || WSAUTH+=("--header=Authorization: Bearer $TOKEN")
  else
    printf 'x-access-key: %s\nx-secret-key: %s\n' "$ACCESS_KEY" "$SECRET_KEY" >> "$PX_WORK/auth.hdr"
    WSAUTH+=("--header=x-access-key: $ACCESS_KEY" "--header=x-secret-key: $SECRET_KEY")
  fi
  if [ -n "$TENANT" ]; then
    printf 'x-tenant-guid: %s\n' "$TENANT" >> "$PX_WORK/auth.hdr"
    WSAUTH+=("--header=x-tenant-guid: $TENANT")
  fi
  CURLAUTH=(-H @auth.hdr)
fi
WSURI="$URI"
[ "$QUERY_TOKEN" = "1" ] && WSURI="$URI?access_token=$TOKEN"
wsargs "$WSURI" ${WSAUTH[@]+"${WSAUTH[@]}"}
RESTEP="$(px_url CURL "$REST")"

# ws1 JSON: send one request on a new connection and print the one reply.
ws1() { printf '%s\n' "$1" | px_exec WEBSOCAT -n1 "${WSARGS[@]}" 2>/dev/null; }
jq_() { px_exec JQ -r "$@" 2>/dev/null; }

CT="wstest$(px_rand)"

THROUGH="a PepperX node"
[ "$WARDEN" = "1" ] && THROUGH="PepperX.Warden"
echo "Running WebSocket client tests against $URI (REST $REST, $THROUGH)"
echo "websocat: $(px_describe WEBSOCAT)    curl: $(px_describe CURL)    jq: $(px_describe JQ)"
echo "Test container: $CT"
echo

# --- Warden: the upgrade is authenticated ------------------------------------
if [ "$WARDEN" = "1" ]; then
  HTTPEP="$(px_url CURL "http://$WSHOST:$WSPORT$WSPATH")"
  [ "$WSSCHEME" = "wss" ] && HTTPEP="$(px_url CURL "https://$WSHOST:$WSPORT$WSPATH")"
  # upgrade HEADER_FILE: the status of a WebSocket upgrade sent with cURL.
  upgrade() {
    px_run CURL -s -o /dev/null -w '%{http_code}' --max-time 5 -H 'Connection: Upgrade' -H 'Upgrade: websocket' \
      -H 'Sec-WebSocket-Version: 13' -H 'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==' -H "@$1" "$HTTPEP" 2>/dev/null
  }
  : > "$PX_WORK/none.hdr"
  px_eq "upgrade without credentials is 401" "401" "$(upgrade none.hdr)"
  ( umask 077; : > "$PX_WORK/bad.hdr" )
  if [ -n "$TOKEN" ]; then
    printf 'Authorization: Bearer wt1.not-a-token\n' >> "$PX_WORK/bad.hdr"
  else
    printf 'x-access-key: %s\nx-secret-key: secret_wrong\n' "$ACCESS_KEY" >> "$PX_WORK/bad.hdr"
  fi
  px_eq "upgrade with bad credentials is 401" "401" "$(upgrade bad.hdr)"
  px_eq "plain HTTP request is 426" "426" "$(px_run CURL -s -o /dev/null -w '%{http_code}' --max-time 5 "$HTTPEP" 2>/dev/null)"
  if [ -n "$TOKEN" ] && [ "$QUERY_TOKEN" = "0" ]; then
    SAVED=("${WSARGS[@]}")
    QARGS=()
    [ -n "$TENANT" ] && QARGS=("--header=x-tenant-guid: $TENANT")
    wsargs "$URI?access_token=$TOKEN" ${QARGS[@]+"${QARGS[@]}"}
    OUT="$(printf '%s\n' '{"RequestId":"q1","Operation":"Health"}' | px_exec WEBSOCAT -n1 "${WSARGS[@]}" 2>/dev/null)"
    px_eq "access_token query parameter (browser form)" "q1 true 200" "$(printf '%s' "$OUT" | px_exec JQ -r '"\(.RequestId) \(.Success) \(.StatusCode)"' 2>/dev/null)"
    WSARGS=("${SAVED[@]}")
  fi
fi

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
if [ "$WARDEN" = "1" ] && [ -z "$TENANT" ]; then
  px_eq "Memory operation is for system administrators" "m1 false 403 AuthorizationDenied" "$(printf '%s' "$OUT" | jq_ '"\(.RequestId) \(.Success) \(.StatusCode) \(.Error.Error)"')"
elif [ "$MODE" = "Memory" ]; then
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
CODE="$(px_run CURL -s -o /dev/null -w '%{http_code}' -X PUT ${CURLAUTH[@]+"${CURLAUTH[@]}"} --data-binary @rest.txt "$RESTEP/v1.0/containers/$CT/object?key=event.txt" 2>/dev/null)"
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
