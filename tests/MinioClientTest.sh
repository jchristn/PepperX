#!/usr/bin/env bash
#=============================================================================
# MinioClientTest.sh - exercises the PepperX S3 surface via the MinIO client (mc).
#
# Usage:
#   MinioClientTest.sh [--endpoint URL] [--access-key KEY] [--secret-key KEY]
#
# Arguments (all optional):
#   --endpoint URL    S3 endpoint.        Default: http://localhost:8001
#   --access-key KEY  S3 access key.      Default: $PEPPERX_S3_ACCESS_KEY or pepperx
#   --secret-key KEY  S3 secret key.      Default: $PEPPERX_S3_SECRET_KEY
#
# mc refuses a secret key shorter than 8 characters, and the node's default
# (pepperx) is 7, so give the node a longer S3.StaticSecretKey and pass it here.
# The keys reach mc through MC_HOST_<alias> in the environment, never on a
# command line. mc comes from PEPPERX_CLIENT_MC, the PATH, or the image pinned
# in tests/clients.env; jq likewise (PEPPERX_CLIENT_JQ). Exits 0 when every step
# passes, 1 on a mismatch, 2 on bad arguments, and 3 when mc or jq is
# unavailable.
#=============================================================================
set -u
. "$(dirname "$0")/clients-lib.sh"

ENDPOINT="http://localhost:8001"
ACCESSKEY="${PEPPERX_S3_ACCESS_KEY:-pepperx}"
SECRETKEY="${PEPPERX_S3_SECRET_KEY:-}"

usage() { sed -n '2,21p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --endpoint)   ENDPOINT="${2%/}"; shift 2 ;;
    --access-key) ACCESSKEY="$2"; shift 2 ;;
    --secret-key) SECRETKEY="$2"; shift 2 ;;
    --help|-h)    usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done
if [ ${#SECRETKEY} -lt 8 ]; then
  echo "mc needs a secret key of at least 8 characters: pass --secret-key (or PEPPERX_S3_SECRET_KEY) matching the node's S3.StaticSecretKey." >&2
  exit 2
fi

px_require MC
px_require JQ

EP="$(px_url MC "$ENDPOINT")"
if [[ ! "$EP" =~ ^(https?)://(.*)$ ]]; then echo "Bad endpoint: $ENDPOINT" >&2; exit 2; fi
ALIAS="pxtest$(px_rand)"
export "MC_HOST_$ALIAS=${BASH_REMATCH[1]}://$ACCESSKEY:$SECRETKEY@${BASH_REMATCH[2]}"
PX_DOCKER_ENV=("MC_HOST_$ALIAS")

mc_() { px_run MC --no-color "$@"; }
jqr() { px_exec JQ -r "$@"; }

px_make_work
printf 'hello pepperx over mc\n' > "$PX_WORK/payload.txt"
PAYLOAD_MD5="$(px_md5 "$PX_WORK/payload.txt")"
PAYLOAD_LEN="$(wc -c < "$PX_WORK/payload.txt" | tr -d ' ')"
mkdir -p "$PX_WORK/tree/a/b" "$PX_WORK/back"
printf 'one' > "$PX_WORK/tree/one.txt"
printf 'two' > "$PX_WORK/tree/a/two.txt"
printf 'three' > "$PX_WORK/tree/a/b/three.txt"

BUCKET="mctest$(px_rand)"
B="$ALIAS/$BUCKET"

echo "Running MinIO client (mc) tests against $ENDPOINT"
echo "mc: $(px_describe MC)    jq: $(px_describe JQ)"
echo "Test bucket: $BUCKET"
echo

mc_ mb "$B" >/dev/null 2>&1; px_ok "mb (make bucket)" $?
OUT="$(mc_ ls --json "$ALIAS" 2>/dev/null | jqr --arg b "$BUCKET/" 'select(.key == $b) | .key')"
px_eq "ls (list buckets) shows the bucket" "$BUCKET/" "$OUT"

mc_ cp payload.txt "$B/hello.txt" >/dev/null 2>&1; px_ok "cp (put object)" $?
OUT="$(mc_ stat --json "$B/hello.txt" 2>/dev/null | jqr '"\(.size) \(.etag)"')"
px_eq "stat (size and ETag)" "$PAYLOAD_LEN $PAYLOAD_MD5" "$OUT"
OUT="$(mc_ stat --json "$B/hello.txt" 2>/dev/null | jqr '.metadata["X-Amz-Meta-Pepperx-Value-Type"]')"
px_eq "stat (value type metadata)" "String" "$OUT"

mc_ cp "$B/hello.txt" download.txt >/dev/null 2>&1; px_ok "cp (get object)" $?
cmp -s "$PX_WORK/payload.txt" "$PX_WORK/download.txt"; px_ok "cp (get) byte-identical" $?

OUT="$(mc_ cat "$B/hello.txt" 2>&1)"
px_eq "cat (read object)" "hello pepperx over mc" "$OUT"

mc_ cp "$B/hello.txt" "$B/copy.txt" >/dev/null 2>&1; px_ok "cp (server-side copy)" $?
OUT="$(mc_ stat --json "$B/copy.txt" 2>/dev/null | jqr '"\(.size) \(.etag)"')"
px_eq "stat (copy has the same size and ETag)" "$PAYLOAD_LEN $PAYLOAD_MD5" "$OUT"
mc_ rm "$B/copy.txt" >/dev/null 2>&1; px_ok "rm (copied object)" $?

mc_ mirror tree "$B/tree" >/dev/null 2>&1; px_ok "mirror (local to bucket)" $?
OUT="$(mc_ ls --recursive --json "$B" 2>/dev/null | jqr '"\(.key):\(.size)"' | tr '\n' ' ' | sed 's/ $//')"
px_eq "ls --recursive (keys and sizes)" "hello.txt:$PAYLOAD_LEN tree/a/b/three.txt:5 tree/a/two.txt:3 tree/one.txt:3" "$OUT"
mc_ cp --recursive "$B/tree/" back/ >/dev/null 2>&1; px_ok "cp --recursive (bucket to local)" $?
diff -r "$PX_WORK/tree" "$PX_WORK/back" >/dev/null 2>&1; px_ok "round-trip identical" $?

# --- multipart (mc cp splits a large object into parts) ----------------------
px_fill "$PX_WORK/big.bin" 41943040
mc_ cp big.bin "$B/big.bin" >/dev/null 2>&1; px_ok "cp (multipart put, 40 MiB)" $?
OUT="$(mc_ stat --json "$B/big.bin" 2>/dev/null | jqr '.etag')"
if [[ "$OUT" =~ ^[0-9a-f]{32}-[0-9]+$ ]]; then px_pass "stat (multipart ETag has the -N suffix)"; else px_fail "stat (multipart ETag has the -N suffix)" "got $OUT"; fi
mc_ cp "$B/big.bin" big.out >/dev/null 2>&1; px_ok "cp (multipart get)" $?
cmp -s "$PX_WORK/big.bin" "$PX_WORK/big.out"; px_ok "multipart round-trip byte-identical" $?
mc_ rm "$B/big.bin" >/dev/null 2>&1; px_ok "rm (multipart result)" $?

# --- tags ---------------------------------------------------------------------
mc_ tag set "$B" "team=platform" >/dev/null 2>&1; px_ok "tag set (bucket)" $?
OUT="$(mc_ tag list --json "$B" 2>/dev/null | jqr '.tagset.team')"
px_eq "tag list (bucket)" "platform" "$OUT"
mc_ tag remove "$B" >/dev/null 2>&1; px_ok "tag remove (bucket)" $?
mc_ tag set "$B/hello.txt" "env=prod" >/dev/null 2>&1; px_ok "tag set (object)" $?
OUT="$(mc_ tag list --json "$B/hello.txt" 2>/dev/null | jqr '.tagset.env')"
px_eq "tag list (object)" "prod" "$OUT"
mc_ tag remove "$B/hello.txt" >/dev/null 2>&1; px_ok "tag remove (object)" $?

# --- cleanup ------------------------------------------------------------------
OUT="$(mc_ rm --recursive --force --json "$B" 2>/dev/null | jqr -s '[.[] | select(.status == "success")] | length')"
px_eq "rm --recursive removes 4 objects" "4" "$OUT"
OUT="$(mc_ ls --recursive --json "$B" 2>/dev/null | jqr -s 'length')"
px_eq "bucket is empty" "0" "$OUT"
mc_ rb "$B" >/dev/null 2>&1; px_ok "rb (remove bucket)" $?

# --- versioning ---------------------------------------------------------------
VB="$ALIAS/mcver$(px_rand)"
mc_ mb "$VB" >/dev/null 2>&1; px_ok "mb (versioning bucket)" $?
mc_ version enable "$VB" >/dev/null 2>&1; px_ok "version enable" $?
OUT="$(mc_ version info --json "$VB" 2>/dev/null | jqr '.versioning.status')"
px_eq "version info is Enabled" "Enabled" "$OUT"
printf 'version one' > "$PX_WORK/v1.txt"
printf 'version two' > "$PX_WORK/v2.txt"
mc_ cp v1.txt "$VB/doc.txt" >/dev/null 2>&1; px_ok "cp (first version)" $?
mc_ cp v2.txt "$VB/doc.txt" >/dev/null 2>&1; px_ok "cp (second version)" $?
OUT="$(mc_ ls --versions --json "$VB" 2>/dev/null | jqr -s 'length')"
px_eq "ls --versions lists two versions" "2" "$OUT"
mc_ rm "$VB/doc.txt" >/dev/null 2>&1; px_ok "rm (leaves a delete marker)" $?
OUT="$(mc_ ls --json "$VB" 2>/dev/null | jqr -s 'length')"
px_eq "ls leaves the deleted key out" "0" "$OUT"
OUT="$(mc_ ls --versions --json "$VB" 2>/dev/null | jqr -s '[.[] | select(.isDeleteMarker == true)] | length')"
px_eq "ls --versions shows the delete marker" "1" "$OUT"
mc_ undo "$VB/doc.txt" --force >/dev/null 2>&1; px_ok "undo (removes the delete marker)" $?
OUT="$(mc_ cat "$VB/doc.txt" 2>&1)"
px_eq "undo restores the second version" "version two" "$OUT"
mc_ rm --recursive --versions --force "$VB" >/dev/null 2>&1; px_ok "rm --versions (every version)" $?
mc_ rb "$VB" >/dev/null 2>&1; px_ok "rb (versioning bucket)" $?

px_summary
