#!/usr/bin/env bash
#=============================================================================
# AwsCliTest.sh - exercises the PepperX S3-compatible surface via the AWS CLI.
#
# Usage:
#   AwsCliTest.sh [--endpoint URL] [--access-key KEY] [--secret-key KEY]
#                 [--region REGION] [--other-access-key KEY --other-secret-key KEY]
#                 [--strict] [--virtual-host]
#                 [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
#                 [--bucket-fixture PREFIX --bucket-fixture-count N]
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
#                     Implies --strict.
#   --strict          The endpoint verifies signatures (a node with
#                     S3.AllowAnonymous false, or PepperX.Warden). Adds the
#                     presigned URL checks: a tampered and an expired presigned
#                     URL are refused.
#   --virtual-host    The endpoint's host is a base domain (a node's
#                     S3.BaseDomains, or a PepperX.Warden base domain) and
#                     *.<host> resolves to the endpoint. Adds the
#                     virtual-hosted-style checks (S17); path-style is checked
#                     throughout as before. Needs the AWS CLI installed
#                     locally (the docker image cannot resolve those names).
#   --large-object, --large-size, --large-sha256
#                     A fixture object (S26): s3api get-object reads it with
#                     one GetObject into the work directory (the file needs
#                     that much free disk) and its SHA-256 must match.
#   --bucket-fixture, --bucket-fixture-count
#                     Fixture buckets (S26): list-buckets returns every one of
#                     them in one call (--no-paginate) and paged
#                     (--page-size 100, max-buckets with a continuation token).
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
STRICT=0
VIRTUAL=0

usage() { sed -n '2,41p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
while [ $# -gt 0 ]; do
  case "$1" in
    --endpoint)   ENDPOINT="${2%/}"; shift 2 ;;
    --access-key) ACCESSKEY="$2"; shift 2 ;;
    --secret-key) SECRETKEY="$2"; shift 2 ;;
    --region)     REGION="$2"; shift 2 ;;
    --other-access-key) OTHERKEY="$2"; shift 2 ;;
    --other-secret-key) OTHERSECRET="$2"; shift 2 ;;
    --strict)     STRICT=1; shift ;;
    --virtual-host) VIRTUAL=1; shift ;;
    --large-object|--large-size|--large-sha256|--bucket-fixture|--bucket-fixture-count)
                  px_fixture_opt "$1" "$2"; shift 2 ;;
    --help|-h)    usage ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done
px_fixture_check
[ -n "$OTHERKEY" ] && STRICT=1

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
# S04: the CLI pages ListBuckets with max-buckets and the continuation token (--page-size 1), filtered by prefix.
aws_ s3api create-bucket --bucket "${BUCKET}b" >/dev/null 2>&1; px_ok "CreateBucket (second)" $?
OUT="$(awst s3api list-buckets --prefix "$BUCKET" --page-size 1 --query "Buckets[].join(' ', [Name,BucketRegion])" 2>&1 | tr -s '\t\n' '  ' | sed 's/ $//')"
px_eq "ListBuckets pages one bucket at a time with a prefix and BucketRegion" "$BUCKET $REGION ${BUCKET}b $REGION" "$OUT"
aws_ s3api delete-bucket --bucket "${BUCKET}b" >/dev/null 2>&1; px_ok "DeleteBucket (second)" $?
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

# --- An endpoint that verifies signatures: tampered and expired presign -------
if [ "$STRICT" = "1" ]; then
  # Change the first hex digit of the signature (0 becomes 1, anything else 0).
  BAD="$(printf '%s' "$URL" | sed -E 's/(X-Amz-Signature=)0/\1x/; s/(X-Amz-Signature=)[1-9a-f]/\10/; s/(X-Amz-Signature=)x/\11/')"
  OUT="$(curl -s -o /dev/null -w '%{http_code}' "$BAD" 2>&1)"
  px_eq "Tampered presigned URL refused" "403" "$OUT"
  URL="$(presign 1)"
  sleep 3
  OUT="$(curl -s -o /dev/null -w '%{http_code}' "$URL" 2>&1)"
  px_eq "Expired presigned URL refused" "403" "$OUT"
fi

# --- PepperX.Warden: wrong secret, another tenant -----------------------------
if [ -n "$OTHERKEY" ]; then
  AWS_SECRET_ACCESS_KEY="${SECRETKEY}x" aws_ s3api list-objects-v2 --bucket "$BUCKET" >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Wrong secret refused"; else px_fail "Wrong secret refused" "the request succeeded"; fi
  AWS_ACCESS_KEY_ID="$OTHERKEY" AWS_SECRET_ACCESS_KEY="$OTHERSECRET" aws_ s3api get-object --bucket "$BUCKET" --key hello.txt other.txt >/dev/null 2>&1
  if [ $? -ne 0 ]; then px_pass "Another tenant cannot read the bucket"; else px_fail "Another tenant cannot read the bucket" "the read succeeded"; fi
  OUT="$(AWS_ACCESS_KEY_ID="$OTHERKEY" AWS_SECRET_ACCESS_KEY="$OTHERSECRET" awst s3api list-buckets --query "Buckets[].Name" 2>&1)"
  px_hasnt "Another tenant does not list the bucket" "$BUCKET" "$OUT"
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

# --- virtual-hosted-style addressing (S17) ----------------------------------
# The same bucket addressed as <bucket>.<endpoint host>; the CLI picks the style from s3.addressing_style.
if [ "$VIRTUAL" = "1" ]; then
  if [ "$(px_mode AWS)" = "docker" ]; then
    px_fail "Virtual-hosted addressing" "the AWS CLI docker image cannot resolve <bucket>.<host>; install the AWS CLI"
  else
    printf '[default]\ns3 =\n    addressing_style = virtual\n' > "$PX_WORK/aws-virtual.cfg"
    awsv() { AWS_CONFIG_FILE="$PX_WORK/aws-virtual.cfg" px_run AWS --endpoint-url "$EP" --no-cli-pager --output text "$@"; }
    OUT="$(awsv s3api put-object --bucket "$BUCKET" --key virtual.txt --body payload.txt --query ETag 2>&1)"
    px_eq "PutObject (virtual-hosted) ETag is the MD5 of the body" "\"$PAYLOAD_MD5\"" "$OUT"
    rm -f "$PX_WORK/virtual.out"
    awsv s3api get-object --bucket "$BUCKET" --key virtual.txt virtual.out >/dev/null 2>&1
    px_ok "GetObject (virtual-hosted)" $?
    cmp -s "$PX_WORK/payload.txt" "$PX_WORK/virtual.out"; px_ok "GetObject (virtual-hosted) byte-identical" $?
    OUT="$(awsv s3api list-objects-v2 --bucket "$BUCKET" --prefix virtual --query "join(' ', Contents[].Key)" 2>&1)"
    px_eq "ListObjectsV2 (virtual-hosted)" "virtual.txt" "$OUT"
    VURL="$(AWS_CONFIG_FILE="$PX_WORK/aws-virtual.cfg" awst s3 presign "s3://$BUCKET/virtual.txt" --expires-in 300 2>/dev/null)"
    px_has "Presigned URL is virtual-hosted" "://$BUCKET." "$VURL"
    OUT="$(curl -s "$VURL" 2>&1)"
    px_eq "Presigned GET (virtual-hosted) returns the object" "hello pepperx over s3" "$OUT"
    awsv s3api delete-object --bucket "$BUCKET" --key virtual.txt >/dev/null 2>&1
    px_ok "DeleteObject (virtual-hosted)" $?
  fi
fi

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

# --- the CLI's default upload modes (S05) -------------------------------------
# With its default checksum settings, aws s3 cp sends STREAMING-UNSIGNED-PAYLOAD-TRAILER bodies with a CRC64NVME
# trailer (over HTTP too), and put-object an x-amz-checksum-crc64nvme header. Both store the bytes as sent.
px_fill "$PX_WORK/modes.bin" 9437189
AWS_REQUEST_CHECKSUM_CALCULATION=when_supported aws_ s3 cp payload.txt "s3://$BUCKET/modes-small.txt" >/dev/null 2>&1
px_ok "s3 cp at default checksum settings (trailer)" $?
AWS_REQUEST_CHECKSUM_CALCULATION=when_supported aws_ s3 cp modes.bin "s3://$BUCKET/modes.bin" >/dev/null 2>&1
px_ok "s3 cp at default checksum settings (multipart, trailer)" $?
OUT="$(AWS_REQUEST_CHECKSUM_CALCULATION=when_supported awst s3api put-object --bucket "$BUCKET" --key modes-put.txt --body payload.txt --query ETag 2>&1)"
px_eq "put-object at default checksum settings ETag" "\"$PAYLOAD_MD5\"" "$OUT"
rm -f "$PX_WORK/modes-small.out" "$PX_WORK/modes.out" "$PX_WORK/modes-put.out"
aws_ s3 cp "s3://$BUCKET/modes-small.txt" modes-small.out >/dev/null 2>&1
cmp -s "$PX_WORK/payload.txt" "$PX_WORK/modes-small.out"; px_ok "s3 cp (trailer) stored byte-identical" $?
aws_ s3 cp "s3://$BUCKET/modes.bin" modes.out >/dev/null 2>&1
cmp -s "$PX_WORK/modes.bin" "$PX_WORK/modes.out"; px_ok "s3 cp (multipart, trailer) stored byte-identical" $?
aws_ s3 cp "s3://$BUCKET/modes-put.txt" modes-put.out >/dev/null 2>&1
cmp -s "$PX_WORK/payload.txt" "$PX_WORK/modes-put.out"; px_ok "put-object (checksum header) stored byte-identical" $?
aws_ s3api delete-objects --bucket "$BUCKET" --delete 'Objects=[{Key=modes-small.txt},{Key=modes.bin},{Key=modes-put.txt}]' >/dev/null 2>&1
px_ok "DeleteObjects (upload modes)" $?

# --- streaming GetObject (S02) --------------------------------------------------
# s3api get-object reads an object with one GET (s3 cp splits a large download into ranges), so this exercises the
# node streaming a whole object from storage. 64 MiB keeps the script quick; the Touchstone suites read 3 and 6 GiB
# objects in one request (S3Protocol.BaselineS02LargeGetObject, S02GetObject6GiB, T-EXT-90, T-EXT-91).
px_fill "$PX_WORK/stream.bin" 67108867
aws_ s3api put-object --bucket "$BUCKET" --key stream.bin --body stream.bin >/dev/null 2>&1
px_ok "put-object of 64 MiB (S02)" $?
rm -f "$PX_WORK/stream.out" "$PX_WORK/stream-range.out"
OUT="$(awst s3api get-object --bucket "$BUCKET" --key stream.bin stream.out --query 'to_string(ContentLength)' 2>&1)"
px_eq "get-object of 64 MiB in one request (S02)" "67108867" "$OUT"
cmp -s "$PX_WORK/stream.bin" "$PX_WORK/stream.out"; px_ok "get-object of 64 MiB returns the bytes stored (S02)" $?
OUT="$(awst s3api get-object --bucket "$BUCKET" --key stream.bin --range bytes=33554000-33554999 stream-range.out --query ContentRange 2>&1)"
px_eq "get-object --range inside a large object (S02)" "bytes 33554000-33554999/67108867" "$OUT"
tail -c +33554001 "$PX_WORK/stream.bin" | head -c 1000 | cmp -s - "$PX_WORK/stream-range.out"; px_ok "get-object --range returns the range's bytes (S02)" $?
aws_ s3api delete-object --bucket "$BUCKET" --key stream.bin >/dev/null 2>&1
px_ok "DeleteObject (streaming GetObject)" $?
rm -f "$PX_WORK/stream.bin" "$PX_WORK/stream.out" "$PX_WORK/stream-range.out"

# --- S26 fixtures: every bucket, and a large object in one GetObject ------------
if [ -n "$PX_BUCKET_FIXTURE" ]; then
  OUT="$(awst s3api list-buckets --no-paginate --query "Buckets[].Name" 2>&1 | tr -s '\t' '\n')"
  px_fixture_eq "list-buckets --no-paginate returns all $PX_BUCKET_FIXTURE_COUNT fixture buckets (S04)" "$OUT"
  OUT="$(awst s3api list-buckets --prefix "$PX_BUCKET_FIXTURE" --page-size 100 --query "Buckets[].Name" 2>&1 | tr -s '\t' '\n')"
  px_fixture_eq "list-buckets --page-size 100 pages through them with continuation tokens (S04)" "$OUT"
fi
if [ -n "$PX_LARGE_OBJECT" ]; then
  rm -f "$PX_WORK/large.out"
  OUT="$(awst s3api get-object --bucket "$(px_large_bucket)" --key "$(px_large_key)" large.out --query 'to_string(ContentLength)' 2>&1)"
  px_eq "get-object of the $(px_large_gib) GiB fixture in one request (S02)" "$PX_LARGE_SIZE" "$OUT"
  OUT="$(px_sha256 < "$PX_WORK/large.out" 2>/dev/null)"
  px_large_eq "the $(px_large_gib) GiB fixture's SHA-256 is intact (S02)" "$OUT"
  rm -f "$PX_WORK/large.out"
fi

# --- structured value ---------------------------------------------------------
printf '{"Type":"Hash","Value":{"a":"1","b":"2"}}' > "$PX_WORK/hash.json"
aws_ s3api put-object --bucket "$BUCKET" --key user:1 --body hash.json --content-type application/vnd.pepperx.value+json >/dev/null 2>&1
px_ok "PutObject (hash envelope)" $?
OUT="$(px_run AWS --endpoint-url "$EP" --no-cli-pager s3 cp "s3://$BUCKET/user:1" - 2>&1)"
px_eq "GetObject returns the envelope" '{"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"a":"1","b":"2"}}' "$OUT"
OUT="$(awst s3api head-object --bucket "$BUCKET" --key user:1 --query 'Metadata."pepperx-value-type"' 2>&1)"
px_eq "HeadObject reports the value type" "Hash" "$OUT"

# --- Content-MD5 ----------------------------------------------------------------
# The base64 MD5 of a file, from its hex MD5.
md5b64() { printf "$(px_md5 "$1" | sed 's/../\\x&/g')" | base64; }
printf 'a different body\n' > "$PX_WORK/other.txt"
RIGHTMD5="$(md5b64 "$PX_WORK/payload.txt")"
WRONGMD5="$(md5b64 "$PX_WORK/other.txt")"
OUT="$(awst s3api put-object --bucket "$BUCKET" --key md5.txt --body payload.txt --content-md5 "$RIGHTMD5" --query ETag 2>&1)"
px_eq "PutObject with the right Content-MD5" "\"$PAYLOAD_MD5\"" "$OUT"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key md5.txt --body other.txt --content-md5 "$RIGHTMD5" 2>&1)"
px_has "PutObject with a wrong Content-MD5 is BadDigest" "BadDigest" "$OUT"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key md5.txt --body other.txt --content-md5 not-a-digest 2>&1)"
px_has "PutObject with a malformed Content-MD5 is InvalidDigest" "InvalidDigest" "$OUT"
OUT="$(awst s3api head-object --bucket "$BUCKET" --key md5.txt --query ETag 2>&1)"
px_eq "A refused PutObject changes nothing" "\"$PAYLOAD_MD5\"" "$OUT"
UPLOADID="$(awst s3api create-multipart-upload --bucket "$BUCKET" --key md5.bin --query UploadId 2>/dev/null)"
OUT="$(aws_ s3api upload-part --bucket "$BUCKET" --key md5.bin --upload-id "$UPLOADID" --part-number 1 --body other.txt --content-md5 "$RIGHTMD5" 2>&1)"
px_has "UploadPart with a wrong Content-MD5 is BadDigest" "BadDigest" "$OUT"
OUT="$(awst s3api list-parts --bucket "$BUCKET" --key md5.bin --upload-id "$UPLOADID" --query 'length(Parts || `[]`)' 2>&1)"
px_eq "A refused UploadPart stages nothing" "0" "$OUT"
aws_ s3api abort-multipart-upload --bucket "$BUCKET" --key md5.bin --upload-id "$UPLOADID" >/dev/null 2>&1
OUT="$(aws_ s3api put-object-tagging --bucket "$BUCKET" --key md5.txt --tagging 'TagSet=[{Key=env,Value=prod}]' --content-md5 "$WRONGMD5" 2>&1)"
px_has "PutObjectTagging with a wrong Content-MD5 is BadDigest" "BadDigest" "$OUT"
OUT="$(aws_ s3api put-bucket-tagging --bucket "$BUCKET" --tagging 'TagSet=[{Key=team,Value=platform}]' --content-md5 "$WRONGMD5" 2>&1)"
px_has "PutBucketTagging with a wrong Content-MD5 is BadDigest" "BadDigest" "$OUT"
aws_ s3api delete-object --bucket "$BUCKET" --key md5.txt >/dev/null 2>&1
px_ok "DeleteObject (Content-MD5 object)" $?
# --- flexible checksums (S10) ---------------------------------------------------
# A checksum the CLI sends is verified and stored; head-object and get-object return it with --checksum-mode ENABLED;
# a wrong one is BadDigest and changes nothing; an upload without one gets CRC64NVME, as Amazon S3 does.
for ALG in CRC32 CRC32C CRC64NVME SHA1 SHA256; do
  PUTSUM="$(awst s3api put-object --bucket "$BUCKET" --key "ck-$ALG.txt" --body payload.txt --checksum-algorithm "$ALG" --query "Checksum$ALG" 2>&1)"
  HEADSUM="$(awst s3api head-object --bucket "$BUCKET" --key "ck-$ALG.txt" --checksum-mode ENABLED --query "Checksum$ALG" 2>&1)"
  if [ -n "$PUTSUM" ] && [ "$PUTSUM" != "None" ] && [ "$PUTSUM" = "$HEADSUM" ]; then
    px_pass "put-object --checksum-algorithm $ALG is stored and returned"
  else
    px_fail "put-object --checksum-algorithm $ALG is stored and returned" "put '$PUTSUM', head '$HEADSUM'"
  fi
done
if command -v openssl >/dev/null 2>&1; then
  px_eq "the stored SHA256 is the payload's" "$(openssl dgst -sha256 -binary "$PX_WORK/payload.txt" | base64)" "$HEADSUM"
fi
OUT="$(awst s3api get-object --bucket "$BUCKET" --key ck-SHA256.txt --checksum-mode ENABLED ck.out --query ChecksumSHA256 2>&1)"
px_eq "get-object --checksum-mode returns the SHA256" "$HEADSUM" "$OUT"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key ck-SHA256.txt --body other.txt --checksum-sha256 "$HEADSUM" 2>&1)"
px_has "put-object with a wrong --checksum-sha256 is BadDigest" "BadDigest" "$OUT"
OUT="$(awst s3api head-object --bucket "$BUCKET" --key ck-SHA256.txt --checksum-mode ENABLED --query ChecksumSHA256 2>&1)"
px_eq "a refused put-object changes nothing" "$HEADSUM" "$OUT"
OUT="$(awst s3api put-object --bucket "$BUCKET" --key ck-default.txt --body payload.txt --query ChecksumCRC64NVME 2>&1)"
px_hasnt "put-object without a checksum gets CRC64NVME" "None" "$OUT"
OUT="$(awst s3api copy-object --bucket "$BUCKET" --key ck-copy.txt --copy-source "$BUCKET/ck-SHA1.txt" --checksum-algorithm SHA256 --query CopyObjectResult.ChecksumSHA256 2>&1)"
px_eq "copy-object --checksum-algorithm SHA256 computes a new checksum" "$HEADSUM" "$OUT"
aws_ s3api delete-objects --bucket "$BUCKET" --delete 'Objects=[{Key=ck-CRC32.txt},{Key=ck-CRC32C.txt},{Key=ck-CRC64NVME.txt},{Key=ck-SHA1.txt},{Key=ck-SHA256.txt},{Key=ck-default.txt},{Key=ck-copy.txt}]' >/dev/null 2>&1
px_ok "DeleteObjects (checksum objects)" $?
# --- user metadata and content headers (S08) -----------------------------------
aws_ s3 cp payload.txt "s3://$BUCKET/meta.txt" --metadata mtime=1700000000,owner=ada --content-encoding gzip --cache-control max-age=60 --content-disposition inline >/dev/null 2>&1
px_ok "s3 cp --metadata --content-encoding --cache-control" $?
OUT="$(awst s3api head-object --bucket "$BUCKET" --key meta.txt --query "join(' ', [Metadata.mtime,Metadata.owner,ContentEncoding,CacheControl,ContentDisposition])" 2>&1)"
px_eq "HeadObject returns the user metadata and content headers" "1700000000 ada gzip max-age=60 inline" "$OUT"
OUT="$(awst s3api get-object --bucket "$BUCKET" --key meta.txt --response-content-disposition "attachment; filename=m.txt" meta.out --query ContentDisposition 2>&1)"
px_eq "GetObject --response-content-disposition" "attachment; filename=m.txt" "$OUT"
aws_ s3api copy-object --bucket "$BUCKET" --key meta2.txt --copy-source "$BUCKET/meta.txt" --metadata-directive REPLACE --metadata color=blue >/dev/null 2>&1
px_ok "CopyObject (REPLACE with new metadata)" $?
OUT="$(awst s3api head-object --bucket "$BUCKET" --key meta2.txt --query "join(' ', [Metadata.color,to_string(Metadata.mtime)])" 2>&1)"
px_eq "CopyObject (REPLACE) takes the request's metadata" "blue null" "$OUT"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key big.txt --body payload.txt --metadata "big=$(printf '%2100s' | tr ' ' x)" 2>&1)"
px_has "Over 2 KB of metadata is refused" "MetadataTooLarge" "$OUT"
aws_ s3api delete-objects --bucket "$BUCKET" --delete 'Objects=[{Key=meta.txt},{Key=meta2.txt}]' >/dev/null 2>&1
px_ok "DeleteObjects (metadata objects)" $?

# --- headers PepperX refuses (S15) -------------------------------------------
SSECKEY="0123456789abcdef0123456789abcdef"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key sse.txt --body payload.txt --server-side-encryption aws:kms 2>&1)"
px_has "PutObject --server-side-encryption aws:kms is NotImplemented" "NotImplemented" "$OUT"
OUT="$(aws_ s3 cp payload.txt "s3://$BUCKET/sse.txt" --sse-c AES256 --sse-c-key "$SSECKEY" 2>&1)"
px_has "s3 cp --sse-c is NotImplemented" "NotImplemented" "$OUT"
OUT="$(aws_ s3 cp payload.txt "s3://$BUCKET/sse.txt" --storage-class GLACIER 2>&1)"
px_has "s3 cp --storage-class GLACIER is InvalidStorageClass" "InvalidStorageClass" "$OUT"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key sse.txt --body payload.txt --object-lock-legal-hold-status ON 2>&1)"
px_has "PutObject with a legal hold is NotImplemented" "NotImplemented" "$OUT"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key sse.txt --body payload.txt --expected-bucket-owner 111122223333 2>&1)"
px_has "PutObject with a wrong --expected-bucket-owner is AccessDenied" "AccessDenied" "$OUT"
aws_ s3api head-object --bucket "$BUCKET" --key sse.txt >/dev/null 2>&1
if [ $? -ne 0 ]; then px_pass "The refused writes stored nothing"; else px_fail "The refused writes stored nothing" "sse.txt exists"; fi
OUT="$(aws_ s3api get-object --bucket "$BUCKET" --key hello.txt --sse-customer-algorithm AES256 --sse-customer-key "$SSECKEY" sse.out 2>&1)"
px_has "GetObject with SSE-C is NotImplemented" "NotImplemented" "$OUT"
aws_ s3 cp payload.txt "s3://$BUCKET/sse.txt" --storage-class STANDARD >/dev/null 2>&1
px_ok "s3 cp --storage-class STANDARD" $?
OUT="$(awst s3api head-object --bucket "$BUCKET" --key sse.txt --query StorageClass 2>&1)"
px_eq "HeadObject reports STANDARD" "STANDARD" "$OUT"
aws_ s3api delete-object --bucket "$BUCKET" --key sse.txt >/dev/null 2>&1
px_ok "DeleteObject (STANDARD object)" $?
LOCKED="awslock$(px_rand)"
OUT="$(aws_ s3api create-bucket --bucket "$LOCKED" --object-lock-enabled-for-bucket 2>&1)"
px_has "CreateBucket --object-lock-enabled-for-bucket is NotImplemented" "NotImplemented" "$OUT"

# --- ACLs and Object Ownership (S16) ---------------------------------------------
# A bucket with ACLs disabled (Object Ownership BucketOwnerEnforced), answered as Amazon S3 answers for one.
OUT="$(awst s3api get-bucket-acl --bucket "$BUCKET" --query 'join(`,`, [to_string(length(Grants)), Grants[0].Permission])' 2>&1)"
px_eq "GetBucketAcl is one FULL_CONTROL grant" "1,FULL_CONTROL" "$OUT"
OUT="$(awst s3api get-object-acl --bucket "$BUCKET" --key hello.txt --query 'Grants[0].Permission' 2>&1)"
px_eq "GetObjectAcl is FULL_CONTROL" "FULL_CONTROL" "$OUT"
OUT="$(awst s3api get-bucket-ownership-controls --bucket "$BUCKET" --query 'OwnershipControls.Rules[0].ObjectOwnership' 2>&1)"
px_eq "GetBucketOwnershipControls is BucketOwnerEnforced" "BucketOwnerEnforced" "$OUT"
aws_ s3api put-bucket-acl --bucket "$BUCKET" --acl private >/dev/null 2>&1
px_ok "PutBucketAcl private" $?
aws_ s3api put-object-acl --bucket "$BUCKET" --key hello.txt --acl bucket-owner-full-control >/dev/null 2>&1
px_ok "PutObjectAcl bucket-owner-full-control" $?
aws_ s3api put-bucket-ownership-controls --bucket "$BUCKET" --ownership-controls 'Rules=[{ObjectOwnership=BucketOwnerEnforced}]' >/dev/null 2>&1
px_ok "PutBucketOwnershipControls BucketOwnerEnforced" $?
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key public.txt --body payload.txt --acl public-read 2>&1)"
px_has "PutObject public-read is AccessControlListNotSupported" "AccessControlListNotSupported" "$OUT"
OUT="$(aws_ s3api head-object --bucket "$BUCKET" --key public.txt 2>&1)"
px_has "The refused PutObject stored nothing" "Not Found" "$OUT"
OUT="$(aws_ s3api put-bucket-acl --bucket "$BUCKET" --acl public-read 2>&1)"
px_has "PutBucketAcl public-read is AccessControlListNotSupported" "AccessControlListNotSupported" "$OUT"
OUT="$(aws_ s3api put-bucket-ownership-controls --bucket "$BUCKET" --ownership-controls 'Rules=[{ObjectOwnership=ObjectWriter}]' 2>&1)"
px_has "PutBucketOwnershipControls ObjectWriter is InvalidRequest" "InvalidRequest" "$OUT"

# --- conditional reads (S12) ----------------------------------------------------
STALE='"0123456789abcdef0123456789abcdef"'
LASTMOD="$(awst s3api head-object --bucket "$BUCKET" --key hello.txt --query LastModified 2>&1)"
OUT="$(aws_ s3api get-object --bucket "$BUCKET" --key hello.txt --if-none-match "\"$PAYLOAD_MD5\"" cond.out 2>&1)"
px_has "GetObject with a matching --if-none-match is 304" "(304)" "$OUT"
OUT="$(aws_ s3api head-object --bucket "$BUCKET" --key hello.txt --if-none-match "\"$PAYLOAD_MD5\"" 2>&1)"
px_has "HeadObject with a matching --if-none-match is 304" "(304)" "$OUT"
OUT="$(aws_ s3api get-object --bucket "$BUCKET" --key hello.txt --if-modified-since "$LASTMOD" cond.out 2>&1)"
px_has "GetObject --if-modified-since Last-Modified is 304" "(304)" "$OUT"
OUT="$(aws_ s3api get-object --bucket "$BUCKET" --key hello.txt --if-match "$STALE" cond.out 2>&1)"
px_has "GetObject with a stale --if-match is PreconditionFailed" "PreconditionFailed" "$OUT"
OUT="$(aws_ s3api get-object --bucket "$BUCKET" --key hello.txt --if-unmodified-since 2000-01-01T00:00:00Z cond.out 2>&1)"
px_has "GetObject --if-unmodified-since 2000 is PreconditionFailed" "PreconditionFailed" "$OUT"
aws_ s3api get-object --bucket "$BUCKET" --key hello.txt --if-match "\"$PAYLOAD_MD5\"" --if-unmodified-since 2000-01-01T00:00:00Z cond.out >/dev/null 2>&1
px_ok "GetObject: a true --if-match overrides a false --if-unmodified-since" $?
mkdir -p "$PX_WORK/sync"
printf 'sync me\n' > "$PX_WORK/sync/s.txt"
aws_ s3 sync sync "s3://$BUCKET/sync/" --no-progress >/dev/null 2>&1
px_ok "s3 sync up" $?
OUT="$(aws_ s3 sync sync "s3://$BUCKET/sync/" --no-progress 2>&1)"
px_eq "A second s3 sync up transfers nothing" "" "$OUT"
aws_ s3 sync "s3://$BUCKET/sync/" syncdown --no-progress >/dev/null 2>&1
px_ok "s3 sync down" $?
OUT="$(aws_ s3 sync "s3://$BUCKET/sync/" syncdown --no-progress 2>&1)"
px_eq "A second s3 sync down transfers nothing" "" "$OUT"
aws_ s3 rm "s3://$BUCKET/sync/" --recursive >/dev/null 2>&1
px_ok "s3 rm the synced objects" $?

# --- part-aware reads (S14) -----------------------------------------------------
# s3 cp uploads 17 MiB + 3 bytes as three parts (8 MiB, 8 MiB, 1 MiB + 3); get-object and head-object --part-number read
# them back one by one, as part-based downloaders do.
px_fill "$PX_WORK/parts.bin" 17825795
aws_ s3 cp parts.bin "s3://$BUCKET/parts.bin" --no-progress >/dev/null 2>&1
px_ok "s3 cp of 17 MiB in three parts (S14)" $?
OUT="$(awst s3api head-object --bucket "$BUCKET" --key parts.bin --part-number 1 --query "join(' ', [to_string(PartsCount),to_string(ContentLength),ContentRange])" 2>&1)"
px_eq "head-object --part-number 1: parts count, length, and range (S14)" "3 8388608 bytes 0-8388607/17825795" "$OUT"
rm -f "$PX_WORK/parts.1" "$PX_WORK/parts.2" "$PX_WORK/parts.3"
OUT="$(awst s3api get-object --bucket "$BUCKET" --key parts.bin --part-number 1 parts.1 --query ContentRange 2>&1)"
px_eq "get-object --part-number 1 (S14)" "bytes 0-8388607/17825795" "$OUT"
OUT="$(awst s3api get-object --bucket "$BUCKET" --key parts.bin --part-number 2 parts.2 --query ContentRange 2>&1)"
px_eq "get-object --part-number 2 (S14)" "bytes 8388608-16777215/17825795" "$OUT"
OUT="$(awst s3api get-object --bucket "$BUCKET" --key parts.bin --part-number 3 parts.3 --query "join(' ', [to_string(PartsCount),ContentRange])" 2>&1)"
px_eq "get-object --part-number 3 (S14)" "3 bytes 16777216-17825794/17825795" "$OUT"
cat "$PX_WORK/parts.1" "$PX_WORK/parts.2" "$PX_WORK/parts.3" | cmp -s - "$PX_WORK/parts.bin"; px_ok "the three parts reassemble the object byte for byte (S14)" $?
OUT="$(aws_ s3api get-object --bucket "$BUCKET" --key parts.bin --part-number 4 parts.x 2>&1)"
px_has "get-object --part-number 4 of 3 is InvalidPartNumber (S14)" "InvalidPartNumber" "$OUT"
OUT="$(aws_ s3api get-object --bucket "$BUCKET" --key parts.bin --part-number 1 --range bytes=0-9 parts.x 2>&1)"
px_has "get-object --part-number with --range is InvalidRequest (S14)" "InvalidRequest" "$OUT"
OUT="$(awst s3api get-object --bucket "$BUCKET" --key hello.txt --part-number 1 parts.x --query "join(' ', [to_string(PartsCount),ContentRange])" 2>&1)"
px_eq "get-object --part-number 1 of a single-part object is the whole object (S14)" "null bytes 0-21/22" "$OUT"
OUT="$(aws_ s3api get-object --bucket "$BUCKET" --key hello.txt --part-number 2 parts.x 2>&1)"
px_has "get-object --part-number 2 of a single-part object is InvalidPartNumber (S14)" "InvalidPartNumber" "$OUT"
aws_ s3api delete-object --bucket "$BUCKET" --key parts.bin >/dev/null 2>&1
px_ok "DeleteObject (part-aware reads)" $?

# --- multipart checksums (S11) --------------------------------------------------
# create-multipart-upload records the algorithm and type; upload-part returns each part's checksum and list-parts reports
# it; complete-multipart-upload checks the listed part checksums (a wrong one is InvalidPart) and stores a composite
# checksum with -N, which a part read reports per part; s3 cp at the CLI's defaults stores CRC64NVME FULL_OBJECT (the
# part CRCs combined), which the CLI validates on download.
OUT="$(awst s3api create-multipart-upload --bucket "$BUCKET" --key mpck.bin --checksum-algorithm CRC32 --query "join(' ', [ChecksumAlgorithm,ChecksumType])" 2>&1)"
px_eq "create-multipart-upload --checksum-algorithm CRC32 is COMPOSITE (S11)" "CRC32 COMPOSITE" "$OUT"
MPCKID="$(awst s3api list-multipart-uploads --bucket "$BUCKET" --prefix mpck.bin --query 'Uploads[0].UploadId' 2>/dev/null)"
PARTSUM="$(awst s3api upload-part --bucket "$BUCKET" --key mpck.bin --upload-id "$MPCKID" --part-number 1 --body payload.txt --checksum-algorithm CRC32 --query ChecksumCRC32 2>&1)"
case "$PARTSUM" in ????????) px_pass "upload-part returns the part's CRC32 (S11)" ;; *) px_fail "upload-part returns the part's CRC32 (S11)" "got $PARTSUM" ;; esac
OUT="$(awst s3api list-parts --bucket "$BUCKET" --key mpck.bin --upload-id "$MPCKID" --query "join(' ', [ChecksumAlgorithm,ChecksumType,Parts[0].ChecksumCRC32])" 2>&1)"
px_eq "list-parts reports the algorithm, type, and part checksum (S11)" "CRC32 COMPOSITE $PARTSUM" "$OUT"
OUT="$(aws_ s3api complete-multipart-upload --bucket "$BUCKET" --key mpck.bin --upload-id "$MPCKID" --multipart-upload "{\"Parts\":[{\"PartNumber\":1,\"ETag\":\"\\\"$PAYLOAD_MD5\\\"\",\"ChecksumCRC32\":\"AAAAAA==\"}]}" 2>&1)"
px_has "complete-multipart-upload with a wrong part checksum is InvalidPart (S11)" "InvalidPart" "$OUT"
OUT="$(awst s3api complete-multipart-upload --bucket "$BUCKET" --key mpck.bin --upload-id "$MPCKID" --multipart-upload "{\"Parts\":[{\"PartNumber\":1,\"ETag\":\"\\\"$PAYLOAD_MD5\\\"\",\"ChecksumCRC32\":\"$PARTSUM\"}]}" --query "join(' ', [ChecksumCRC32,ChecksumType])" 2>&1)"
case "$OUT" in ????????-1\ COMPOSITE) px_pass "complete-multipart-upload stores a composite CRC32 (S11)" ;; *) px_fail "complete-multipart-upload stores a composite CRC32 (S11)" "got $OUT" ;; esac
OUT="$(awst s3api get-object --bucket "$BUCKET" --key mpck.bin --part-number 1 --checksum-mode ENABLED mpck.out --query ChecksumCRC32 2>&1)"
px_eq "get-object --part-number 1 reports the part's CRC32 (S11)" "$PARTSUM" "$OUT"
OUT="$(aws_ s3api create-multipart-upload --bucket "$BUCKET" --key mpck2.bin --checksum-algorithm SHA256 --checksum-type FULL_OBJECT 2>&1)"
px_has "create-multipart-upload with SHA256 FULL_OBJECT is InvalidRequest (S11)" "InvalidRequest" "$OUT"
AWS_REQUEST_CHECKSUM_CALCULATION=when_supported aws_ s3 cp big.bin "s3://$BUCKET/mpck-default.bin" --no-progress >/dev/null 2>&1
px_ok "s3 cp of 20 MiB at default checksum settings (S11)" $?
OUT="$(awst s3api head-object --bucket "$BUCKET" --key mpck-default.bin --checksum-mode ENABLED --query ChecksumType 2>&1)"
px_eq "s3 cp at defaults stores a FULL_OBJECT checksum (S11)" "FULL_OBJECT" "$OUT"
rm -f "$PX_WORK/mpck-default.out"
AWS_RESPONSE_CHECKSUM_VALIDATION=when_supported aws_ s3 cp "s3://$BUCKET/mpck-default.bin" mpck-default.out --no-progress >/dev/null 2>&1
px_ok "s3 cp down validates the combined CRC64NVME (S11)" $?
cmp -s "$PX_WORK/big.bin" "$PX_WORK/mpck-default.out"; px_ok "the FULL_OBJECT round trip is byte-identical (S11)" $?
aws_ s3api delete-objects --bucket "$BUCKET" --delete 'Objects=[{Key=mpck.bin},{Key=mpck-default.bin}]' >/dev/null 2>&1
px_ok "DeleteObjects (multipart checksums)" $?

# --- conditional writes (S13) ---------------------------------------------------
printf 'first\n' > "$PX_WORK/cw1.txt"
printf 'second\n' > "$PX_WORK/cw2.txt"
CW1="$(awst s3api put-object --bucket "$BUCKET" --key cw.txt --body cw1.txt --if-none-match '*' --query ETag 2>&1)"
px_has "PutObject --if-none-match * on a missing key" '"' "$CW1"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key cw.txt --body cw2.txt --if-none-match '*' 2>&1)"
px_has "PutObject --if-none-match * on an existing key is PreconditionFailed" "PreconditionFailed" "$OUT"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key cw.txt --body cw2.txt --if-match "$STALE" 2>&1)"
px_has "PutObject with a stale --if-match is PreconditionFailed" "PreconditionFailed" "$OUT"
OUT="$(aws_ s3api put-object --bucket "$BUCKET" --key cw-missing.txt --body cw2.txt --if-match "$CW1" 2>&1)"
px_has "PutObject --if-match on a missing key is NoSuchKey" "NoSuchKey" "$OUT"
CW2="$(awst s3api put-object --bucket "$BUCKET" --key cw.txt --body cw2.txt --if-match "$CW1" --query ETag 2>&1)"
px_has "PutObject with a matching --if-match" '"' "$CW2"
OUT="$(aws_ s3api copy-object --bucket "$BUCKET" --key cw.txt --copy-source "$BUCKET/cw.txt" --metadata-directive REPLACE --if-none-match '*' 2>&1)"
px_has "CopyObject --if-none-match * onto an existing key is PreconditionFailed" "PreconditionFailed" "$OUT"
aws_ s3api copy-object --bucket "$BUCKET" --key cw-copy.txt --copy-source "$BUCKET/cw.txt" --if-none-match '*' >/dev/null 2>&1
px_ok "CopyObject --if-none-match * onto a missing key" $?
CWUP="$(awst s3api create-multipart-upload --bucket "$BUCKET" --key cw.txt --query UploadId 2>&1)"
CWPART="$(awst s3api upload-part --bucket "$BUCKET" --key cw.txt --upload-id "$CWUP" --part-number 1 --body cw1.txt --query ETag 2>&1)"
CWPARTS="{\"Parts\":[{\"PartNumber\":1,\"ETag\":$(printf '%s' "$CWPART" | sed 's/"/\\"/g; s/^/"/; s/$/"/')}]}"
OUT="$(aws_ s3api complete-multipart-upload --bucket "$BUCKET" --key cw.txt --upload-id "$CWUP" --multipart-upload "$CWPARTS" --if-none-match '*' 2>&1)"
px_has "CompleteMultipartUpload --if-none-match * onto an existing key is PreconditionFailed" "PreconditionFailed" "$OUT"
aws_ s3api complete-multipart-upload --bucket "$BUCKET" --key cw.txt --upload-id "$CWUP" --multipart-upload "$CWPARTS" --if-match "$CW2" >/dev/null 2>&1
px_ok "CompleteMultipartUpload with a matching --if-match, after the 412" $?
OUT="$(aws_ s3api delete-object --bucket "$BUCKET" --key cw.txt --if-match "$CW2" 2>&1)"
px_has "DeleteObject with a stale --if-match is PreconditionFailed" "PreconditionFailed" "$OUT"
CW3="$(awst s3api head-object --bucket "$BUCKET" --key cw.txt --query ETag 2>&1)"
aws_ s3api delete-object --bucket "$BUCKET" --key cw.txt --if-match "$CW3" >/dev/null 2>&1
px_ok "DeleteObject with a matching --if-match" $?
aws_ s3api delete-object --bucket "$BUCKET" --key cw-copy.txt >/dev/null 2>&1
px_ok "DeleteObject the copy" $?

# --- deletes ------------------------------------------------------------------
aws_ s3api delete-object --bucket "$BUCKET" --key hello.txt >/dev/null 2>&1
px_ok "DeleteObject" $?
aws_ s3api delete-object --bucket "$BUCKET" --key hello.txt >/dev/null 2>&1
px_ok "DeleteObject of the same key again succeeds (S03)" $?
aws_ s3 rm "s3://$BUCKET/never-written.txt" >/dev/null 2>&1
px_ok "s3 rm of a missing key succeeds (S03)" $?
aws_ s3 rm "s3://$BUCKET/never-written.txt" >/dev/null 2>&1
px_ok "s3 rm of a missing key succeeds again (S03)" $?
OUT="$(awst s3api delete-object --bucket "$BUCKET" --key never-written.txt --version-id 0000000000zzzzzzzzzzzzzzzzzzzzzz --query VersionId 2>&1)"
px_eq "DeleteObject of an unknown version succeeds and echoes it (S01.4)" "0000000000zzzzzzzzzzzzzzzzzzzzzz" "$OUT"
OUT="$(aws_ s3api delete-object --bucket "$BUCKET" --key never-written.txt --version-id not-a-version 2>&1)"
px_has "DeleteObject of a malformed version is InvalidArgument (S01.4)" "InvalidArgument" "$OUT"
OUT="$(awst s3api delete-objects --bucket "$BUCKET" --delete 'Objects=[{Key=second.txt},{Key=copy.txt},{Key=user:1}]' --query 'length(Deleted)' 2>&1)"
px_eq "DeleteObjects (batch) deletes 3" "3" "$OUT"
OUT="$(awst s3api list-objects-v2 --bucket "$BUCKET" --query "Contents[].Key" 2>&1)"
px_eq "Bucket is empty" "None" "$OUT"
aws_ s3api delete-bucket --bucket "$BUCKET" >/dev/null 2>&1
px_ok "DeleteBucket" $?

# --- versioning and the lifecycle subset ---------------------------------------
VBUCKET="awsver$(px_rand)"
aws_ s3api create-bucket --bucket "$VBUCKET" >/dev/null 2>&1
px_ok "CreateBucket (versioning)" $?
OUT="$(awst s3api get-bucket-versioning --bucket "$VBUCKET" --query Status 2>&1)"
px_eq "GetBucketVersioning before enabling has no status" "None" "$OUT"
aws_ s3api put-bucket-versioning --bucket "$VBUCKET" --versioning-configuration Status=Enabled >/dev/null 2>&1
px_ok "PutBucketVersioning (Enabled)" $?
OUT="$(awst s3api get-bucket-versioning --bucket "$VBUCKET" --query Status 2>&1)"
px_eq "GetBucketVersioning is Enabled" "Enabled" "$OUT"

printf 'version one\n' > "$PX_WORK/v1.txt"
printf 'version two\n' > "$PX_WORK/v2.txt"
V1="$(awst s3api put-object --bucket "$VBUCKET" --key doc.txt --body v1.txt --query VersionId 2>/dev/null)"
V2="$(awst s3api put-object --bucket "$VBUCKET" --key doc.txt --body v2.txt --query VersionId 2>/dev/null)"
if [ -n "$V1" ] && [ "$V1" != "None" ] && [ "$V1" != "null" ] && [ "$V1" != "$V2" ]; then
  px_pass "PutObject twice makes two versions"
else
  px_fail "PutObject twice makes two versions" "got '$V1' and '$V2'"
fi
OUT="$(awst s3api list-object-versions --bucket "$VBUCKET" --query "join(' ', Versions[].VersionId)" 2>&1)"
px_eq "ListObjectVersions lists both, newest first" "$V2 $V1" "$OUT"

rm -f "$PX_WORK/v1.out"
aws_ s3api get-object --bucket "$VBUCKET" --key doc.txt --version-id "$V1" v1.out >/dev/null 2>&1
px_ok "GetObject --version-id" $?
cmp -s "$PX_WORK/v1.txt" "$PX_WORK/v1.out"; px_ok "GetObject --version-id returns the first version" $?

MARKER="$(awst s3api delete-object --bucket "$VBUCKET" --key doc.txt --query VersionId 2>/dev/null)"
OUT="$(awst s3api list-object-versions --bucket "$VBUCKET" --query "DeleteMarkers[0].VersionId" 2>&1)"
px_eq "DeleteObject leaves a delete marker" "$MARKER" "$OUT"
aws_ s3api head-object --bucket "$VBUCKET" --key doc.txt >/dev/null 2>&1
if [ $? -ne 0 ]; then px_pass "HeadObject of a deleted key fails"; else px_fail "HeadObject of a deleted key fails" "the object is still there"; fi
OUT="$(awst s3api list-objects-v2 --bucket "$VBUCKET" --query "Contents[].Key" 2>&1)"
px_eq "ListObjectsV2 leaves the deleted key out" "None" "$OUT"

aws_ s3api delete-object --bucket "$VBUCKET" --key doc.txt --version-id "$MARKER" >/dev/null 2>&1
px_ok "Undelete (delete the marker by its version ID)" $?
OUT="$(px_run AWS --endpoint-url "$EP" --no-cli-pager s3 cp "s3://$VBUCKET/doc.txt" - 2>&1)"
px_eq "The undeleted key is the second version" "version two" "$OUT"
aws_ s3api delete-object --bucket "$VBUCKET" --key doc.txt --version-id "$V2" >/dev/null 2>&1
px_ok "Permanent delete of a version" $?
OUT="$(px_run AWS --endpoint-url "$EP" --no-cli-pager s3 cp "s3://$VBUCKET/doc.txt" - 2>&1)"
px_eq "The first version is current again" "version one" "$OUT"

LIFECYCLE='{"Rules":[{"ID":"retention","Filter":{},"Status":"Enabled","NoncurrentVersionExpiration":{"NoncurrentDays":30,"NewerNoncurrentVersions":3},"Expiration":{"ExpiredObjectDeleteMarker":true},"AbortIncompleteMultipartUpload":{"DaysAfterInitiation":7}}]}'
aws_ s3api put-bucket-lifecycle-configuration --bucket "$VBUCKET" --lifecycle-configuration "$LIFECYCLE" >/dev/null 2>&1
px_ok "PutBucketLifecycleConfiguration" $?
OUT="$(awst s3api get-bucket-lifecycle-configuration --bucket "$VBUCKET" --query "Rules[0].[NoncurrentVersionExpiration.NoncurrentDays,NoncurrentVersionExpiration.NewerNoncurrentVersions,Expiration.ExpiredObjectDeleteMarker,AbortIncompleteMultipartUpload.DaysAfterInitiation]" 2>&1 | tr -s '\t\n' '  ' | sed 's/ $//')"
px_eq "GetBucketLifecycleConfiguration" "30 3 True 7" "$OUT"
aws_ s3api delete-bucket-lifecycle --bucket "$VBUCKET" >/dev/null 2>&1
px_ok "DeleteBucketLifecycle" $?
OUT="$(aws_ s3api get-bucket-lifecycle-configuration --bucket "$VBUCKET" 2>&1)"
px_has "GetBucketLifecycleConfiguration after delete" "NoSuchLifecycleConfiguration" "$OUT"

# A versioned bucket is empty only when every version and marker is gone.
for VID in $(awst s3api list-object-versions --bucket "$VBUCKET" --query "[Versions[].VersionId, DeleteMarkers[].VersionId][]" 2>/dev/null); do
  [ "$VID" = "None" ] && continue
  aws_ s3api delete-object --bucket "$VBUCKET" --key doc.txt --version-id "$VID" >/dev/null 2>&1
done
aws_ s3api delete-bucket --bucket "$VBUCKET" >/dev/null 2>&1
px_ok "DeleteBucket (versioning)" $?

px_summary
