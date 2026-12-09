#!/usr/bin/env bash
#=============================================================================
# McpClientTest.sh - exercises the PepperX MCP (Model Context Protocol) surface
# over the Streamable HTTP transport via cURL, or over the TCP transport. MCP
# is JSON-RPC 2.0. Runs against a PepperX node directly or through
# PepperX.Warden.
#
# Usage:
#   McpClientTest.sh [--endpoint URL] [--token TOKEN | --access-key KEY --secret-key SECRET]
#                    [--tenant TENANT_GUID] [--replica-endpoint URL]
#
# Arguments (all optional):
#   --endpoint URL       http://host:port/mcp for Streamable HTTP, or
#                        tcp://host:port for MCP over TCP.
#                        Default: http://localhost:8003/mcp
#   --token TOKEN        Warden session token (POST /v1.0/token).
#   --access-key KEY     Warden credential access key (with --secret-key).
#   --secret-key SECRET  Warden credential secret key.
#   --tenant GUID        Tenant a Warden system administrator acts in.
#   --replica-endpoint URL  Another Warden replica's MCP over HTTP endpoint;
#                        the session opened on --endpoint is then used there
#                        too (the binding is shared by every replica).
#
# Without credentials the endpoint is a PepperX node, which is unauthenticated
# by design. With --token or --access-key the endpoint is PepperX.Warden's MCP
# over HTTP or MCP over TCP port: over HTTP the credentials go on every request
# (Authorization: Bearer, or x-access-key and x-secret-key, plus
# x-tenant-guid), read by cURL from a header file so they never appear on a
# command line; over TCP the first request is warden/authenticate. The
# principal must be able to create containers in its tenant (TenantAdmin, for
# example). Through Warden the script also checks the authentication refusals,
# the system administrator tools a tenant principal cannot see or call, and
# Warden's container IDs and error texts.
#
# Over HTTP the script sends initialize, keeps the MCP-Session-Id the reply
# carries, and sends it on every later request; it ends the session with
# DELETE. Over TCP the connection is the session: messages are
# newline-delimited JSON on one connection (bash /dev/tcp), and the server's
# keepalive pings are answered. Tool results are checked exactly with jq. cURL
# and jq come from PEPPERX_CLIENT_CURL / PEPPERX_CLIENT_JQ, the PATH, or the
# images pinned in tests/clients.env (TCP mode needs only jq). Exits 0 when
# every step passes, 1 on a mismatch, 2 on bad arguments, and 3 when cURL or jq
# is unavailable.
#=============================================================================
set -u
. "$(dirname "$0")/clients-lib.sh"

ENDPOINT="http://localhost:8003/mcp"
TOKEN=""
ACCESS_KEY=""
SECRET_KEY=""
TENANT=""
REPLICA=""

usage() { sed -n '2,44p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --endpoint)   ENDPOINT="${2%/}"; shift 2 ;;
    --token)      TOKEN="$2"; shift 2 ;;
    --access-key) ACCESS_KEY="$2"; shift 2 ;;
    --secret-key) SECRET_KEY="$2"; shift 2 ;;
    --tenant)     TENANT="$2"; shift 2 ;;
    --replica-endpoint) REPLICA="${2%/}"; shift 2 ;;
    --help|-h)    usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done
if [ -n "$TOKEN" ] && [ -n "$ACCESS_KEY" ]; then
  echo "Use --token or --access-key, not both." >&2; exit 2
fi
if [ -n "$ACCESS_KEY" ] && [ -z "$SECRET_KEY" ]; then
  echo "--access-key needs --secret-key." >&2; exit 2
fi
WARDEN=0
[ -n "$TOKEN" ] || [ -n "$ACCESS_KEY" ] && WARDEN=1
if [ "$WARDEN" = "0" ] && [ -n "$TENANT" ]; then
  echo "--tenant needs --token or --access-key." >&2; exit 2
fi

if [ -n "$REPLICA" ] && { [ "$WARDEN" = "0" ] || [[ ! "$ENDPOINT" =~ ^https?:// ]]; }; then
  echo "--replica-endpoint needs an HTTP endpoint and --token or --access-key." >&2; exit 2
fi

TRANSPORT=http
if [[ "$ENDPOINT" =~ ^tcp://([^/:]+):([0-9]+)$ ]]; then
  TRANSPORT=tcp; THOST="${BASH_REMATCH[1]}"; TPORT="${BASH_REMATCH[2]}"
elif [[ ! "$ENDPOINT" =~ ^https?:// ]]; then
  echo "The endpoint must be http(s)://host:port/path or tcp://host:port: $ENDPOINT" >&2; exit 2
fi

[ "$TRANSPORT" = "http" ] && px_require CURL
px_require JQ
px_make_work
[ "$TRANSPORT" = "http" ] && EP="$(px_url CURL "$ENDPOINT")"
[ -n "$REPLICA" ] && REP="$(px_url CURL "$REPLICA")"

# Credentials for cURL live in a header file in the work directory (mode 600).
AUTH=()
if [ "$WARDEN" = "1" ] && [ "$TRANSPORT" = "http" ]; then
  ( umask 077; : > "$PX_WORK/auth.hdr" )
  if [ -n "$TOKEN" ]; then
    printf 'Authorization: Bearer %s\n' "$TOKEN" >> "$PX_WORK/auth.hdr"
  else
    printf 'x-access-key: %s\nx-secret-key: %s\n' "$ACCESS_KEY" "$SECRET_KEY" >> "$PX_WORK/auth.hdr"
  fi
  [ -n "$TENANT" ] && printf 'x-tenant-guid: %s\n' "$TENANT" >> "$PX_WORK/auth.hdr"
  AUTH=(-H @auth.hdr)
fi

SESSION=""
CODE=""
NEXTID=0
ISADMIN=0
[ -n "$TENANT" ] && ISADMIN=1
jb() { px_exec JQ -r "$@" < "$PX_WORK/body.out" 2>/dev/null; }

# tcp_send JSON: send one message on the TCP connection (fd 3). A request
# ("id":1) gets the next request ID and waits for its reply, answering the
# server's ping requests and skipping its notifications meanwhile; the reply
# goes to body.out and CODE is 200 (000 when the connection closed or 30
# seconds passed). A notification gets no reply; CODE is 202.
tcp_send() {
  local msg="$1" id="" pat='"id":1,' line kind
  case "$msg" in
    *'"id":1,'*) NEXTID=$((NEXTID + 1)); id="$NEXTID"; msg="${msg/$pat/\"id\":$id,}" ;;
  esac
  : > "$PX_WORK/body.out"
  if ! printf '%s\n' "$msg" >&3 2>/dev/null; then CODE=000; return; fi
  if [ -z "$id" ]; then CODE=202; return; fi
  CODE=000
  while IFS= read -r -t 30 line <&3; do
    kind="$(printf '%s' "$line" | px_exec JQ -r 'if (.method? // null) == "ping" and .id != null then "ping \(.id | tojson)" elif (.method? // null) != null then "notification" else "reply \(.id | tojson)" end' 2>/dev/null)"
    case "$kind" in
      "ping "*) printf '{"jsonrpc":"2.0","id":%s,"result":{}}\n' "${kind#ping }" >&3 ;;
      notification) ;;
      "reply $id"|"reply null") printf '%s' "$line" > "$PX_WORK/body.out"; CODE=200; return ;;
    esac
  done
}

# post JSON: send the JSON-RPC message; body in body.out, status in CODE. Over
# HTTP it is a POST with the session id and the credentials.
post() {
  if [ "$TRANSPORT" = "tcp" ]; then tcp_send "$1"; return; fi
  printf '%s' "$1" > "$PX_WORK/req.json"
  local s=()
  [ -n "$SESSION" ] && s=(-H "MCP-Session-Id: $SESSION")
  CODE="$(px_run CURL -s -o body.out -D headers.out -w '%{http_code}' -X POST \
    -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
    ${AUTH[@]+"${AUTH[@]}"} ${s[@]+"${s[@]}"} --data-binary @req.json "$EP" 2>/dev/null)"
}
# post_with HEADERFILE JSON: one HTTP POST with other credentials (or none, for
# an empty file); no session.
post_with() {
  printf '%s' "$2" > "$PX_WORK/req.json"
  CODE="$(px_run CURL -s -o body.out -w '%{http_code}' -X POST \
    -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
    -H "@$1" --data-binary @req.json "$EP" 2>/dev/null)"
}
# call NAME TOOL ARGS_JSON: tools/call that must succeed (HTTP 200, result, not isError).
call() {
  post "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"$2\",\"arguments\":$3}}"
  local state
  state="$CODE $(jb 'if .result == null then "no-result" elif .result.isError == true then "isError" else "ok" end')"
  if [ "$state" = "200 ok" ]; then px_pass "$1"; else px_fail "$1" "$state: $(head -c 300 "$PX_WORK/body.out")"; fi
}
# tool FILTER: jq over the tool result's JSON text.
tool() { jb ".result.content[0].text | fromjson | $1"; }
# toolc FILTER: as tool, compact JSON output.
toolc() { jb -c ".result.content[0].text | fromjson | $1"; }
# callerr NAME TOOL ARGS_JSON EXPECTED_TEXT_PREFIX: a tool error (isError) whose text starts with the prefix.
callerr() {
  post "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"$2\",\"arguments\":$3}}"
  local text
  text="$(jb 'select(.result.isError == true) | .result.content[0].text')"
  case "$text" in "$4"*) px_pass "$1" ;; *) px_fail "$1" "http $CODE: $(head -c 300 "$PX_WORK/body.out")" ;; esac
}
# rpcerr NAME JSON CODE: a JSON-RPC error with that code.
rpcerr() {
  post "$2"
  px_eq "$1" "$3" "$(jb '.error.code')"
}

if [ "$TRANSPORT" = "tcp" ]; then
  if ! exec 3<>"/dev/tcp/$THOST/$TPORT"; then
    echo "Cannot connect to $THOST:$TPORT" >&2; exit 1
  fi
fi

CT="mcptest$(px_rand)"
KEY="notes/hello.txt"

THROUGH="a PepperX node"
[ "$WARDEN" = "1" ] && THROUGH="PepperX.Warden"
echo "Running MCP client tests against $ENDPOINT ($TRANSPORT, $THROUGH)"
if [ "$TRANSPORT" = "http" ]; then
  echo "curl: $(px_describe CURL)    jq: $(px_describe JQ)"
else
  echo "tcp: bash /dev/tcp    jq: $(px_describe JQ)"
fi
echo "Test container: $CT"
echo

# --- Warden authentication -------------------------------------------------------
if [ "$WARDEN" = "1" ] && [ "$TRANSPORT" = "http" ]; then
  : > "$PX_WORK/none.hdr"
  post_with none.hdr '{"jsonrpc":"2.0","id":1,"method":"ping"}'
  px_eq "request without credentials is 401" "401 -32040" "$CODE $(jb .error.code)"
  ( umask 077; : > "$PX_WORK/bad.hdr" )
  if [ -n "$TOKEN" ]; then
    printf 'Authorization: Bearer wt1.not-a-token\n' >> "$PX_WORK/bad.hdr"
  else
    printf 'x-access-key: %s\nx-secret-key: secret_wrong\n' "$ACCESS_KEY" >> "$PX_WORK/bad.hdr"
  fi
  post_with bad.hdr '{"jsonrpc":"2.0","id":1,"method":"ping"}'
  px_eq "bad credentials are 401" "401 -32040" "$CODE $(jb .error.code)"
elif [ "$WARDEN" = "1" ]; then
  rpcerr "request before warden/authenticate is refused" '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' "-32040"
  if [ -n "$TOKEN" ]; then
    BADAUTH='{"token":"wt1.not-a-token"}'
    GOODAUTH="$(px_exec JQ -cn --arg t "$TOKEN" --arg g "$TENANT" '{token: $t} + (if $g == "" then {} else {tenantGuid: $g} end)')"
  else
    BADAUTH="$(px_exec JQ -cn --arg a "$ACCESS_KEY" '{accessKey: $a, secretKey: "secret_wrong"}')"
    GOODAUTH="$(px_exec JQ -cn --arg a "$ACCESS_KEY" --arg s "$SECRET_KEY" --arg g "$TENANT" '{accessKey: $a, secretKey: $s} + (if $g == "" then {} else {tenantGuid: $g} end)')"
  fi
  post "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"warden/authenticate\",\"params\":$BADAUTH}"
  px_eq "warden/authenticate with bad credentials is refused" "-32040 401" "$(jb '"\(.error.code) \(.error.data.status)"')"
  post "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"warden/authenticate\",\"params\":$GOODAUTH}"
  px_eq "warden/authenticate" "true" "$(jb .result.authenticated)"
  [ "$(jb .result.isAdmin)" = "true" ] && ISADMIN=1
  echo "       principal: $(jb '"\(.result.principalType) in \(.result.tenantGuid)"')"
  post "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"warden/authenticate\",\"params\":$GOODAUTH}"
  px_eq "a second warden/authenticate is refused" "-32600" "$(jb .error.code)"
fi

# --- handshake ----------------------------------------------------------------
if [ "$TRANSPORT" = "http" ]; then
  post '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
  px_eq "request without a session is 400" "400 -32600" "$CODE $(jb .error.code)"
else
  rpcerr "request before initialize is refused" '{"jsonrpc":"2.0","id":1,"method":"tools/list"}' "-32600"
fi
post '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"mcp-test","version":"1.0"}}}'
px_eq "initialize" "200 2025-03-26 PepperX" "$CODE $(jb '"\(.result.protocolVersion) \(.result.serverInfo.name)"')"
if [ "$TRANSPORT" = "http" ]; then
  SESSION="$(grep -i '^mcp-session-id:' "$PX_WORK/headers.out" | head -1 | cut -d' ' -f2- | tr -d '\r')"
  if [ -n "$SESSION" ]; then px_pass "initialize returns MCP-Session-Id"; else px_fail "initialize returns MCP-Session-Id" "no header"; fi
fi
post '{"jsonrpc":"2.0","method":"notifications/initialized"}'
px_eq "notifications/initialized is accepted" "202" "$CODE"

# A Warden tenant principal sees neither the system administrator tools nor
# their results; a system administrator sees what the node serves.
TENANTVIEW=0
[ "$WARDEN" = "1" ] && [ "$ISADMIN" = "0" ] && TENANTVIEW=1
post '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
if [ "$TENANTVIEW" = "1" ]; then
  px_eq "tools/list returns 24 tools" "24" "$(jb '.result.tools | length')"
  px_eq "tools/list hides the system administrator tools" "[]" \
    "$(jb -c '[.result.tools[].name | select(. == "pepperx_stats" or . == "pepperx_nodes" or startswith("pepperx_memory_"))]')"
else
  px_eq "tools/list returns 29 tools" "29" "$(jb '.result.tools | length')"
fi
px_eq "tools/list includes pepperx_command" "true" "$(jb '[.result.tools[].name] | index("pepperx_command") != null')"

post '{"jsonrpc":"2.0","id":1,"method":"ping"}'
px_eq "ping returns an empty result" "{}" "$(jb -c .result)"
rpcerr "tools/call echo is refused (no demo tools)" '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"echo","arguments":{"message":"hi"}}}' "-32602"
rpcerr "bare tool method is refused (tools/call only)" '{"jsonrpc":"2.0","id":1,"method":"pepperx_stats","params":{}}' "-32601"
if [ "$WARDEN" = "1" ]; then
  # Warden answers pepperx_container_list itself and checks its arguments.
  callerr "undeclared argument is refused" pepperx_container_list '{"verbose":true}' "BadRequest: Arguments have unexpected property 'verbose'"
else
  callerr "undeclared argument is refused" pepperx_stats '{"verbose":true}' "Tool 'pepperx_stats' arguments has unexpected property 'verbose'"
fi

# --- containers ---------------------------------------------------------------
call "pepperx_container_create" pepperx_container_create "{\"name\":\"$CT\",\"tags\":{\"team\":\"platform\"}}"
px_eq "created container name" "$CT" "$(tool .Name)"
if [ "$WARDEN" = "1" ]; then
  px_eq "container Id is Warden's (wct_)" "wct_" "$(tool '.Id[0:4]')"
fi
call "pepperx_container_read" pepperx_container_read "{\"container\":\"$CT\"}"
px_eq "container tags" "platform" "$(tool .Tags.team)"
call "pepperx_container_list" pepperx_container_list "{\"prefix\":\"$CT\",\"maxResults\":10}"
px_eq "list finds the container" "$CT" "$(tool '[.Objects[].Name] | join(",")')"
call "pepperx_container_enumerate" pepperx_container_enumerate '{"maxResults":10}'
call "pepperx_container_update_tags" pepperx_container_update_tags "{\"container\":\"$CT\",\"tags\":{\"env\":\"staging\"}}"

# --- objects ------------------------------------------------------------------
call "pepperx_object_write" pepperx_object_write "{\"container\":\"$CT\",\"key\":\"$KEY\",\"dataBase64\":\"aGVsbG8gZnJvbSBNQ1A=\",\"contentType\":\"text/plain\",\"labels\":[\"note\"],\"tags\":{\"source\":\"mcp\"}}"
px_eq "write result" "String 14" "$(tool '"\(.ValueType) \(.SizeBytes)"')"
call "pepperx_object_exists" pepperx_object_exists "{\"container\":\"$CT\",\"key\":\"$KEY\"}"
call "pepperx_object_read_metadata" pepperx_object_read_metadata "{\"container\":\"$CT\",\"key\":\"$KEY\"}"
px_eq "metadata type and labels" "text/plain note" "$(tool '"\(.ContentType) \(.Labels | join(","))"')"
call "pepperx_object_read" pepperx_object_read "{\"container\":\"$CT\",\"key\":\"$KEY\"}"
px_eq "read returns the bytes" "aGVsbG8gZnJvbSBNQ1A=" "$(tool .DataBase64)"
call "pepperx_object_update_metadata" pepperx_object_update_metadata "{\"container\":\"$CT\",\"key\":\"$KEY\",\"labels\":[\"note\",\"reviewed\"],\"tags\":{\"source\":\"mcp\"}}"
call "pepperx_object_enumerate" pepperx_object_enumerate "{\"container\":\"$CT\",\"maxResults\":10}"
px_eq "enumerate finds the key" "$KEY" "$(tool '[.Objects[].Key] | join(",")')"

# --- the session on another Warden replica -----------------------------------
if [ -n "$REPLICA" ]; then
  MAINEP="$EP"; EP="$REP"
  call "pepperx_object_read on the other replica" pepperx_object_read "{\"container\":\"$CT\",\"key\":\"$KEY\"}"
  px_eq "the other replica reads the bytes" "aGVsbG8gZnJvbSBNQ1A=" "$(tool .DataBase64)"
  call "pepperx_object_write on the other replica" pepperx_object_write "{\"container\":\"$CT\",\"key\":\"replica.txt\",\"dataBase64\":\"cmVwbGljYQ==\"}"
  EP="$MAINEP"
  call "pepperx_object_read of the other replica's write" pepperx_object_read "{\"container\":\"$CT\",\"key\":\"replica.txt\"}"
  px_eq "this replica reads the other replica's write" "cmVwbGljYQ==" "$(tool .DataBase64)"
  call "pepperx_object_delete (replica.txt)" pepperx_object_delete "{\"container\":\"$CT\",\"key\":\"replica.txt\"}"
fi

# --- structured values, commands, transactions --------------------------------
call "pepperx_object_write (hash)" pepperx_object_write "{\"container\":\"$CT\",\"key\":\"user:1\",\"valueType\":\"Hash\",\"value\":{\"name\":\"Ada\",\"visits\":\"42\"}}"
call "pepperx_object_read (hash)" pepperx_object_read "{\"container\":\"$CT\",\"key\":\"user:1\"}"
px_eq "hash envelope" '{"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"name":"Ada","visits":"42"}}' "$(toolc .Value)"
call "pepperx_command HINCRBY" pepperx_command "{\"container\":\"$CT\",\"key\":\"user:1\",\"command\":\"HINCRBY\",\"arguments\":[\"visits\",1]}"
px_eq "HINCRBY reply" '{"Reply":43}' "$(toolc .)"
callerr "pepperx_command PING is not allowed" pepperx_command "{\"container\":\"$CT\",\"command\":\"PING\"}" "CommandNotAllowed"
call "pepperx_transaction" pepperx_transaction "{\"container\":\"$CT\",\"commands\":[{\"key\":\"tx\",\"command\":\"SET\",\"arguments\":[\"5\"]},{\"key\":\"tx\",\"command\":\"INCRBY\",\"arguments\":[2]}]}"
px_eq "transaction replies" '{"Executed":true,"Replies":["OK",7]}' "$(toolc .)"

# --- search and admin ---------------------------------------------------------
call "pepperx_search" pepperx_search "{\"containers\":[\"$CT\"],\"maxResults\":10}"
px_eq "search finds 3 keys" "3" "$(tool '.Objects | length')"
if [ "$TENANTVIEW" = "1" ]; then
  rpcerr "pepperx_stats is for system administrators" '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_stats","arguments":{}}}' "-32041"
  rpcerr "pepperx_nodes is for system administrators" '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_nodes","arguments":{}}}' "-32041"
  rpcerr "pepperx_memory_stats is for system administrators" '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"pepperx_memory_stats","arguments":{}}}' "-32041"
  # A tenant cannot read the node's mode; a backup of its container tells it.
  post "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"pepperx_backup_create\",\"arguments\":{\"name\":\"mcp-test\",\"container\":\"$CT\"}}}"
  case "$(jb 'if .result.isError == true then .result.content[0].text elif .result != null then "ok" else "error" end')" in
    NotSupportedInMode*) MODE=Memory ;;
    ok) MODE=Durable ;;
    *) MODE=unknown ;;
  esac
  echo "       node mode: $MODE (from pepperx_backup_create)"
  if [ "$MODE" = "Memory" ]; then
    px_pass "pepperx_backup_create is refused"
  elif [ "$MODE" = "Durable" ]; then
    px_eq "backup completed" "Completed" "$(tool .State)"
    BACKUPID="$(tool .Id)"
    call "pepperx_backup_delete" pepperx_backup_delete "{\"backupId\":\"$BACKUPID\"}"
  else
    px_fail "pepperx_backup_create" "http $CODE: $(head -c 300 "$PX_WORK/body.out")"
  fi
else
  call "pepperx_stats" pepperx_stats '{}'
  MODE="$(tool .Mode)"
  echo "       node mode: $MODE"
  call "pepperx_nodes" pepperx_nodes '{}'
  call "pepperx_memory_stats" pepperx_memory_stats '{}'
  if [ "$MODE" = "Memory" ]; then
    px_eq "memory stats Applicable on a Memory node" "true" "$(tool .Applicable)"
    callerr "pepperx_backup_create is refused" pepperx_backup_create "{\"container\":\"$CT\"}" "NotSupportedInMode"
    if [ "$WARDEN" = "0" ]; then
      # Warden answers pepperx_backup_list from its own records.
      callerr "pepperx_backup_list is refused" pepperx_backup_list '{}' "NotSupportedInMode"
    fi
  else
    px_eq "memory stats not Applicable on a Durable node" "false" "$(tool .Applicable)"
    call "pepperx_backup_create" pepperx_backup_create "{\"name\":\"mcp-test\",\"container\":\"$CT\"}"
    BACKUPID="$(tool .Id)"
    px_eq "backup completed" "Completed" "$(tool .State)"
    call "pepperx_backup_delete" pepperx_backup_delete "{\"backupId\":\"$BACKUPID\"}"
  fi
fi

# --- negative: tool error is surfaced as isError, not a transport fault --------
if [ "$WARDEN" = "1" ]; then
  callerr "pepperx_container_read (missing) is a tool error" pepperx_container_read '{"container":"no-such-container-zzz"}' "NotFound: The container does not exist."
else
  callerr "pepperx_container_read (missing) is a tool error" pepperx_container_read '{"container":"no-such-container-zzz"}' "Container not found."
fi

# --- cleanup ------------------------------------------------------------------
call "pepperx_object_delete" pepperx_object_delete "{\"container\":\"$CT\",\"key\":\"$KEY\"}"
call "pepperx_container_delete" pepperx_container_delete "{\"container\":\"$CT\",\"force\":true}"
if [ "$TRANSPORT" = "http" ]; then
  CODE="$(px_run CURL -s -o /dev/null -w '%{http_code}' -X DELETE ${AUTH[@]+"${AUTH[@]}"} -H "MCP-Session-Id: $SESSION" "$EP" 2>/dev/null)"
  px_eq "DELETE ends the session" "200" "$CODE"
  post '{"jsonrpc":"2.0","id":1,"method":"ping"}'
  px_eq "ended session is 404" "404 -32001" "$CODE $(jb .error.code)"
else
  exec 3>&-
fi

px_summary
