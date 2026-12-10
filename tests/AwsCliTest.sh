#!/usr/bin/env bash
#=============================================================================
# AwsCliTest.sh - exercises the PepperX S3-compatible surface via the AWS CLI.
#
# Usage:
#   AwsCliTest.sh [--endpoint URL] [--access-key KEY] [--secret-key KEY]
#                 [--region REGION] [--other-access-key KEY --other-secret-key KEY]
#
# Arguments (all optional):
#   --endpoint URL    S3 endpoint.        Default: http://localhost:8001
#   --access-key KEY  S3 access key.      Default: $PEPPERX_S3_ACCESS_KEY or pepperx
#   --secret-key KEY  S3 secret key.      Default: $PEPPERX_S3_SECRET_KEY or pepperx
#   --region REGION   S3 region.          Default: us-west-1
#   --other-access-key, --other-secret-key
#                     Through PepperX.Warden: another tenant's credential. Adds
#                     the Warden checks: a wrong secret, the other tenant's
#                     credential, and an expired presigned URL are refused.
#
# The AWS CLI comes from PEPPERX_CLIENT_AWS, the PATH, or the amazon/aws-cli
# image pinned in tests/clients.env (see clients-lib.sh). Keys travel in
# AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY, never on a command line.
# Exits 0 when every step passes, 1 on a mismatch, 2 on bad arguments, and 3
# when the AWS CLI is unavailable.
#=============================================================================
set -u
. "$(dirname "$0")/clients-lib.sh"

ENDPOINT="http://localhost:8001"
ACCESSKEY="${PEPPERX_S3_ACCESS_KEY:-pepperx}"
SECRETKEY="${PEPPERX_S3_SECRET_KEY:-pepperx}"
REGION="us-west-1"

OTHERKEY=""
OTHERSECRET=""

usage() { sed -n '2,25p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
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

px_require AWS

export AWS_ACCESS_KEY_ID="$ACCESSKEY"
export AWS_SECRET_ACCESS_KEY="$SECRETKEY"
export AWS_DEFAULT_REGION="$REGION"
export AWS_EC2_METADATA_DISABLED=true
# AWS CLI v2.23+ adds default integrity checksums that non-AWS servers may reject.
export AWS_REQUEST_CHECKSUM_CALCULATION=when_required
export AWS_RESPONSE_CHECKSUM_VALIDATION=when_required
PX_DOCKER_ENV=(AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY AWS_DEFAULT_REGION AWS_EC2_METADATA_DISABLED AWS_REQUEST_CHECKSUM_CALCULATION AWS_RESPONSE_CHECKSUM_VALIDATION)

EP="$(px_url AWS "$ENDPOINT")"
aws_() { px_run AWS --endpoint-url "$EP" --no-cli-pager --output json "$@"; }
awst() { px_run AWS --endpoint-url "$EP" --no-cli-pager --output text "$@"; }

px_make_work
printf 'hello pepperx over s3\n' > "$PX_WORK/payload.txt"
PAYLOAD_MD5="$(px_md5 "$PX_WORK/payload.txt")"
PAYLOAD_LEN="$(wc -c < "$PX_WORK/payload.txt" | tr -d ' ')"
BUCKET="awstest$(px_rand)"

echo "Running AWS CLI S3 tests against $ENDPOINT (region $REGION)"
echo "AWS CLI: $(px_describe AWS)"
echo "Test bucket: $BUCKET"
echo

aws_ s3api list-buckets >/dev/null 2>&1;                      px_ok "ListBuckets" $?
aws_ s3api create-bucket --bucket "$BUCKET" >/dev/null 2>&1;   px_ok "CreateBucket" $?
aws_ s3api head-bucket --bucket "$BUCKET" >/dev/null 2>&1;     px_ok "HeadBucket" $?
OUT="$(awst s3api get-bucket-location --bucket "$BUCKET" 2>&1)"
px_eq "GetBucketLocation is the region" "$REGION" "$OUT"

OUT="$(awst s3api put-object --bucket "$BUCKET" --key hello.txt --body payload.txt --content-type text/x-pepperx --query ETag 2>&1)"
px_eq "PutObject ETag is the MD5 of the body" "\"$PAYLOAD_MD5\"" "$OUT"

aws_ s3api put-object --bucket "$BUCKET" --key second.txt --body payload.txt >/dev/null 2>&1
px_ok "PutObject (second)" $?

OUT="$(awst s3api head-object --bucket "$BUCKET" --key hello.txt --query "join(' ', [ETag,to_string(ContentLength),ContentType])" 2>&1)"
px_eq "HeadObject ETag, length, and type" "\"$PAYLOAD_MD5\" $PAYLOAD_LEN text/x-pepperx" "$OUT"

OUT="$(awst s3api copy-object --bucket "$BUCKET" --key copy.txt --copy-source "$BUCKET/hello.txt" --query CopyObjectResult.ETag 2>&1)"
px_eq "CopyObject (COPY) ETag" "\"$PAYLOAD_MD5\"" "$OUT"

OUT="$(awst s3api head-object --bucket "$BUCKET" --key copy.txt --query "join(' ', [ETag,ContentType])" 2>&1)"
px_eq "CopyObject (COPY) keeps the content type" "\"$PAYLOAD_MD5\" text/x-pepperx" "$OUT"

aws_ s3api copy-object --bucket "$BUCKET" --key copy.txt --copy-source "$BUCKET/hello.txt" --metadata-directive REPLACE --content-type application/json >/dev/null 2>&1
px_ok "CopyObject (metadata REPLACE)" $?

OUT="$(awst s3api head-object --bucket "$BUCKET" --key copy.txt --query ContentType 2>&1)"
px_eq "CopyObject (REPLACE) takes the new content type" "application/json" "$OUT"

rm -f "$PX_WORK/download.txt"
aws_ s3api get-object --bucket "$BUCKET" --key hello.txt download.txt >/dev/null 2>&1
px_ok "GetObject" $?
cmp -s "$PX_WORK/payload.txt" "$PX_WORK/download.txt"; px_ok "GetObject byte-identical" $?

OUT="$(awst s3api get-object --bucket "$BUCKET" --key hello.txt --range bytes=0-4 range.txt --query "join(' ', [ContentRange,to_string(ContentLength)])" 2>&1)"
px_eq "GetObject (Range) headers" "bytes 0-4/$PAYLOAD_LEN 5" "$OUT"
px_eq "GetObject (Range) body" "hello" "$(cat "$PX_WORK/range.txt" 2>/dev/null)"

# presign: the URL is signed locally; fetch it with curl, from this host, at the endpoint given.
presign() { awst s3 presign "s3://$BUCKET/hello.txt" --expires-in "$1" 2>/dev/null | sed "s#^$EP#$ENDPOINT#"; }
URL="$(presign 300)"
OUT="$(curl -s "$URL" 2>&1)"
px_eq "Presigned GET returns the object" "hello pepperx over s3" "$OUT"

# --- PepperX.Warden: wrong secret, another tenant, expired presign -----------
if [ -n "$OTHERKEY" ]; then
  AWS_SECRET_ACCESS_KEY="${SECRETKEY}x" aws_ s3api list-objects-v2 --bucket "$BUCKET" >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Wrong secret refused"; else px_fail "Wrong secret refused" "the request succeeded"; fi
  AWS_ACCESS_KEY_ID="$OTHERKEY" AWS_SECRET_ACCESS_KEY="$OTHERSECRET" aws_ s3api get-object --bucket "$BUCKET" --key hello.txt other.txt >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Another tenant cannot read the bucket"; else px_fail "Another tenant cannot read the bucket" "the read succeeded"; fi
  OUT="$(AWS_ACCESS_KEY_ID="$OTHERKEY" AWS_SECRET_ACCESS_KEY="$OTHERSECRET" awst s3api list-buckets --query "Buckets[].Name" 2>&1)"
  px_hasnt "Another tenant does not list the bucket" "$BUCKET" "$OUT"
  URL="$(presign 1)"
  sleep 3
  OUT="$(curl -s -o /dev/null -w '%{http_code}' "$URL" 2>&1)"
  px_eq "Expired presigned URL refused" "403" "$OUT"
fi

OUT="$(awst s3api list-objects-v2 --bucket "$BUCKET" --query "join(' ', Contents[].Key)" 2>&1)"
px_eq "ListObjectsV2 keys" "copy.txt hello.txt second.txt" "$OUT"

OUT="$(awst s3api list-objects --bucket "$BUCKET" --query "join(' ', Contents[].Key)" 2>&1)"
px_eq "ListObjects keys" "copy.txt hello.txt second.txt" "$OUT"

aws_ s3api put-bucket-tagging --bucket "$BUCKET" --tagging 'TagSet=[{Key=team,Value=platform}]' >/dev/null 2>&1
px_ok "PutBucketTagging" $?
OUT="$(awst s3api get-bucket-tagging --bucket "$BUCKET" --query "join(' ', [TagSet[0].Key,TagSet[0].Value])" 2>&1)"
px_eq "GetBucketTagging" "team platform" "$OUT"
aws_ s3api delete-bucket-tagging --bucket "$BUCKET" >/dev/null 2>&1
px_ok "DeleteBucketTagging" $?

aws_ s3api put-object-tagging --bucket "$BUCKET" --key hello.txt --tagging 'TagSet=[{Key=env,Value=prod}]' >/dev/null 2>&1
px_ok "PutObjectTagging" $?
OUT="$(awst s3api get-object-tagging --bucket "$BUCKET" --key hello.txt --query "join(' ', [TagSet[0].Key,TagSet[0].Value])" 2>&1)"
px_eq "GetObjectTagging" "env prod" "$OUT"
aws_ s3api delete-object-tagging --bucket "$BUCKET" --key hello.txt >/dev/null 2>&1
px_ok "DeleteObjectTagging" $?
OUT="$(awst s3api get-object-tagging --bucket "$BUCKET" --key hello.txt --query 'length(TagSet)' 2>&1)"
px_eq "GetObjectTagging after delete is empty" "0" "$OUT"

# --- multipart upload ---------------------------------------------------------
# aws s3 cp switches to multipart above 8 MiB with 8 MiB parts: 20 MiB is 3 parts.
px_fill "$PX_WORK/big.bin" 20971520
aws_ s3 cp big.bin "s3://$BUCKET/big.bin" >/dev/null 2>&1
px_ok "Multipart upload (aws s3 cp, 20 MiB)" $?
OUT="$(awst s3api head-object --bucket "$BUCKET" --key big.bin --query ETag 2>&1)"
case "$OUT" in \"*-3\") px_pass "Multipart ETag has the -3 suffix" ;; *) px_fail "Multipart ETag has the -3 suffix" "got $OUT" ;; esac
aws_ s3 cp "s3://$BUCKET/big.bin" big.out >/dev/null 2>&1
px_ok "Multipart download (aws s3 cp)" $?
cmp -s "$PX_WORK/big.bin" "$PX_WORK/big.out"; px_ok "Multipart round-trip byte-identical" $?
aws_ s3api delete-object --bucket "$BUCKET" --key big.bin >/dev/null 2>&1
px_ok "DeleteObject (multipart result)" $?

UPLOADID="$(awst s3api create-multipart-upload --bucket "$BUCKET" --key mp.bin --query UploadId 2>/dev/null)"
if [ -n "$UPLOADID" ]; then px_pass "CreateMultipartUpload"; else px_fail "CreateMultipartUpload" "no UploadId"; fi
OUT="$(awst s3api list-multipart-uploads --bucket "$BUCKET" --query 'Uploads[].Key' 2>&1)"
px_eq "ListMultipartUploads shows mp.bin" "mp.bin" "$OUT"
aws_ s3api abort-multipart-upload --bucket "$BUCKET" --key mp.bin --upload-id "$UPLOADID" >/dev/null 2>&1
px_ok "AbortMultipartUpload" $?

# --- structured value ---------------------------------------------------------
printf '{"Type":"Hash","Value":{"a":"1","b":"2"}}' > "$PX_WORK/hash.json"
aws_ s3api put-object --bucket "$BUCKET" --key user:1 --body hash.json --content-type application/vnd.pepperx.value+json >/dev/null 2>&1
px_ok "PutObject (hash envelope)" $?
OUT="$(px_run AWS --endpoint-url "$EP" --no-cli-pager s3 cp "s3://$BUCKET/user:1" - 2>&1)"
px_eq "GetObject returns the envelope" '{"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"a":"1","b":"2"}}' "$OUT"
OUT="$(awst s3api head-object --bucket "$BUCKET" --key user:1 --query 'Metadata."pepperx-value-type"' 2>&1)"
px_eq "HeadObject reports the value type" "Hash" "$OUT"

# --- deletes ------------------------------------------------------------------
aws_ s3api delete-object --bucket "$BUCKET" --key hello.txt >/dev/null 2>&1
px_ok "DeleteObject" $?
OUT="$(awst s3api delete-objects --bucket "$BUCKET" --delete 'Objects=[{Key=second.txt},{Key=copy.txt},{Key=user:1}]' --query 'length(Deleted)' 2>&1)"
px_eq "DeleteObjects (batch) deletes 3" "3" "$OUT"
OUT="$(awst s3api list-objects-v2 --bucket "$BUCKET" --query "Contents[].Key" 2>&1)"
px_eq "Bucket is empty" "None" "$OUT"
aws_ s3api delete-bucket --bucket "$BUCKET" >/dev/null 2>&1
px_ok "DeleteBucket" $?

px_summary
