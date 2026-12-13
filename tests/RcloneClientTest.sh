#!/usr/bin/env bash
#=============================================================================
# RcloneClientTest.sh - exercises the PepperX S3 surface via rclone.
#
# Usage:
#   RcloneClientTest.sh [--endpoint URL] [--access-key KEY] [--secret-key KEY]
#                       [--region REGION] [--other-access-key KEY --other-secret-key KEY]
#                       [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
#                       [--bucket-fixture PREFIX --bucket-fixture-count N]
#
# Arguments (all optional):
#   --endpoint URL    S3 endpoint.        Default: http://127.0.0.1:8001
#   --access-key KEY  S3 access key.      Default: $PEPPERX_S3_ACCESS_KEY or pepperx
#   --secret-key KEY  S3 secret key.      Default: $PEPPERX_S3_SECRET_KEY or pepperx
#   --region REGION   S3 region.          Default: us-west-1
#   --other-access-key, --other-secret-key
#                     Through PepperX.Warden: another tenant's credential. Adds
#                     the Warden checks: a wrong secret and the other tenant's
#                     credential are refused, and the other tenant does not
#                     list the bucket.
#   --large-object, --large-size, --large-sha256
#                     A fixture object (S26): rclone cat reads it with one
#                     GetObject and its SHA-256 must match.
#   --bucket-fixture, --bucket-fixture-count
#                     Fixture buckets (S26): lsd lists every one of them.
#
# S26 (S3_IMPROVEMENTS_PLAN.md) steps: user metadata round trip (--metadata-set),
# conditional GET and PUT (--header-download and --header-upload carry the
# If-* headers), MD5 upload and verified download (check --download, md5sum),
# and DeleteObject of a missing key, sent twice (delete --no-traverse
# --files-from with --s3-no-head-object, so rclone does not look first).
#
# rclone comes from PEPPERX_CLIENT_RCLONE, the PATH, or the rclone/rclone image
# pinned in tests/clients.env (see clients-lib.sh). The remote is configured
# with RCLONE_CONFIG_<REMOTE>_* variables, so keys never appear on a command
# line. Steps marked "(S01 baseline, Sxx flips)" record today's behavior for a
# gap in S3_IMPROVEMENTS_PLAN.md; the item named changes them. Exits 0 when
# every step passes, 1 on a mismatch, 2 on bad arguments, and 3 when rclone is
# unavailable.
#=============================================================================
set -u
. "$(dirname "$0")/clients-lib.sh"

ENDPOINT="http://127.0.0.1:8001"
ACCESSKEY="${PEPPERX_S3_ACCESS_KEY:-pepperx}"
SECRETKEY="${PEPPERX_S3_SECRET_KEY:-pepperx}"
REGION="us-west-1"
OTHERKEY=""
OTHERSECRET=""

usage() { sed -n '2,40p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --endpoint)   ENDPOINT="${2%/}"; shift 2 ;;
    --access-key) ACCESSKEY="$2"; shift 2 ;;
    --secret-key) SECRETKEY="$2"; shift 2 ;;
    --region)     REGION="$2"; shift 2 ;;
    --other-access-key) OTHERKEY="$2"; shift 2 ;;
    --other-secret-key) OTHERSECRET="$2"; shift 2 ;;
    --large-object|--large-size|--large-sha256|--bucket-fixture|--bucket-fixture-count)
                  px_fixture_opt "$1" "$2"; shift 2 ;;
    --help|-h)    usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done
px_fixture_check

px_require RCLONE

EP="$(px_url RCLONE "$ENDPOINT")"
# remote NAME KEY SECRET: define an S3 remote in the environment.
remote() {
  export "RCLONE_CONFIG_$1_TYPE=s3"
  export "RCLONE_CONFIG_$1_PROVIDER=Other"
  export "RCLONE_CONFIG_$1_ENDPOINT=$EP"
  export "RCLONE_CONFIG_$1_REGION=$REGION"
  export "RCLONE_CONFIG_$1_FORCE_PATH_STYLE=true"
  export "RCLONE_CONFIG_$1_ACCESS_KEY_ID=$2"
  export "RCLONE_CONFIG_$1_SECRET_ACCESS_KEY=$3"
  PX_DOCKER_ENV+=("RCLONE_CONFIG_$1_TYPE" "RCLONE_CONFIG_$1_PROVIDER" "RCLONE_CONFIG_$1_ENDPOINT" "RCLONE_CONFIG_$1_REGION"
                  "RCLONE_CONFIG_$1_FORCE_PATH_STYLE" "RCLONE_CONFIG_$1_ACCESS_KEY_ID" "RCLONE_CONFIG_$1_SECRET_ACCESS_KEY")
}
# Keep any rclone.conf of the user's out of the run.
export RCLONE_CONFIG=/dev/null
PX_DOCKER_ENV=(RCLONE_CONFIG)
remote PX "$ACCESSKEY" "$SECRETKEY"
[ -n "$OTHERKEY" ] && remote OTHER "$OTHERKEY" "$OTHERSECRET" && remote BAD "$ACCESSKEY" "${SECRETKEY}x"

rc() { px_run RCLONE --retries 1 --low-level-retries 1 "$@"; }

px_make_work
printf 'hello pepperx over rclone\n' > "$PX_WORK/payload.txt"
mkdir -p "$PX_WORK/tree/a/b"
printf 'one' > "$PX_WORK/tree/one.txt"
printf 'two' > "$PX_WORK/tree/a/two.txt"
printf 'three' > "$PX_WORK/tree/a/b/three.txt"
px_fill "$PX_WORK/big.bin" 20971520
touch -t 200102030405.06 "$PX_WORK/payload.txt"
BUCKET="rctest$(px_rand)"

echo "Running rclone tests against $ENDPOINT (region $REGION)"
echo "rclone: $(px_describe RCLONE)"
echo "Test bucket: $BUCKET"
echo

rc mkdir "PX:$BUCKET" >/dev/null 2>&1;                               px_ok "mkdir (CreateBucket)" $?
OUT="$(rc lsd PX: 2>/dev/null)"
px_has "lsd lists the bucket" "$BUCKET" "$OUT"
rc copyto payload.txt "PX:$BUCKET/payload.txt" >/dev/null 2>&1;      px_ok "copyto (PutObject)" $?
OUT="$(rc cat "PX:$BUCKET/payload.txt" 2>/dev/null)"
px_eq "cat (GetObject)" "hello pepperx over rclone" "$OUT"
OUT="$(rc size --json "PX:$BUCKET/payload.txt" 2>/dev/null)"
px_has "size reports the length" '"bytes":26' "$OUT"
rc copy tree "PX:$BUCKET/tree" >/dev/null 2>&1;                      px_ok "copy a directory" $?
OUT="$(rc lsf -R --files-only "PX:$BUCKET/tree" 2>/dev/null | sort | tr '\n' ' ' | sed 's/ $//')"
px_eq "lsf -R lists every key" "a/b/three.txt a/two.txt one.txt" "$OUT"
rc check tree "PX:$BUCKET/tree" >/dev/null 2>&1;                     px_ok "check (sizes and MD5 match)" $?
rc sync "PX:$BUCKET/tree" back >/dev/null 2>&1;                      px_ok "sync back down" $?
diff -r "$PX_WORK/tree" "$PX_WORK/back" >/dev/null 2>&1;             px_ok "sync back is identical" $?
OUT="$(rc copy --checksum --dry-run tree "PX:$BUCKET/tree" 2>&1)"
px_hasnt "a second copy --checksum up would transfer nothing (S12)" "Skipped copy" "$OUT"
OUT="$(rc sync --checksum --dry-run "PX:$BUCKET/tree" back 2>&1)"
px_hasnt "a second sync --checksum down would transfer nothing (S12)" "Skipped copy" "$OUT"
printf 'changed\n' > "$PX_WORK/tree/one.txt"
OUT="$(rc copy --checksum --dry-run tree "PX:$BUCKET/tree" 2>&1)"
px_has "a changed file would be copied by copy --checksum" "Skipped copy" "$OUT"
rc copyto big.bin "PX:$BUCKET/big.bin" >/dev/null 2>&1;              px_ok "copyto 20 MiB (multipart)" $?
rc copyto "PX:$BUCKET/big.bin" big.out >/dev/null 2>&1;              px_ok "copyto 20 MiB down" $?
cmp -s "$PX_WORK/big.bin" "$PX_WORK/big.out";                        px_ok "20 MiB round trip byte-identical" $?
rc copyto "PX:$BUCKET/payload.txt" "PX:$BUCKET/copy.txt" >/dev/null 2>&1; px_ok "server-side copy (CopyObject)" $?

# rclone keeps a file's mtime in x-amz-meta-mtime, which the node stores and returns (S08).
OUT="$(rc lsjson "PX:$BUCKET/payload.txt" 2>/dev/null)"
px_has "mtime is kept (S08)" '"ModTime":"2001-02-03' "$OUT"

# --- S26: the conformance features ---------------------------------------------
PAYLOAD_MD5="$(px_md5 "$PX_WORK/payload.txt")"
printf 'replacement\n' > "$PX_WORK/other.txt"
rc copyto --metadata --metadata-set color=blue --metadata-set content-disposition=inline payload.txt "PX:$BUCKET/meta.txt" >/dev/null 2>&1
px_ok "copyto --metadata-set (x-amz-meta-color, Content-Disposition)" $?
OUT="$(rc lsjson --metadata "PX:$BUCKET/meta.txt" 2>/dev/null)"
px_has "lsjson --metadata returns the user metadata (S08)" '"color":"blue"' "$OUT"
px_has "lsjson --metadata returns Content-Disposition (S08)" '"content-disposition":"inline"' "$OUT"
OUT="$(rc cat --header-download "If-None-Match: \"$PAYLOAD_MD5\"" "PX:$BUCKET/payload.txt" 2>&1)"
px_has "cat with a matching If-None-Match is 304 (S12)" "StatusCode: 304" "$OUT"
OUT="$(rc cat --header-download "If-Match: \"00000000000000000000000000000000\"" "PX:$BUCKET/payload.txt" 2>&1)"
px_has "cat with a stale If-Match is 412 PreconditionFailed (S12)" "PreconditionFailed" "$OUT"
OUT="$(rc cat --header-download "If-Match: \"$PAYLOAD_MD5\"" "PX:$BUCKET/payload.txt" 2>&1)"
px_eq "cat with a matching If-Match returns the object (S12)" "hello pepperx over rclone" "$OUT"
# --no-check-dest makes rclone upload without comparing first, so the header decides.
OUT="$(rc copyto --no-check-dest --header-upload "If-None-Match: *" other.txt "PX:$BUCKET/payload.txt" 2>&1)"
px_has "copyto with If-None-Match: * on an existing key is 412 (S13)" "PreconditionFailed" "$OUT"
OUT="$(rc cat "PX:$BUCKET/payload.txt" 2>/dev/null)"
px_eq "the refused upload changed nothing (S13)" "hello pepperx over rclone" "$OUT"
rc copyto --no-check-dest --header-upload "If-None-Match: *" other.txt "PX:$BUCKET/cas.txt" >/dev/null 2>&1
px_ok "copyto with If-None-Match: * on a new key (S13)" $?
OUT="$(rc copyto --no-check-dest --header-upload "If-Match: \"$PAYLOAD_MD5\"" payload.txt "PX:$BUCKET/cas.txt" 2>&1)"
px_has "copyto with a stale If-Match is 412 (S13)" "PreconditionFailed" "$OUT"
OUT="$(rc md5sum "PX:$BUCKET/payload.txt" 2>/dev/null | cut -d' ' -f1)"
px_eq "md5sum reports the stored MD5 (S09)" "$PAYLOAD_MD5" "$OUT"
rc check --download back "PX:$BUCKET/tree" >/dev/null 2>&1
px_ok "check --download (every byte read back and compared)" $?
printf 'cas.txt\n' > "$PX_WORK/delete.txt"
OUT="$(rc delete -v --no-traverse --files-from delete.txt --s3-no-head-object "PX:$BUCKET" 2>&1)"
px_has "delete --no-traverse sends DeleteObject (S03)" "cas.txt: Deleted" "$OUT"
OUT="$(rc delete -v --no-traverse --files-from delete.txt --s3-no-head-object "PX:$BUCKET" 2>&1)"
px_has "DeleteObject of the same, now missing, key succeeds again (S03)" "cas.txt: Deleted" "$OUT"
rc deletefile "PX:$BUCKET/meta.txt" >/dev/null 2>&1

if [ -n "$PX_BUCKET_FIXTURE" ]; then
  OUT="$(rc lsd PX: 2>/dev/null | awk '{print $NF}')"
  px_fixture_eq "lsd lists all $PX_BUCKET_FIXTURE_COUNT fixture buckets (S04)" "$OUT"
fi
if [ -n "$PX_LARGE_OBJECT" ]; then
  OUT="$(rc cat "PX:$PX_LARGE_OBJECT" 2>/dev/null | px_sha256)"
  px_large_eq "cat streams the $(px_large_gib) GiB fixture in one GetObject, SHA-256 intact (S02)" "$OUT"
fi

# --- PepperX.Warden: wrong secret, another tenant -----------------------------
if [ -n "$OTHERKEY" ]; then
  rc lsf "BAD:$BUCKET" >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Wrong secret refused"; else px_fail "Wrong secret refused" "the listing succeeded"; fi
  rc cat "OTHER:$BUCKET/payload.txt" >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Another tenant cannot read the bucket"; else px_fail "Another tenant cannot read the bucket" "the read succeeded"; fi
  OUT="$(rc lsd OTHER: 2>/dev/null)"
  px_hasnt "Another tenant does not list the bucket" "$BUCKET" "$OUT"
fi

rc deletefile "PX:$BUCKET/copy.txt" >/dev/null 2>&1;                  px_ok "deletefile (DeleteObject)" $?
# deletefile of a missing file fails in rclone itself (it looks the file up first), so the repeat is "delete".
rc delete "PX:$BUCKET/copy.txt" >/dev/null 2>&1;                      px_ok "delete of the deleted file succeeds (S03)" $?
rc purge "PX:$BUCKET" >/dev/null 2>&1;                               px_ok "purge (empty and delete the bucket)" $?
OUT="$(rc lsd PX: 2>/dev/null)"
px_hasnt "the bucket is gone" "$BUCKET" "$OUT"

px_summary
