#!/usr/bin/env bash
#=============================================================================
# McpClientTest.sh - exercises the PepperX MCP (Model Context Protocol) surface
# over the Streamable HTTP transport via cURL. MCP is JSON-RPC 2.0.
#
# Usage:
#   McpClientTest.sh [--endpoint URL]
#
# Arguments (all optional):
#   --endpoint URL   MCP Streamable HTTP endpoint. Default: http://localhost:8003/mcp
#
# MCP is unauthenticated by design, so no credentials are required. The script
# sends initialize, keeps the MCP-Session-Id the reply carries, and sends it on
# every later request; it ends the session with DELETE. Tool results are
# checked exactly with jq. cURL and jq come from PEPPERX_CLIENT_CURL /
# PEPPERX_CLIENT_JQ, the PATH, or the images pinned in tests/clients.env.
# Exits 0 when every step passes, 1 on a mismatch, 2 on bad arguments, and 3
# when cURL or jq is unavailable.
#=============================================================================
set -u
. "$(dirname "$0")/clients-lib.sh"

ENDPOINT="http://localhost:8003/mcp"

usage() { sed -n '2,20p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --endpoint) ENDPOINT="${2%/}"; shift 2 ;;
    --help|-h)  usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done

px_require CURL
px_require JQ
EP="$(px_url CURL "$ENDPOINT")"
px_make_work

SESSION=""
CODE=""
# post JSON: POST the JSON-RPC request with the session id; body in body.out.
post() {
  printf '%s' "$1" > "$PX_WORK/req.json"
  local s=()
  [ -n "$SESSION" ] && s=(-H "MCP-Session-Id: $SESSION")
  CODE="$(px_run CURL -s -o body.out -D headers.out -w '%{http_code}' -X POST \
    -H 'Content-Type: application/json' -H 'Accept: application/json, text/event-stream' \
    ${s[@]+"${s[@]}"} --data-binary @req.json "$EP" 2>/dev/null)"
}
jb() { px_exec JQ -r "$@" < "$PX_WORK/body.out" 2>/dev/null; }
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

CT="mcptest$(px_rand)"
KEY="notes/hello.txt"

echo "Running MCP client tests against $ENDPOINT"
echo "curl: $(px_describe CURL)    jq: $(px_describe JQ)"
echo "Test container: $CT"
echo

# --- handshake ----------------------------------------------------------------
post '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
px_eq "request without a session is 400" "400 -32600" "$CODE $(jb .error.code)"
post '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-03-26","capabilities":{},"clientInfo":{"name":"mcp-test","version":"1.0"}}}'
px_eq "initialize" "200 2025-03-26 PepperX" "$CODE $(jb '"\(.result.protocolVersion) \(.result.serverInfo.name)"')"
SESSION="$(grep -i '^mcp-session-id:' "$PX_WORK/headers.out" | head -1 | cut -d' ' -f2- | tr -d '\r')"
if [ -n "$SESSION" ]; then px_pass "initialize returns MCP-Session-Id"; else px_fail "initialize returns MCP-Session-Id" "no header"; fi
post '{"jsonrpc":"2.0","method":"notifications/initialized"}'
px_eq "notifications/initialized is accepted" "202" "$CODE"

post '{"jsonrpc":"2.0","id":1,"method":"tools/list"}'
px_eq "tools/list returns 28 tools" "28" "$(jb '.result.tools | length')"
px_eq "tools/list includes pepperx_command" "true" "$(jb '[.result.tools[].name] | index("pepperx_command") != null')"

post '{"jsonrpc":"2.0","id":1,"method":"ping"}'
px_eq "ping returns an empty result" "{}" "$(jb -c .result)"
rpcerr "tools/call echo is refused (no demo tools)" '{"jsonrpc":"2.0","id":1,"method":"tools/call","params":{"name":"echo","arguments":{"message":"hi"}}}' "-32602"
rpcerr "bare tool method is refused (tools/call only)" '{"jsonrpc":"2.0","id":1,"method":"pepperx_stats","params":{}}' "-32601"
callerr "undeclared argument is refused" pepperx_stats '{"verbose":true}' "Tool 'pepperx_stats' arguments has unexpected property 'verbose'"

# --- containers ---------------------------------------------------------------
call "pepperx_container_create" pepperx_container_create "{\"name\":\"$CT\",\"tags\":{\"team\":\"platform\"}}"
px_eq "created container name" "$CT" "$(tool .Name)"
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
call "pepperx_stats" pepperx_stats '{}'
MODE="$(tool .Mode)"
echo "       node mode: $MODE"
call "pepperx_nodes" pepperx_nodes '{}'
call "pepperx_memory_stats" pepperx_memory_stats '{}'
if [ "$MODE" = "Memory" ]; then
  px_eq "memory stats Applicable on a Memory node" "true" "$(tool .Applicable)"
  callerr "pepperx_backup_create is refused" pepperx_backup_create "{\"container\":\"$CT\"}" "NotSupportedInMode"
  callerr "pepperx_backup_list is refused" pepperx_backup_list '{}' "NotSupportedInMode"
else
  px_eq "memory stats not Applicable on a Durable node" "false" "$(tool .Applicable)"
  call "pepperx_backup_create" pepperx_backup_create "{\"name\":\"mcp-test\",\"container\":\"$CT\"}"
  BACKUPID="$(tool .Id)"
  px_eq "backup completed" "Completed" "$(tool .State)"
  call "pepperx_backup_delete" pepperx_backup_delete "{\"backupId\":\"$BACKUPID\"}"
fi

# --- negative: tool error is surfaced as isError, not a transport fault --------
callerr "pepperx_container_read (missing) is a tool error" pepperx_container_read '{"container":"no-such-container-zzz"}' "Container not found."

# --- cleanup ------------------------------------------------------------------
call "pepperx_object_delete" pepperx_object_delete "{\"container\":\"$CT\",\"key\":\"$KEY\"}"
call "pepperx_container_delete" pepperx_container_delete "{\"container\":\"$CT\",\"force\":true}"
CODE="$(px_run CURL -s -o /dev/null -w '%{http_code}' -X DELETE -H "MCP-Session-Id: $SESSION" "$EP" 2>/dev/null)"
px_eq "DELETE ends the session" "200" "$CODE"
post '{"jsonrpc":"2.0","id":1,"method":"ping"}'
px_eq "ended session is 404" "404 -32001" "$CODE $(jb .error.code)"

px_summary
