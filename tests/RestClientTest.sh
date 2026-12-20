#!/usr/bin/env bash
#=============================================================================
# RestClientTest.sh - exercises the PepperX native REST API surface via cURL
# and jq.
#
# Usage:
#   RestClientTest.sh [--endpoint URL]
#
# Arguments (all optional):
#   --endpoint URL   Base REST endpoint. Default: http://localhost:8000
#
# PepperX REST is unauthenticated by design, so no credentials are required.
# The node's mode (Durable or Memory) is read from GET / and picks the
# expectations for the memory and backup routes. cURL and jq come from
# PEPPERX_CLIENT_CURL / PEPPERX_CLIENT_JQ, the PATH, or the images pinned in
# tests/clients.env. Exits 0 when every step passes, 1 on a mismatch, 2 on bad
# arguments, and 3 when cURL or jq is unavailable.
#=============================================================================
set -u
. "$(dirname "$0")/clients-lib.sh"

ENDPOINT="http://localhost:8000"

usage() { sed -n '2,19p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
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

CODE=""
# req NAME EXPECTED_STATUS METHOD PATH [curl args...]: body in body.out, headers in headers.out.
req() {
  local name="$1" expected="$2" method="$3" path="$4"; shift 4
  local m=(-X "$method")
  [ "$method" = "HEAD" ] && m=(--head)
  CODE="$(px_run CURL -s -o body.out -D headers.out -w '%{http_code}' "${m[@]}" "$@" "$EP$path" 2>/dev/null)"
  px_eq "$name" "$expected" "$CODE"
}
# jb FILTER: jq -r over the last body.
jb() { px_exec JQ -r "$@" < "$PX_WORK/body.out" 2>/dev/null; }
# hdr NAME: a header of the last response.
hdr() { grep -i "^$1:" "$PX_WORK/headers.out" | head -1 | cut -d' ' -f2- | tr -d '\r'; }
body() { cat "$PX_WORK/body.out"; }
JSON=(-H "Content-Type: application/json")
ENV_CT=(-H "Content-Type: application/vnd.pepperx.value+json")

CT="resttest$(px_rand)"

echo "Running REST client tests against $ENDPOINT"
echo "curl: $(px_describe CURL)    jq: $(px_describe JQ)"
echo "Test container: $CT"
echo

# --- health / discovery -------------------------------------------------------
req "GET / (server info)" 200 GET "/"
px_eq "GET / names PepperX" "PepperX" "$(jb .Name)"
MODE="$(jb .Mode)"
echo "       node mode: $MODE"
req "GET /v1.0/api/health" 200 GET "/v1.0/api/health"
px_eq "health is Healthy in the node's mode" "Healthy $MODE" "$(jb '"\(.Status) \(.Mode)"')"
req "GET /openapi.json" 200 GET "/openapi.json"
px_eq "OpenAPI is version 3" "3" "$(jb '.openapi | split(".")[0]')"
px_eq "OpenAPI lists the command route" "true" "$(jb '.paths | has("/v1.0/containers/{container}/command")')"

# --- container lifecycle ------------------------------------------------------
printf '{"Name":"%s","Tags":{"team":"platform"}}' "$CT" > "$PX_WORK/req.json"
req "PUT /v1.0/containers (create)" 201 PUT "/v1.0/containers" "${JSON[@]}" --data-binary @req.json
px_eq "created container name" "$CT" "$(jb .Name)"
req "GET /v1.0/containers/{c}" 200 GET "/v1.0/containers/$CT"
px_eq "container tags" "platform" "$(jb .Tags.team)"
req "HEAD /v1.0/containers/{c}" 200 HEAD "/v1.0/containers/$CT"
req "GET /v1.0/containers (list)" 200 GET "/v1.0/containers"
px_eq "list includes the container" "$CT" "$(jb --arg c "$CT" '.Objects[] | select(.Name == $c) | .Name')"
req "POST /v1.0/containers/enumerate" 200 POST "/v1.0/containers/enumerate" "${JSON[@]}" --data-binary '{"MaxResults":10}'
printf '{"team":"platform","env":"staging"}' > "$PX_WORK/req.json"
req "PUT /v1.0/containers/{c}/tags" 200 PUT "/v1.0/containers/$CT/tags" "${JSON[@]}" --data-binary @req.json
req "GET /v1.0/containers/{c}/cache" 200 GET "/v1.0/containers/$CT/cache"
printf '{"Enabled":true,"Policy":"LRU","MaxObjects":500,"MaxMemoryBytes":0,"EvictCount":5,"MaxCacheableObjectBytes":1048576}' > "$PX_WORK/req.json"
req "PUT /v1.0/containers/{c}/cache" 200 PUT "/v1.0/containers/$CT/cache" "${JSON[@]}" --data-binary @req.json
px_eq "cache MaxObjects applied" "500" "$(jb .MaxObjects)"

# --- object lifecycle ---------------------------------------------------------
printf 'hello pepperx\n' > "$PX_WORK/payload.bin"
PAYLOAD_MD5="$(px_md5 "$PX_WORK/payload.bin")"
req "PUT object (raw body)" 201 PUT "/v1.0/containers/$CT/object?key=hello.txt" -H "Content-Type: text/plain" --data-binary @payload.bin
px_eq "write result Md5 and ValueType" "$PAYLOAD_MD5 String" "$(jb '"\(.Md5) \(.ValueType)"')"
req "GET object" 200 GET "/v1.0/containers/$CT/object?key=hello.txt"
cmp -s "$PX_WORK/payload.bin" "$PX_WORK/body.out"; px_ok "GET object body matches" $?
req "GET object (Range)" 206 GET "/v1.0/containers/$CT/object?key=hello.txt" -H "Range: bytes=0-4"
px_eq "ranged body" "hello" "$(body)"
req "HEAD object" 200 HEAD "/v1.0/containers/$CT/object?key=hello.txt"
px_eq "HEAD x-pepperx-md5" "$PAYLOAD_MD5" "$(hdr x-pepperx-md5)"
req "GET object metadata" 200 GET "/v1.0/containers/$CT/object/metadata?key=hello.txt"
px_eq "metadata ContentType" "text/plain" "$(jb .ContentType)"
printf '{"Labels":["metric","cpu"],"Tags":{"reviewed":"true"},"ClearObject":false}' > "$PX_WORK/req.json"
req "PUT object metadata (update)" 200 PUT "/v1.0/containers/$CT/object/metadata?key=hello.txt" "${JSON[@]}" --data-binary @req.json
req "GET object metadata (after update)" 200 GET "/v1.0/containers/$CT/object/metadata?key=hello.txt"
px_eq "metadata labels" "metric,cpu" "$(jb '.Labels | join(",")')"
req "POST object (JSON body)" 201 POST "/v1.0/containers/$CT/object?key=json1" "${JSON[@]}" --data-binary '{"ContentType":"text/plain","DataBase64":"aGVsbG8="}'
req "GET object (JSON body result)" 200 GET "/v1.0/containers/$CT/object?key=json1"
px_eq "JSON body stored the decoded bytes" "hello" "$(body)"
req "GET objects (list)" 200 GET "/v1.0/containers/$CT/objects?maxResults=10"

# --- structured values (envelopes) --------------------------------------------
req "PUT hash envelope" 201 PUT "/v1.0/containers/$CT/object?key=user:1" "${ENV_CT[@]}" --data-binary '{"Type":"Hash","Value":{"name":"Ada","visits":"42"}}'
px_eq "envelope write result" "Hash 2" "$(jb '"\(.ValueType) \(.MemberCount)"')"
req "GET hash envelope" 200 GET "/v1.0/containers/$CT/object?key=user:1"
px_eq "envelope read is exact" '{"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"name":"Ada","visits":"42"}}' "$(body)"
req "HEAD hash" 200 HEAD "/v1.0/containers/$CT/object?key=user:1"
px_eq "HEAD value type and member count" "Hash 2" "$(hdr x-pepperx-value-type) $(hdr x-pepperx-member-count)"
req "POST list (inner Value)" 201 POST "/v1.0/containers/$CT/object?key=queue" "${JSON[@]}" --data-binary '{"ValueType":"List","Value":["a","b","c"]}'
req "GET list page" 200 GET "/v1.0/containers/$CT/object?key=queue&offset=1&count=1"
px_eq "list page is exact" '{"Type":"List","Encoding":"Utf8","Count":3,"Value":["b"]}' "$(body)"

# --- command interface ----------------------------------------------------------
req "POST command HINCRBY" 200 POST "/v1.0/containers/$CT/command?key=user:1" "${JSON[@]}" --data-binary '{"Command":"HINCRBY","Arguments":["visits",1]}'
px_eq "HINCRBY reply" '{"Reply":43}' "$(jb -c .)"
req "POST command HGETALL" 200 POST "/v1.0/containers/$CT/command?key=user:1" "${JSON[@]}" --data-binary '{"Command":"HGETALL"}'
px_eq "HGETALL reply is a map" '{"Reply":{"name":"Ada","visits":"43"}}' "$(jb -c .)"
req "POST command WRONGTYPE is 400" 400 POST "/v1.0/containers/$CT/command?key=user:1" "${JSON[@]}" --data-binary '{"Command":"GET"}'
px_eq "WRONGTYPE text" "CommandError WRONGTYPE Operation against a key holding the wrong kind of value" "$(jb '"\(.Error) \(.Message)"')"
req "POST command PING is not allowed" 400 POST "/v1.0/containers/$CT/command" "${JSON[@]}" --data-binary '{"Command":"PING"}'
px_eq "PING refusal" "CommandNotAllowed" "$(jb .Error)"

req "POST transaction (commit)" 200 POST "/v1.0/containers/$CT/transaction" "${JSON[@]}" --data-binary '{"Commands":[{"Key":"tx","Command":"SET","Arguments":["5"]},{"Key":"tx","Command":"INCRBY","Arguments":[2]}]}'
px_eq "transaction replies" '{"Executed":true,"Replies":["OK",7]}' "$(jb -c .)"
req "POST transaction (stale watch)" 200 POST "/v1.0/containers/$CT/transaction" "${JSON[@]}" --data-binary '{"Watch":[{"Key":"tx","Version":0}],"Commands":[{"Key":"tx","Command":"INCR"}]}'
px_eq "stale watch does not execute" '{"Executed":false,"Replies":null}' "$(jb -c .)"

# --- search -------------------------------------------------------------------
req "POST search in container" 200 POST "/v1.0/containers/$CT/objects/enumerate" "${JSON[@]}" --data-binary '{"MaxResults":100}'
px_eq "search in container keys" "hello.txt json1 queue tx user:1" "$(jb '[.Objects[].Key] | sort | join(" ")')"
req "POST search all containers" 200 POST "/v1.0/objects/enumerate" "${JSON[@]}" --data-binary '{"MaxResults":10,"Prefix":"user:"}'
req "GET indexes (none)" 200 GET "/v1.0/containers/$CT/indexes"
px_eq "no indexes" '{"Indexes":[]}' "$(jb -c .)"
req "FT.CREATE via command" 200 POST "/v1.0/containers/$CT/command" "${JSON[@]}" --data-binary '{"Command":"FT.CREATE","Arguments":["idx:users","ON","HASH","PREFIX","1","user:","SCHEMA","name","TEXT"]}'
req "GET indexes" 200 GET "/v1.0/containers/$CT/indexes"
px_eq "index listed" '{"Indexes":["idx:users"]}' "$(jb -c .)"
req "GET index details" 200 GET "/v1.0/containers/$CT/indexes/idx:users"
px_eq "index name" "idx:users" "$(jb .index_name)"
req "GET missing index is 404" 404 GET "/v1.0/containers/$CT/indexes/idx:nosuch"
req "FT.DROPINDEX via command" 200 POST "/v1.0/containers/$CT/command" "${JSON[@]}" --data-binary '{"Command":"FT.DROPINDEX","Arguments":["idx:users"]}'

# --- multipart uploads (native REST) ------------------------------------------
printf 'REST multipart body\n' > "$PX_WORK/mppart.bin"
req "POST initiate multipart" 201 POST "/v1.0/containers/$CT/multipart-uploads?key=mpkey&contentType=application/octet-stream"
UPLOADID="$(jb .UploadId)"
req "PUT upload part 1" 200 PUT "/v1.0/containers/$CT/multipart-uploads/$UPLOADID/parts/1" --data-binary @mppart.bin
PARTETAG="$(jb .ETag)"
req "GET list parts" 200 GET "/v1.0/containers/$CT/multipart-uploads/$UPLOADID/parts"
px_eq "list parts shows part 1" "1" "$(jb '[.Parts[].PartNumber] | join(",")')"
printf '{"Parts":[{"PartNumber":1,"ETag":"%s"}]}' "$PARTETAG" > "$PX_WORK/req.json"
req "POST complete multipart" 200 POST "/v1.0/containers/$CT/multipart-uploads/$UPLOADID/complete" "${JSON[@]}" --data-binary @req.json
req "GET assembled object" 200 GET "/v1.0/containers/$CT/object?key=mpkey"
cmp -s "$PX_WORK/mppart.bin" "$PX_WORK/body.out"; px_ok "assembled object body matches" $?
req "DELETE assembled object" 204 DELETE "/v1.0/containers/$CT/object?key=mpkey"

req "POST initiate multipart (abort)" 201 POST "/v1.0/containers/$CT/multipart-uploads?key=mpabort"
UPLOADID3="$(jb .UploadId)"
req "GET list-uploads (present)" 200 GET "/v1.0/containers/$CT/multipart-uploads"
px_has "list-uploads shows mpabort" "mpabort" "$(body)"
req "DELETE abort upload" 204 DELETE "/v1.0/containers/$CT/multipart-uploads/$UPLOADID3"
req "GET list-uploads (after abort)" 200 GET "/v1.0/containers/$CT/multipart-uploads"
px_hasnt "list-uploads no longer shows mpabort" "mpabort" "$(body)"
req "GET multipart-uploads missing container 404" 404 GET "/v1.0/containers/no-such-mpu-zzz/multipart-uploads"

# --- admin, settings, memory --------------------------------------------------
req "GET /v1.0/admin/stats" 200 GET "/v1.0/admin/stats"
req "GET /v1.0/admin/nodes" 200 GET "/v1.0/admin/nodes"
req "GET /v1.0/admin/settings" 200 GET "/v1.0/admin/settings"
px_eq "settings report the mode" "$MODE" "$(jb .Mode)"
px_hasnt "settings carry no S3 secret key" "SecretKey" "$(body)"
px_hasnt "settings carry no S3 access key" "AccessKey" "$(body)"
if [ "$MODE" = "Memory" ]; then
  req "GET /v1.0/admin/settings/cluster is refused" 409 GET "/v1.0/admin/settings/cluster"
else
  req "GET /v1.0/admin/settings/cluster" 200 GET "/v1.0/admin/settings/cluster"
  px_eq "settings of the cluster list the controllers" "true" "$(jb '.Controllers | length > 0')"
fi
req "GET /v1.0/admin/memory" 200 GET "/v1.0/admin/memory"
req "GET /v1.0/admin/memory/top-keys" 200 GET "/v1.0/admin/memory/top-keys?count=5"
if [ "$MODE" = "Memory" ]; then
  px_eq "top-keys Applicable on a Memory node" "true" "$(jb .Applicable)"
else
  px_eq "top-keys not Applicable on a Durable node" "false" "$(jb .Applicable)"
fi

# --- backups (Durable only; Memory answers 409) -------------------------------
if [ "$MODE" = "Durable" ]; then
  req "POST /v1.0/backups (create)" 201 POST "/v1.0/backups" "${JSON[@]}" --data-binary "{\"Name\":\"rest-test\",\"Container\":\"$CT\"}"
  BACKUPID="$(jb .Id)"
  px_eq "backup completed" "Completed" "$(jb .State)"
  req "GET /v1.0/backups (list)" 200 GET "/v1.0/backups?container=$CT"
  px_eq "backup listed" "$BACKUPID" "$(jb '.Objects[0].Id')"
  req "GET /v1.0/backups/{id}" 200 GET "/v1.0/backups/$BACKUPID"
  req "DELETE /v1.0/backups/{id}" 204 DELETE "/v1.0/backups/$BACKUPID"
else
  req "POST /v1.0/backups is refused" 409 POST "/v1.0/backups" "${JSON[@]}" --data-binary "{\"Container\":\"$CT\"}"
  px_eq "refusal names the mode" "NotSupportedInMode" "$(jb .Error)"
  req "GET /v1.0/backups is refused" 409 GET "/v1.0/backups"
  req "GET /v1.0/backups/{id} is refused" 409 GET "/v1.0/backups/bkp_none"
  req "DELETE /v1.0/backups/{id} is refused" 409 DELETE "/v1.0/backups/bkp_none"
fi

# --- request history ----------------------------------------------------------
req "GET /v1.0/api/request-history" 200 GET "/v1.0/api/request-history"
req "GET /v1.0/api/request-history/summary" 200 GET "/v1.0/api/request-history/summary"

# --- negative path ------------------------------------------------------------
req "GET missing container is 404" 404 GET "/v1.0/containers/no-such-container-zzz"

# --- cleanup ------------------------------------------------------------------
req "DELETE object" 204 DELETE "/v1.0/containers/$CT/object?key=hello.txt"
req "GET deleted object is 404" 404 GET "/v1.0/containers/$CT/object?key=hello.txt"
req "DELETE container (force)" 204 DELETE "/v1.0/containers/$CT?force=true"

px_summary
