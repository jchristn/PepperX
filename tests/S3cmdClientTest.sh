#!/usr/bin/env bash
#=============================================================================
# S3cmdClientTest.sh - exercises the PepperX S3 surface via s3cmd.
#
# Usage:
#   S3cmdClientTest.sh [--endpoint URL] [--access-key KEY] [--secret-key KEY]
#                      [--region REGION] [--other-access-key KEY --other-secret-key KEY]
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
#
# s3cmd comes from PEPPERX_CLIENT_S3CMD, the PATH, or the s3cmd image pinned in
# tests/clients.env (see clients-lib.sh). Keys travel in AWS_ACCESS_KEY_ID and
# AWS_SECRET_ACCESS_KEY, which s3cmd reads when its configuration has none, so
# they never appear on a command line. Steps marked "(S01 baseline, Sxx flips)"
# record today's behavior for a gap in S3_IMPROVEMENTS_PLAN.md; the item named
# changes them. Exits 0 when every step passes, 1 on a mismatch, 2 on bad
# arguments, and 3 when s3cmd is unavailable.
#=============================================================================
set -u
. "$(dirname "$0")/clients-lib.sh"

ENDPOINT="http://127.0.0.1:8001"
ACCESSKEY="${PEPPERX_S3_ACCESS_KEY:-pepperx}"
SECRETKEY="${PEPPERX_S3_SECRET_KEY:-pepperx}"
REGION="us-west-1"
OTHERKEY=""
OTHERSECRET=""

usage() { sed -n '2,27p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --endpoint)   ENDPOINT="${2%/}"; shift 2 ;;
    --access-key) ACCESSKEY="$2"; shift 2 ;;
    --secret-key) SECRETKEY="$2"; shift 2 ;;
    --region)     REGION="$2"; shift 2 ;;
    --other-access-key) OTHERKEY="$2"; shift 2 ;;
    --other-secret-key) OTHERSECRET="$2"; shift 2 ;;
    --help|-h)    usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done

px_require S3CMD

EP="$(px_url S3CMD "$ENDPOINT")"
if [[ ! "$EP" =~ ^(https?)://([^/]+)/?$ ]]; then echo "Bad endpoint: $ENDPOINT" >&2; exit 2; fi
HOSTPORT="${BASH_REMATCH[2]}"
SSL="--no-ssl"; [ "${BASH_REMATCH[1]}" = "https" ] && SSL="--ssl"

export AWS_ACCESS_KEY_ID="$ACCESSKEY"
export AWS_SECRET_ACCESS_KEY="$SECRETKEY"
PX_DOCKER_ENV=(AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY)

# --config=/dev/null keeps any ~/.s3cfg of the user's out of the run.
s3() { px_run S3CMD --config=/dev/null "--host=$HOSTPORT" "--host-bucket=$HOSTPORT" "$SSL" "--region=$REGION" "$@"; }

px_make_work
printf 'hello pepperx over s3cmd\n' > "$PX_WORK/payload.txt"
PAYLOAD_MD5="$(px_md5 "$PX_WORK/payload.txt")"
mkdir -p "$PX_WORK/tree/a"
printf 'one' > "$PX_WORK/tree/one.txt"
printf 'two' > "$PX_WORK/tree/a/two.txt"
px_fill "$PX_WORK/big.bin" 20971520
BUCKET="sctest$(px_rand)"

echo "Running s3cmd tests against $ENDPOINT (region $REGION)"
echo "s3cmd: $(px_describe S3CMD)"
echo "Test bucket: $BUCKET"
echo

s3 mb "s3://$BUCKET" >/dev/null 2>&1;                                 px_ok "mb (CreateBucket)" $?
OUT="$(s3 ls 2>&1)"
px_has "ls lists the bucket" "s3://$BUCKET" "$OUT"
s3 put payload.txt "s3://$BUCKET/payload.txt" >/dev/null 2>&1;         px_ok "put (PutObject)" $?
s3 get --force "s3://$BUCKET/payload.txt" got.txt >/dev/null 2>&1;    px_ok "get (GetObject)" $?
cmp -s "$PX_WORK/payload.txt" "$PX_WORK/got.txt";                     px_ok "get is byte-identical" $?
OUT="$(s3 info "s3://$BUCKET/payload.txt" 2>&1)"
px_has "info reports the MD5" "MD5 sum:   $PAYLOAD_MD5" "$OUT"
px_has "info reports STANDARD storage" "Storage:   STANDARD" "$OUT"
# s3cmd keeps file attributes (mtime, mode, owner) in x-amz-meta-s3cmd-attrs, which the node drops today.
px_hasnt "file attributes are not kept (S01 baseline, S08 flips)" "s3cmd-attrs" "$OUT"
OUT="$(s3 info "s3://$BUCKET" 2>&1)"
px_has "info on the bucket reports the region" "Location:  $REGION" "$OUT"
s3 put big.bin "s3://$BUCKET/big.bin" >/dev/null 2>&1;                px_ok "put 20 MiB (multipart)" $?
s3 get --force "s3://$BUCKET/big.bin" big.out >/dev/null 2>&1;        px_ok "get 20 MiB" $?
cmp -s "$PX_WORK/big.bin" "$PX_WORK/big.out";                         px_ok "20 MiB round trip byte-identical" $?
s3 sync tree/ "s3://$BUCKET/tree/" >/dev/null 2>&1;                   px_ok "sync a directory up" $?
OUT="$(s3 ls -r "s3://$BUCKET/tree/" 2>&1 | awk '{print $4}' | sort | tr '\n' ' ' | sed 's/ $//')"
px_eq "ls -r lists every key" "s3://$BUCKET/tree/a/two.txt s3://$BUCKET/tree/one.txt" "$OUT"
s3 cp "s3://$BUCKET/payload.txt" "s3://$BUCKET/copy.txt" >/dev/null 2>&1; px_ok "cp (CopyObject)" $?

# S16: a bucket with ACLs disabled (BucketOwnerEnforced). info reads the ACL; a private ACL is accepted (it changes
# nothing); a public one is refused, as Amazon S3 refuses it on such a bucket.
OUT="$(s3 info "s3://$BUCKET/payload.txt" 2>&1)"
px_has "info reports the owner's FULL_CONTROL (S16)" ": FULL_CONTROL" "$OUT"
s3 setacl --acl-private "s3://$BUCKET/payload.txt" >/dev/null 2>&1;  px_ok "setacl --acl-private (S16)" $?
OUT="$(s3 setacl --acl-public "s3://$BUCKET/payload.txt" 2>&1)"
px_has "setacl --acl-public is AccessControlListNotSupported (S16)" "AccessControlListNotSupported" "$OUT"

# --- PepperX.Warden: wrong secret, another tenant -----------------------------
if [ -n "$OTHERKEY" ]; then
  AWS_SECRET_ACCESS_KEY="${SECRETKEY}x" s3 ls "s3://$BUCKET" >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Wrong secret refused"; else px_fail "Wrong secret refused" "the listing succeeded"; fi
  AWS_ACCESS_KEY_ID="$OTHERKEY" AWS_SECRET_ACCESS_KEY="$OTHERSECRET" s3 get --force "s3://$BUCKET/payload.txt" other.txt >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Another tenant cannot read the bucket"; else px_fail "Another tenant cannot read the bucket" "the read succeeded"; fi
  OUT="$(AWS_ACCESS_KEY_ID="$OTHERKEY" AWS_SECRET_ACCESS_KEY="$OTHERSECRET" s3 ls 2>&1)"
  px_hasnt "Another tenant does not list the bucket" "$BUCKET" "$OUT"
fi

s3 del "s3://$BUCKET/copy.txt" >/dev/null 2>&1;                       px_ok "del (DeleteObject)" $?
OUT="$(s3 del "s3://$BUCKET/copy.txt" 2>&1)"
px_has "del of a missing key is NoSuchKey (S01 baseline, S03 flips)" "404 (NoSuchKey)" "$OUT"
s3 rb --recursive --force "s3://$BUCKET" >/dev/null 2>&1;             px_ok "rb --recursive (empty and delete the bucket)" $?
OUT="$(s3 ls 2>&1)"
px_hasnt "the bucket is gone" "s3://$BUCKET" "$OUT"

px_summary
