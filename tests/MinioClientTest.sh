#!/usr/bin/env bash
#=============================================================================
# MinioClientTest.sh - exercises the PepperX S3 surface via the MinIO client (mc).
#
# Usage:
#   MinioClientTest.sh [--endpoint URL] [--access-key KEY] [--secret-key KEY]
#                      [--other-access-key KEY --other-secret-key KEY]
#                      [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
#                      [--bucket-fixture PREFIX --bucket-fixture-count N]
#
# Arguments (all optional):
#   --endpoint URL    S3 endpoint.        Default: http://localhost:8001
#   --access-key KEY  S3 access key.      Default: $PEPPERX_S3_ACCESS_KEY or pepperx
#   --secret-key KEY  S3 secret key.      Default: $PEPPERX_S3_SECRET_KEY
#   --other-access-key, --other-secret-key
#                     Through PepperX.Warden: another tenant's credential. Adds
#                     the Warden checks: a wrong secret and the other tenant's
#                     credential are refused, and the other tenant does not
#                     list the bucket.
#   --large-object, --large-size, --large-sha256
#                     A fixture object (S26): mc cat reads it with one
#                     GetObject and its SHA-256 must match.
#   --bucket-fixture, --bucket-fixture-count
#                     Fixture buckets (S26): mc ls lists every one of them.
#
# S26 (S3_IMPROVEMENTS_PLAN.md) steps: user metadata round trip (--attr),
# conditional GET and PUT (-H carries the If-* headers), the stored checksum
# returned by stat, and mc cp --checksum, whose trailer lines end in LF rather
# than CRLF (accepted; see the S26 Log and the L4 Log). mc looks an object up
# before it removes it, so it never sends DeleteObject for a missing key: the
# idempotent delete (S03) is covered by the other clients.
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
OTHERKEY=""
OTHERSECRET=""

usage() { sed -n '2,41p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --endpoint)   ENDPOINT="${2%/}"; shift 2 ;;
    --access-key) ACCESSKEY="$2"; shift 2 ;;
    --secret-key) SECRETKEY="$2"; shift 2 ;;
    --other-access-key) OTHERKEY="$2"; shift 2 ;;
    --other-secret-key) OTHERSECRET="$2"; shift 2 ;;
    --large-object|--large-size|--large-sha256|--bucket-fixture|--bucket-fixture-count)
                  px_fixture_opt "$1" "$2"; shift 2 ;;
    --help|-h)    usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done
px_fixture_check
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
if [ -n "$OTHERKEY" ]; then
  export "MC_HOST_${ALIAS}other=${BASH_REMATCH[1]}://$OTHERKEY:$OTHERSECRET@${BASH_REMATCH[2]}"
  export "MC_HOST_${ALIAS}bad=${BASH_REMATCH[1]}://$ACCESSKEY:${SECRETKEY}x@${BASH_REMATCH[2]}"
  PX_DOCKER_ENV+=("MC_HOST_${ALIAS}other" "MC_HOST_${ALIAS}bad")
fi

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

# --- S26: the conformance features ---------------------------------------------
printf 'replacement\n' > "$PX_WORK/other.txt"
mc_ cp --attr "color=blue;Content-Disposition=inline" payload.txt "$B/meta.txt" >/dev/null 2>&1
px_ok "cp --attr (x-amz-meta-color, Content-Disposition)" $?
OUT="$(mc_ stat --json "$B/meta.txt" 2>/dev/null | jqr '"\(.metadata["X-Amz-Meta-Color"]) \(.metadata["Content-Disposition"])"')"
px_eq "stat returns the user metadata and Content-Disposition (S08)" "blue inline" "$OUT"
OUT="$(mc_ stat --json "$B/meta.txt" 2>/dev/null | jqr '.checksum.CRC64NVME // empty')"
if [ -n "$OUT" ]; then px_pass "stat returns the stored CRC64NVME (D6, S10)"; else px_fail "stat returns the stored CRC64NVME (D6, S10)" "no checksum"; fi
OUT="$(mc_ cat -H "If-None-Match: \"$PAYLOAD_MD5\"" "$B/meta.txt" 2>&1)"
px_has "cat with a matching If-None-Match is 304 (S12)" "304 Not Modified" "$OUT"
OUT="$(mc_ cat -H "If-Match: \"00000000000000000000000000000000\"" "$B/meta.txt" 2>&1)"
px_has "cat with a stale If-Match is refused (412, S12)" "pre-conditions you specified did not hold" "$OUT"
OUT="$(mc_ cat -H "If-Match: \"$PAYLOAD_MD5\"" "$B/meta.txt" 2>&1)"
px_eq "cat with a matching If-Match returns the object (S12)" "hello pepperx over mc" "$OUT"
OUT="$(mc_ cp -H "If-None-Match: *" other.txt "$B/meta.txt" 2>&1)"
px_has "cp with If-None-Match: * on an existing key is refused (412, S13)" "pre-conditions you specified did not hold" "$OUT"
OUT="$(mc_ cat "$B/meta.txt" 2>&1)"
px_eq "the refused upload changed nothing (S13)" "hello pepperx over mc" "$OUT"
mc_ cp -H "If-None-Match: *" other.txt "$B/cas.txt" >/dev/null 2>&1
px_ok "cp with If-None-Match: * on a new key (S13)" $?
OUT="$(mc_ cp -H "If-Match: \"$PAYLOAD_MD5\"" payload.txt "$B/cas.txt" 2>&1)"
px_has "cp with a stale If-Match is refused (412, S13)" "pre-conditions you specified did not hold" "$OUT"
# mc cp --checksum sends STREAMING-UNSIGNED-PAYLOAD-TRAILER with trailer lines that end in LF, not CRLF; the node's
# aws-chunked decoder accepts a bare LF on trailer lines (S26 finding, fixed after S3Server 8.3.3).
mc_ cp --checksum CRC32 payload.txt "$B/ck.txt" >/dev/null 2>&1
px_ok "cp --checksum CRC32 (LF-terminated trailer)" $?
OUT="$(mc_ cat "$B/ck.txt" 2>&1)"
px_eq "cp --checksum CRC32 stored the bytes" "hello pepperx over mc" "$OUT"
OUT="$(mc_ stat --json "$B/ck.txt" 2>/dev/null | jqr '.checksum.CRC32 // empty')"
if [ -n "$OUT" ]; then px_pass "stat returns the CRC32 mc sent in the trailer (S10)"; else px_fail "stat returns the CRC32 mc sent in the trailer (S10)" "no checksum"; fi
mc_ rm "$B/meta.txt" "$B/cas.txt" "$B/ck.txt" >/dev/null 2>&1
px_ok "rm (S26 objects)" $?

if [ -n "$PX_BUCKET_FIXTURE" ]; then
  OUT="$(mc_ ls --json "$ALIAS" 2>/dev/null | jqr '.key' | sed 's|/$||')"
  px_fixture_eq "ls lists all $PX_BUCKET_FIXTURE_COUNT fixture buckets (S04)" "$OUT"
fi
if [ -n "$PX_LARGE_OBJECT" ]; then
  OUT="$(mc_ cat "$ALIAS/$PX_LARGE_OBJECT" 2>/dev/null | px_sha256)"
  px_large_eq "cat streams the $(px_large_gib) GiB fixture in one GetObject, SHA-256 intact (S02)" "$OUT"
fi

# --- PepperX.Warden: wrong secret, another tenant -----------------------------
if [ -n "$OTHERKEY" ]; then
  mc_ ls "${ALIAS}bad/$BUCKET" >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Wrong secret refused"; else px_fail "Wrong secret refused" "the listing succeeded"; fi
  mc_ cat "${ALIAS}other/$BUCKET/hello.txt" >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Another tenant cannot read the bucket"; else px_fail "Another tenant cannot read the bucket" "the read succeeded"; fi
  OUT="$(mc_ ls --json "${ALIAS}other" 2>/dev/null)"
  px_hasnt "Another tenant does not list the bucket" "\"$BUCKET/\"" "$OUT"
fi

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
