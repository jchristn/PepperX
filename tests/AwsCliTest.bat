@echo off
setlocal enabledelayedexpansion
::============================================================================
:: AwsCliTest.bat - exercises the PepperX S3-compatible surface via the AWS CLI.
:: Matches AwsCliTest.sh step for step.
::
:: Usage:
::   AwsCliTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY]
::                  [--region REGION] [--other-access-key KEY --other-secret-key KEY]
::                  [--strict] [--virtual-host]
::                  [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
::                  [--bucket-fixture PREFIX --bucket-fixture-count N]
::
:: Arguments (all optional):
::   --endpoint URL    S3 endpoint.        Default: http://localhost:8001
::   --access-key KEY  S3 access key.      Default: %PEPPERX_S3_ACCESS_KEY% or pepperx
::   --secret-key KEY  S3 secret key.      Default: %PEPPERX_S3_SECRET_KEY% or pepperx
::   --region REGION   S3 region.          Default: us-west-1
::   --other-access-key, --other-secret-key
::                     Through PepperX.Warden: another tenant's credential. Adds
::                     the Warden checks: a wrong secret, the other tenant's
::                     credential, and an expired presigned URL are refused.
::                     Implies --strict.
::   --strict          The endpoint verifies signatures (a node with
::                     S3.AllowAnonymous false, or PepperX.Warden). Adds the
::                     presigned URL checks: a tampered and an expired presigned
::                     URL are refused.
::   --virtual-host    The endpoint's host is a base domain (a node's
::                     S3.BaseDomains, or a PepperX.Warden base domain) and
::                     *.<host> resolves to the endpoint. Adds the
::                     virtual-hosted-style checks (S17); path-style is checked
::                     throughout as before. Needs the AWS CLI installed
::                     locally (the docker image cannot resolve those names).
::   --large-object, --large-size, --large-sha256
::                     A fixture object (S26): s3api get-object reads it with
::                     one GetObject into the work directory (the file needs
::                     that much free disk) and its SHA-256 must match.
::   --bucket-fixture, --bucket-fixture-count
::                     Fixture buckets (S26): list-buckets returns every one of
::                     them in one call (--no-paginate) and paged
::                     (--page-size 100).
::
:: The AWS CLI comes from PEPPERX_CLIENT_AWS, the PATH, or the amazon/aws-cli
:: image pinned in tests\clients.env (see clients-lib.bat). Keys travel in
:: AWS_ACCESS_KEY_ID and AWS_SECRET_ACCESS_KEY, never on a command line.
:: Exits 0 when every step passes, 1 on a mismatch, 2 on bad arguments, and 3
:: when the AWS CLI is unavailable.
::============================================================================

set "PXLIB=%~dp0clients-lib.bat"
set "ENDPOINT=http://localhost:8001"
set "ACCESSKEY=pepperx"
set "SECRETKEY=pepperx"
if defined PEPPERX_S3_ACCESS_KEY set "ACCESSKEY=%PEPPERX_S3_ACCESS_KEY%"
if defined PEPPERX_S3_SECRET_KEY set "SECRETKEY=%PEPPERX_S3_SECRET_KEY%"
set "REGION=us-west-1"
set "OTHERKEY="
set "OTHERSECRET="
set "STRICT="
set "VIRTUAL="
set "PX_LARGE_OBJECT="
set "PX_BUCKET_FIXTURE="

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--endpoint"   ( set "ENDPOINT=%~2"  & shift & shift & goto parse )
if /i "%~1"=="--access-key" ( set "ACCESSKEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--secret-key" ( set "SECRETKEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--region"     ( set "REGION=%~2"    & shift & shift & goto parse )
if /i "%~1"=="--other-access-key" ( set "OTHERKEY=%~2"    & shift & shift & goto parse )
if /i "%~1"=="--other-secret-key" ( set "OTHERSECRET=%~2" & shift & shift & goto parse )
if /i "%~1"=="--strict"     ( set "STRICT=1" & shift & goto parse )
if /i "%~1"=="--virtual-host" ( set "VIRTUAL=1" & shift & goto parse )
if /i "%~1"=="--large-object"     ( set "PX_LARGE_OBJECT=%~2" & shift & shift & goto parse )
if /i "%~1"=="--large-size"       ( set "PX_LARGE_SIZE=%~2" & shift & shift & goto parse )
if /i "%~1"=="--large-sha256"     ( set "PX_LARGE_SHA256=%~2" & shift & shift & goto parse )
if /i "%~1"=="--bucket-fixture"   ( set "PX_BUCKET_FIXTURE=%~2" & shift & shift & goto parse )
if /i "%~1"=="--bucket-fixture-count" ( set "PX_BUCKET_FIXTURE_COUNT=%~2" & shift & shift & goto parse )
if /i "%~1"=="--help"       ( goto usage )
echo Unknown argument: %~1
goto usage
:parsed
if "%ENDPOINT:~-1%"=="/" set "ENDPOINT=%ENDPOINT:~0,-1%"
if defined OTHERKEY set "STRICT=1"

set "AWS_ACCESS_KEY_ID=%ACCESSKEY%"
set "AWS_SECRET_ACCESS_KEY=%SECRETKEY%"
set "AWS_DEFAULT_REGION=%REGION%"
set "AWS_EC2_METADATA_DISABLED=true"
:: AWS CLI v2.23+ adds default integrity checksums that non-AWS servers may reject.
set "AWS_REQUEST_CHECKSUM_CALCULATION=when_required"
set "AWS_RESPONSE_CHECKSUM_VALIDATION=when_required"
set "PX_DOCKER_ENV=AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY AWS_DEFAULT_REGION AWS_EC2_METADATA_DISABLED AWS_REQUEST_CHECKSUM_CALCULATION AWS_RESPONSE_CHECKSUM_VALIDATION"

call "%PXLIB%" :loadenv
call "%PXLIB%" :work
call "%PXLIB%" :require AWS || exit /b 3
call "%PXLIB%" :url AWS "%ENDPOINT%"
set "EP=!PX_URL!"
set "AWSJ=!PX_CMD_AWS! --endpoint-url !EP! --no-cli-pager --output json"
set "AWST=!PX_CMD_AWS! --endpoint-url !EP! --no-cli-pager --output text"
call "%PXLIB%" :describe AWS

> payload.txt echo hello pepperx over s3
call "%PXLIB%" :md5 payload.txt PAYLOAD_MD5
call "%PXLIB%" :size payload.txt PAYLOAD_LEN
set "BUCKET=awstest%RANDOM%%RANDOM%"

echo Running AWS CLI S3 tests against %ENDPOINT%  (region %REGION%)
echo AWS CLI: !PX_DESC!
echo Test bucket: %BUCKET%
echo.

!AWSJ! s3api list-buckets >nul 2>&1
call "%PXLIB%" :ok "ListBuckets" !errorlevel!
!AWSJ! s3api create-bucket --bucket %BUCKET% >nul 2>&1
call "%PXLIB%" :ok "CreateBucket" !errorlevel!
!AWSJ! s3api head-bucket --bucket %BUCKET% >nul 2>&1
call "%PXLIB%" :ok "HeadBucket" !errorlevel!
:: S04: the CLI pages ListBuckets with max-buckets and the continuation token (--page-size 1), filtered by prefix.
!AWSJ! s3api create-bucket --bucket %BUCKET%b >nul 2>&1
call "%PXLIB%" :ok "CreateBucket (second)" !errorlevel!
set "C=!AWST! s3api list-buckets --prefix %BUCKET% --page-size 1 --query "Buckets[].join(' ', [Name,BucketRegion])" 2>&1"
call "%PXLIB%" :cap
set "EXP=%BUCKET% %REGION% %BUCKET%b %REGION%"
call "%PXLIB%" :eq "ListBuckets pages one bucket at a time with a prefix and BucketRegion"
!AWSJ! s3api delete-bucket --bucket %BUCKET%b >nul 2>&1
call "%PXLIB%" :ok "DeleteBucket (second)" !errorlevel!
set "C=!AWST! s3api get-bucket-location --bucket %BUCKET% 2>&1"
call "%PXLIB%" :cap
set "EXP=%REGION%"
call "%PXLIB%" :eq "GetBucketLocation is the region"

set "C=!AWST! s3api put-object --bucket %BUCKET% --key hello.txt --body payload.txt --content-type text/x-pepperx --query ETag 2>&1"
call "%PXLIB%" :cap
set "EXP="!PAYLOAD_MD5!""
call "%PXLIB%" :eq "PutObject ETag is the MD5 of the body"

!AWSJ! s3api put-object --bucket %BUCKET% --key second.txt --body payload.txt >nul 2>&1
call "%PXLIB%" :ok "PutObject (second)" !errorlevel!

set "C=!AWST! s3api head-object --bucket %BUCKET% --key hello.txt --query "join(' ', [ETag,to_string(ContentLength),ContentType])" 2>&1"
call "%PXLIB%" :cap
set "EXP="!PAYLOAD_MD5!" !PAYLOAD_LEN! text/x-pepperx"
call "%PXLIB%" :eq "HeadObject ETag, length, and type"

set "C=!AWST! s3api copy-object --bucket %BUCKET% --key copy.txt --copy-source %BUCKET%/hello.txt --query CopyObjectResult.ETag 2>&1"
call "%PXLIB%" :cap
set "EXP="!PAYLOAD_MD5!""
call "%PXLIB%" :eq "CopyObject (COPY) ETag"

set "C=!AWST! s3api head-object --bucket %BUCKET% --key copy.txt --query "join(' ', [ETag,ContentType])" 2>&1"
call "%PXLIB%" :cap
set "EXP="!PAYLOAD_MD5!" text/x-pepperx"
call "%PXLIB%" :eq "CopyObject (COPY) keeps the content type"

!AWSJ! s3api copy-object --bucket %BUCKET% --key copy.txt --copy-source %BUCKET%/hello.txt --metadata-directive REPLACE --content-type application/json >nul 2>&1
call "%PXLIB%" :ok "CopyObject (metadata REPLACE)" !errorlevel!

set "C=!AWST! s3api head-object --bucket %BUCKET% --key copy.txt --query ContentType 2>&1"
call "%PXLIB%" :cap
set "EXP=application/json"
call "%PXLIB%" :eq "CopyObject (REPLACE) takes the new content type"

del download.txt 2>nul
!AWSJ! s3api get-object --bucket %BUCKET% --key hello.txt download.txt >nul 2>&1
call "%PXLIB%" :ok "GetObject" !errorlevel!
fc /b payload.txt download.txt >nul 2>&1
call "%PXLIB%" :ok "GetObject byte-identical" !errorlevel!

set "C=!AWST! s3api get-object --bucket %BUCKET% --key hello.txt --range bytes=0-4 range.txt --query "join(' ', [ContentRange,to_string(ContentLength)])" 2>&1"
call "%PXLIB%" :cap
set "EXP=bytes 0-4/!PAYLOAD_LEN! 5"
call "%PXLIB%" :eq "GetObject (Range) headers"
set "C=type range.txt"
call "%PXLIB%" :cap
set "EXP=hello"
call "%PXLIB%" :eq "GetObject (Range) body"

:: presign: the URL is signed locally; fetch it with curl, from this host, at the endpoint given.
!AWST! s3 presign s3://%BUCKET%/hello.txt --expires-in 300 > url.txt 2>nul
set "URL="
set /p URL=<url.txt
set "URL=!URL:%EP%=%ENDPOINT%!"
curl -s "!URL!" > presigned.txt 2>nul
set "C=type presigned.txt"
call "%PXLIB%" :cap
set "EXP=hello pepperx over s3"
call "%PXLIB%" :eq "Presigned GET returns the object"

:: --- An endpoint that verifies signatures: tampered and expired presign -------
if not defined STRICT goto :nostrict
:: Change the first hex digit of the signature (0 becomes 1, anything else 0).
powershell -NoProfile -Command "$u = (Get-Content -LiteralPath 'url.txt' -TotalCount 1); [Text.RegularExpressions.Regex]::Replace($u, 'X-Amz-Signature=(.)', { param($m) 'X-Amz-Signature=' + $(if ($m.Groups[1].Value -eq '0') { '1' } else { '0' }) })" > bad.txt 2>nul
set "BAD="
set /p BAD=<bad.txt
set "BAD=!BAD:%EP%=%ENDPOINT%!"
curl -s -o nul -w "%%{http_code}" "!BAD!" > status.txt 2>nul
set "C=type status.txt"
call "%PXLIB%" :cap
set "EXP=403"
call "%PXLIB%" :eq "Tampered presigned URL refused"
!AWST! s3 presign s3://%BUCKET%/hello.txt --expires-in 1 > url.txt 2>nul
set "URL="
set /p URL=<url.txt
set "URL=!URL:%EP%=%ENDPOINT%!"
timeout /t 3 /nobreak >nul
curl -s -o nul -w "%%{http_code}" "!URL!" > status.txt 2>nul
set "C=type status.txt"
call "%PXLIB%" :cap
set "EXP=403"
call "%PXLIB%" :eq "Expired presigned URL refused"
:nostrict

:: --- PepperX.Warden: wrong secret, another tenant -----------------------------
if not defined OTHERKEY goto :nowarden
set "AWS_SECRET_ACCESS_KEY=%SECRETKEY%x"
!AWSJ! s3api list-objects-v2 --bucket %BUCKET% >nul 2>&1
if errorlevel 1 ( call "%PXLIB%" :pass "Wrong secret refused" ) else ( call "%PXLIB%" :fail "Wrong secret refused" "the request succeeded" )
set "AWS_ACCESS_KEY_ID=%OTHERKEY%"
set "AWS_SECRET_ACCESS_KEY=%OTHERSECRET%"
!AWSJ! s3api get-object --bucket %BUCKET% --key hello.txt other.txt >nul 2>&1
if errorlevel 1 ( call "%PXLIB%" :pass "Another tenant cannot read the bucket" ) else ( call "%PXLIB%" :fail "Another tenant cannot read the bucket" "the read succeeded" )
!AWST! s3api list-buckets --query "Buckets[].Name" > otherbuckets.txt 2>&1
set "HAYFILE=otherbuckets.txt"
set "EXP=%BUCKET%"
call "%PXLIB%" :hasnt "Another tenant does not list the bucket"
set "AWS_ACCESS_KEY_ID=%ACCESSKEY%"
set "AWS_SECRET_ACCESS_KEY=%SECRETKEY%"
:nowarden

:: --- virtual-hosted-style addressing (S17) ----------------------------------
:: The same bucket addressed as <bucket>.<endpoint host>; the CLI picks the style from s3.addressing_style.
if not defined VIRTUAL goto :novirtual
if /i "!PX_MODE_AWS!"=="docker" (
    call "%PXLIB%" :fail "Virtual-hosted addressing" "the AWS CLI docker image cannot resolve <bucket>.<host>; install the AWS CLI"
    goto :novirtual
)
> aws-virtual.cfg echo [default]
>> aws-virtual.cfg echo s3 =
>> aws-virtual.cfg echo     addressing_style = virtual
set "PX_SAVED_CONFIG=%AWS_CONFIG_FILE%"
set "AWS_CONFIG_FILE=%CD%\aws-virtual.cfg"
set "C=!AWST! s3api put-object --bucket %BUCKET% --key virtual.txt --body payload.txt --query ETag 2>&1"
call "%PXLIB%" :cap
set "EXP="!PAYLOAD_MD5!""
call "%PXLIB%" :eq "PutObject (virtual-hosted) ETag is the MD5 of the body"
del virtual.out 2>nul
!AWSJ! s3api get-object --bucket %BUCKET% --key virtual.txt virtual.out >nul 2>&1
call "%PXLIB%" :ok "GetObject (virtual-hosted)" !errorlevel!
fc /b payload.txt virtual.out >nul 2>&1
call "%PXLIB%" :ok "GetObject (virtual-hosted) byte-identical" !errorlevel!
set "C=!AWST! s3api list-objects-v2 --bucket %BUCKET% --prefix virtual --query "join(' ', Contents[].Key)" 2>&1"
call "%PXLIB%" :cap
set "EXP=virtual.txt"
call "%PXLIB%" :eq "ListObjectsV2 (virtual-hosted)"
!AWST! s3 presign s3://%BUCKET%/virtual.txt --expires-in 300 > vurl.txt 2>nul
set "HAYFILE=vurl.txt"
set "EXP=://%BUCKET%."
call "%PXLIB%" :has "Presigned URL is virtual-hosted"
set "VURL="
set /p VURL=<vurl.txt
curl -s "!VURL!" > vpresigned.txt 2>nul
set "C=type vpresigned.txt"
call "%PXLIB%" :cap
set "EXP=hello pepperx over s3"
call "%PXLIB%" :eq "Presigned GET (virtual-hosted) returns the object"
!AWSJ! s3api delete-object --bucket %BUCKET% --key virtual.txt >nul 2>&1
call "%PXLIB%" :ok "DeleteObject (virtual-hosted)" !errorlevel!
set "AWS_CONFIG_FILE=%PX_SAVED_CONFIG%"
:novirtual

set "C=!AWST! s3api list-objects-v2 --bucket %BUCKET% --query "join(' ', Contents[].Key)" 2>&1"
call "%PXLIB%" :cap
set "EXP=copy.txt hello.txt second.txt"
call "%PXLIB%" :eq "ListObjectsV2 keys"

set "C=!AWST! s3api list-objects --bucket %BUCKET% --query "join(' ', Contents[].Key)" 2>&1"
call "%PXLIB%" :cap
set "EXP=copy.txt hello.txt second.txt"
call "%PXLIB%" :eq "ListObjects keys"

!AWSJ! s3api put-bucket-tagging --bucket %BUCKET% --tagging "TagSet=[{Key=team,Value=platform}]" >nul 2>&1
call "%PXLIB%" :ok "PutBucketTagging" !errorlevel!
set "C=!AWST! s3api get-bucket-tagging --bucket %BUCKET% --query "join(' ', [TagSet[0].Key,TagSet[0].Value])" 2>&1"
call "%PXLIB%" :cap
set "EXP=team platform"
call "%PXLIB%" :eq "GetBucketTagging"
!AWSJ! s3api delete-bucket-tagging --bucket %BUCKET% >nul 2>&1
call "%PXLIB%" :ok "DeleteBucketTagging" !errorlevel!

!AWSJ! s3api put-object-tagging --bucket %BUCKET% --key hello.txt --tagging "TagSet=[{Key=env,Value=prod}]" >nul 2>&1
call "%PXLIB%" :ok "PutObjectTagging" !errorlevel!
set "C=!AWST! s3api get-object-tagging --bucket %BUCKET% --key hello.txt --query "join(' ', [TagSet[0].Key,TagSet[0].Value])" 2>&1"
call "%PXLIB%" :cap
set "EXP=env prod"
call "%PXLIB%" :eq "GetObjectTagging"
!AWSJ! s3api delete-object-tagging --bucket %BUCKET% --key hello.txt >nul 2>&1
call "%PXLIB%" :ok "DeleteObjectTagging" !errorlevel!
set "C=!AWST! s3api get-object-tagging --bucket %BUCKET% --key hello.txt --query "length(TagSet)" 2>&1"
call "%PXLIB%" :cap
set "EXP=0"
call "%PXLIB%" :eq "GetObjectTagging after delete is empty"

:: --- multipart upload -------------------------------------------------------
:: aws s3 cp switches to multipart above 8 MiB with 8 MiB parts: 20 MiB is 3 parts.
fsutil file createnew big.bin 20971520 >nul 2>&1
!AWSJ! s3 cp big.bin s3://%BUCKET%/big.bin >nul 2>&1
call "%PXLIB%" :ok "Multipart upload (aws s3 cp, 20 MiB)" !errorlevel!
set "C=!AWST! s3api head-object --bucket %BUCKET% --key big.bin --query ETag 2>&1"
call "%PXLIB%" :cap
set "OUT=!OUT:~-3,2!"
set "EXP=-3"
call "%PXLIB%" :eq "Multipart ETag has the -3 suffix"
!AWSJ! s3 cp s3://%BUCKET%/big.bin big.out >nul 2>&1
call "%PXLIB%" :ok "Multipart download (aws s3 cp)" !errorlevel!
fc /b big.bin big.out >nul 2>&1
call "%PXLIB%" :ok "Multipart round-trip byte-identical" !errorlevel!
!AWSJ! s3api delete-object --bucket %BUCKET% --key big.bin >nul 2>&1
call "%PXLIB%" :ok "DeleteObject (multipart result)" !errorlevel!

set "C=!AWST! s3api create-multipart-upload --bucket %BUCKET% --key mp.bin --query UploadId 2>nul"
call "%PXLIB%" :cap
set "UPLOADID=!OUT!"
if defined UPLOADID ( call "%PXLIB%" :pass "CreateMultipartUpload" ) else ( call "%PXLIB%" :fail "CreateMultipartUpload" "no UploadId" )
set "C=!AWST! s3api list-multipart-uploads --bucket %BUCKET% --query "Uploads[].Key" 2>&1"
call "%PXLIB%" :cap
set "EXP=mp.bin"
call "%PXLIB%" :eq "ListMultipartUploads shows mp.bin"
!AWSJ! s3api abort-multipart-upload --bucket %BUCKET% --key mp.bin --upload-id "!UPLOADID!" >nul 2>&1
call "%PXLIB%" :ok "AbortMultipartUpload" !errorlevel!

:: --- the CLI's default upload modes (S05) -------------------------------------
:: With its default checksum settings, aws s3 cp sends STREAMING-UNSIGNED-PAYLOAD-TRAILER bodies with a CRC64NVME
:: trailer (over HTTP too), and put-object an x-amz-checksum-crc64nvme header. Both store the bytes as sent.
fsutil file createnew modes.bin 9437189 >nul 2>&1
set "AWS_REQUEST_CHECKSUM_CALCULATION=when_supported"
!AWSJ! s3 cp payload.txt s3://%BUCKET%/modes-small.txt >nul 2>&1
call "%PXLIB%" :ok "s3 cp at default checksum settings (trailer)" !errorlevel!
!AWSJ! s3 cp modes.bin s3://%BUCKET%/modes.bin >nul 2>&1
call "%PXLIB%" :ok "s3 cp at default checksum settings (multipart, trailer)" !errorlevel!
set "C=!AWST! s3api put-object --bucket %BUCKET% --key modes-put.txt --body payload.txt --query ETag 2>&1"
call "%PXLIB%" :cap
set "EXP="!PAYLOAD_MD5!""
call "%PXLIB%" :eq "put-object at default checksum settings ETag"
set "AWS_REQUEST_CHECKSUM_CALCULATION=when_required"
del /q modes-small.out modes.out modes-put.out >nul 2>&1
!AWSJ! s3 cp s3://%BUCKET%/modes-small.txt modes-small.out >nul 2>&1
fc /b payload.txt modes-small.out >nul 2>&1
call "%PXLIB%" :ok "s3 cp (trailer) stored byte-identical" !errorlevel!
!AWSJ! s3 cp s3://%BUCKET%/modes.bin modes.out >nul 2>&1
fc /b modes.bin modes.out >nul 2>&1
call "%PXLIB%" :ok "s3 cp (multipart, trailer) stored byte-identical" !errorlevel!
!AWSJ! s3 cp s3://%BUCKET%/modes-put.txt modes-put.out >nul 2>&1
fc /b payload.txt modes-put.out >nul 2>&1
call "%PXLIB%" :ok "put-object (checksum header) stored byte-identical" !errorlevel!
!AWSJ! s3api delete-objects --bucket %BUCKET% --delete "Objects=[{Key=modes-small.txt},{Key=modes.bin},{Key=modes-put.txt}]" >nul 2>&1
call "%PXLIB%" :ok "DeleteObjects (upload modes)" !errorlevel!

:: --- streaming GetObject (S02) ------------------------------------------------
:: s3api get-object reads an object with one GET (s3 cp splits a large download into ranges), so this exercises the
:: node streaming a whole object from storage. 64 MiB keeps the script quick; the Touchstone suites read 3 and 6 GiB
:: objects in one request (S3Protocol.BaselineS02LargeGetObject, S02GetObject6GiB, T-EXT-90, T-EXT-91).
fsutil file createnew stream.bin 67108867 >nul 2>&1
!AWSJ! s3api put-object --bucket %BUCKET% --key stream.bin --body stream.bin >nul 2>&1
call "%PXLIB%" :ok "put-object of 64 MiB (S02)" !errorlevel!
del /q stream.out stream-range.out >nul 2>&1
set "C=!AWST! s3api get-object --bucket %BUCKET% --key stream.bin stream.out --query "to_string(ContentLength)" 2>&1"
call "%PXLIB%" :cap
set "EXP=67108867"
call "%PXLIB%" :eq "get-object of 64 MiB in one request (S02)"
fc /b stream.bin stream.out >nul 2>&1
call "%PXLIB%" :ok "get-object of 64 MiB returns the bytes stored (S02)" !errorlevel!
set "C=!AWST! s3api get-object --bucket %BUCKET% --key stream.bin --range bytes=33554000-33554999 stream-range.out --query ContentRange 2>&1"
call "%PXLIB%" :cap
set "EXP=bytes 33554000-33554999/67108867"
call "%PXLIB%" :eq "get-object --range inside a large object (S02)"
set "RANGESIZE=0"
for %%A in (stream-range.out) do set "RANGESIZE=%%~zA"
set "C=echo !RANGESIZE!"
call "%PXLIB%" :cap
set "EXP=1000"
call "%PXLIB%" :eq "get-object --range returns the range's 1000 bytes (S02)"
!AWSJ! s3api delete-object --bucket %BUCKET% --key stream.bin >nul 2>&1
call "%PXLIB%" :ok "DeleteObject (streaming GetObject)" !errorlevel!
del /q stream.bin stream.out stream-range.out >nul 2>&1

:: --- S26 fixtures: every bucket, and a large object in one GetObject ----------
if not defined PX_BUCKET_FIXTURE goto :nobucketfixture
!AWST! s3api list-buckets --no-paginate --query "Buckets[].Name" > fixture.txt 2>&1
call "%PXLIB%" :fixtureeq "list-buckets --no-paginate returns all %PX_BUCKET_FIXTURE_COUNT% fixture buckets (S04)" fixture.txt
!AWST! s3api list-buckets --prefix %PX_BUCKET_FIXTURE% --page-size 100 --query "Buckets[].Name" > fixture.txt 2>&1
call "%PXLIB%" :fixtureeq "list-buckets --page-size 100 pages through them with continuation tokens (S04)" fixture.txt
:nobucketfixture
if not defined PX_LARGE_OBJECT goto :nolargeobject
call "%PXLIB%" :largegib LARGEGIB
for /f "tokens=1,* delims=/" %%a in ("%PX_LARGE_OBJECT%") do ( set "LARGEBUCKET=%%a" & set "LARGEKEY=%%b" )
del /q large.out >nul 2>&1
set "C=!AWST! s3api get-object --bucket !LARGEBUCKET! --key !LARGEKEY! large.out --query "to_string(ContentLength)" 2>&1"
call "%PXLIB%" :cap
set "EXP=%PX_LARGE_SIZE%"
call "%PXLIB%" :eq "get-object of the !LARGEGIB! GiB fixture in one request (S02)"
call "%PXLIB%" :largeeq "the !LARGEGIB! GiB fixture's SHA-256 is intact (S02)" large.out
:nolargeobject

:: --- structured value -------------------------------------------------------
> hash.json echo {"Type":"Hash","Value":{"a":"1","b":"2"}}
!AWSJ! s3api put-object --bucket %BUCKET% --key user:1 --body hash.json --content-type application/vnd.pepperx.value+json >nul 2>&1
call "%PXLIB%" :ok "PutObject (hash envelope)" !errorlevel!
set "C=!PX_CMD_AWS! --endpoint-url !EP! --no-cli-pager s3 cp s3://%BUCKET%/user:1 - 2>&1"
call "%PXLIB%" :cap
set "EXP={"Type":"Hash","Encoding":"Utf8","Count":2,"Value":{"a":"1","b":"2"}}"
call "%PXLIB%" :eq "GetObject returns the envelope"
set "C=!AWST! s3api head-object --bucket %BUCKET% --key user:1 --query "Metadata.\"pepperx-value-type\"" 2>&1"
call "%PXLIB%" :cap
set "EXP=Hash"
call "%PXLIB%" :eq "HeadObject reports the value type"

:: --- Content-MD5 ------------------------------------------------------------
> other.txt echo a different body
for /f "usebackq delims=" %%h in (`powershell -NoProfile -Command "[Convert]::ToBase64String([Security.Cryptography.MD5]::Create().ComputeHash([IO.File]::ReadAllBytes((Resolve-Path 'payload.txt'))))"`) do set "RIGHTMD5=%%h"
for /f "usebackq delims=" %%h in (`powershell -NoProfile -Command "[Convert]::ToBase64String([Security.Cryptography.MD5]::Create().ComputeHash([IO.File]::ReadAllBytes((Resolve-Path 'other.txt'))))"`) do set "WRONGMD5=%%h"
set "C=!AWST! s3api put-object --bucket %BUCKET% --key md5.txt --body payload.txt --content-md5 !RIGHTMD5! --query ETag 2>&1"
call "%PXLIB%" :cap
set "EXP="!PAYLOAD_MD5!""
call "%PXLIB%" :eq "PutObject with the right Content-MD5"
!AWSJ! s3api put-object --bucket %BUCKET% --key md5.txt --body other.txt --content-md5 !RIGHTMD5! > md5out.txt 2>&1
set "HAYFILE=md5out.txt"
set "EXP=BadDigest"
call "%PXLIB%" :has "PutObject with a wrong Content-MD5 is BadDigest"
!AWSJ! s3api put-object --bucket %BUCKET% --key md5.txt --body other.txt --content-md5 not-a-digest > md5out.txt 2>&1
set "EXP=InvalidDigest"
call "%PXLIB%" :has "PutObject with a malformed Content-MD5 is InvalidDigest"
set "C=!AWST! s3api head-object --bucket %BUCKET% --key md5.txt --query ETag 2>&1"
call "%PXLIB%" :cap
set "EXP="!PAYLOAD_MD5!""
call "%PXLIB%" :eq "A refused PutObject changes nothing"
set "C=!AWST! s3api create-multipart-upload --bucket %BUCKET% --key md5.bin --query UploadId 2>nul"
call "%PXLIB%" :cap
set "UPLOADID=!OUT!"
!AWSJ! s3api upload-part --bucket %BUCKET% --key md5.bin --upload-id "!UPLOADID!" --part-number 1 --body other.txt --content-md5 !RIGHTMD5! > md5out.txt 2>&1
set "EXP=BadDigest"
call "%PXLIB%" :has "UploadPart with a wrong Content-MD5 is BadDigest"
set "C=!AWST! s3api list-parts --bucket %BUCKET% --key md5.bin --upload-id "!UPLOADID!" --query "Parts[].PartNumber" 2>&1"
call "%PXLIB%" :cap
set "EXP=None"
call "%PXLIB%" :eq "A refused UploadPart stages nothing"
!AWSJ! s3api abort-multipart-upload --bucket %BUCKET% --key md5.bin --upload-id "!UPLOADID!" >nul 2>&1
!AWSJ! s3api put-object-tagging --bucket %BUCKET% --key md5.txt --tagging "TagSet=[{Key=env,Value=prod}]" --content-md5 !WRONGMD5! > md5out.txt 2>&1
set "EXP=BadDigest"
call "%PXLIB%" :has "PutObjectTagging with a wrong Content-MD5 is BadDigest"
!AWSJ! s3api put-bucket-tagging --bucket %BUCKET% --tagging "TagSet=[{Key=team,Value=platform}]" --content-md5 !WRONGMD5! > md5out.txt 2>&1
set "EXP=BadDigest"
call "%PXLIB%" :has "PutBucketTagging with a wrong Content-MD5 is BadDigest"
!AWSJ! s3api delete-object --bucket %BUCKET% --key md5.txt >nul 2>&1
call "%PXLIB%" :ok "DeleteObject (Content-MD5 object)" !errorlevel!

:: --- flexible checksums (S10) -------------------------------------------------
:: A checksum the CLI sends is verified and stored; head-object and get-object return it with --checksum-mode ENABLED;
:: a wrong one is BadDigest and changes nothing; an upload without one gets CRC64NVME, as Amazon S3 does.
for %%a in (CRC32 CRC32C CRC64NVME SHA1 SHA256) do (
  set "C=!AWST! s3api put-object --bucket %BUCKET% --key ck-%%a.txt --body payload.txt --checksum-algorithm %%a --query Checksum%%a 2>&1"
  call "%PXLIB%" :cap
  set "EXP=!OUT!"
  set "C=!AWST! s3api head-object --bucket %BUCKET% --key ck-%%a.txt --checksum-mode ENABLED --query Checksum%%a 2>&1"
  call "%PXLIB%" :cap
  call "%PXLIB%" :eq "put-object --checksum-algorithm %%a is stored and returned"
)
set "HEADSUM=!OUT!"
for /f "usebackq delims=" %%h in (`powershell -NoProfile -Command "[Convert]::ToBase64String([Security.Cryptography.SHA256]::Create().ComputeHash([IO.File]::ReadAllBytes((Resolve-Path 'payload.txt'))))"`) do set "EXP=%%h"
call "%PXLIB%" :eq "the stored SHA256 is the payload's"
set "C=!AWST! s3api get-object --bucket %BUCKET% --key ck-SHA256.txt --checksum-mode ENABLED ck.out --query ChecksumSHA256 2>&1"
call "%PXLIB%" :cap
set "EXP=!HEADSUM!"
call "%PXLIB%" :eq "get-object --checksum-mode returns the SHA256"
!AWSJ! s3api put-object --bucket %BUCKET% --key ck-SHA256.txt --body other.txt --checksum-sha256 !HEADSUM! > ckout.txt 2>&1
set "HAYFILE=ckout.txt"
set "EXP=BadDigest"
call "%PXLIB%" :has "put-object with a wrong --checksum-sha256 is BadDigest"
set "C=!AWST! s3api head-object --bucket %BUCKET% --key ck-SHA256.txt --checksum-mode ENABLED --query ChecksumSHA256 2>&1"
call "%PXLIB%" :cap
set "EXP=!HEADSUM!"
call "%PXLIB%" :eq "a refused put-object changes nothing"
!AWSJ! s3api put-object --bucket %BUCKET% --key ck-default.txt --body payload.txt > ckout.txt 2>&1
set "EXP=ChecksumCRC64NVME"
call "%PXLIB%" :has "put-object without a checksum gets CRC64NVME"
set "C=!AWST! s3api copy-object --bucket %BUCKET% --key ck-copy.txt --copy-source %BUCKET%/ck-SHA1.txt --checksum-algorithm SHA256 --query CopyObjectResult.ChecksumSHA256 2>&1"
call "%PXLIB%" :cap
set "EXP=!HEADSUM!"
call "%PXLIB%" :eq "copy-object --checksum-algorithm SHA256 computes a new checksum"
!AWSJ! s3api delete-objects --bucket %BUCKET% --delete "Objects=[{Key=ck-CRC32.txt},{Key=ck-CRC32C.txt},{Key=ck-CRC64NVME.txt},{Key=ck-SHA1.txt},{Key=ck-SHA256.txt},{Key=ck-default.txt},{Key=ck-copy.txt}]" >nul 2>&1
call "%PXLIB%" :ok "DeleteObjects (checksum objects)" !errorlevel!

:: --- user metadata and content headers (S08) ---------------------------------
!AWSJ! s3 cp payload.txt s3://%BUCKET%/meta.txt --metadata mtime=1700000000,owner=ada --content-encoding gzip --cache-control max-age=60 --content-disposition inline >nul 2>&1
call "%PXLIB%" :ok "s3 cp --metadata --content-encoding --cache-control" !errorlevel!
set "C=!AWST! s3api head-object --bucket %BUCKET% --key meta.txt --query "join(' ', [Metadata.mtime,Metadata.owner,ContentEncoding,CacheControl,ContentDisposition])" 2>&1"
call "%PXLIB%" :cap
set "EXP=1700000000 ada gzip max-age=60 inline"
call "%PXLIB%" :eq "HeadObject returns the user metadata and content headers"
set "C=!AWST! s3api get-object --bucket %BUCKET% --key meta.txt --response-content-disposition "attachment; filename=m.txt" meta.out --query ContentDisposition 2>&1"
call "%PXLIB%" :cap
set "EXP=attachment; filename=m.txt"
call "%PXLIB%" :eq "GetObject --response-content-disposition"
!AWSJ! s3api copy-object --bucket %BUCKET% --key meta2.txt --copy-source %BUCKET%/meta.txt --metadata-directive REPLACE --metadata color=blue >nul 2>&1
call "%PXLIB%" :ok "CopyObject (REPLACE with new metadata)" !errorlevel!
set "C=!AWST! s3api head-object --bucket %BUCKET% --key meta2.txt --query "join(' ', [Metadata.color,to_string(Metadata.mtime)])" 2>&1"
call "%PXLIB%" :cap
set "EXP=blue null"
call "%PXLIB%" :eq "CopyObject (REPLACE) takes the request's metadata"
set "BIG="
for /l %%i in (1,1,210) do set "BIG=!BIG!xxxxxxxxxx"
!AWSJ! s3api put-object --bucket %BUCKET% --key big.txt --body payload.txt --metadata big=!BIG! > bigmeta.txt 2>&1
set "HAYFILE=bigmeta.txt"
set "EXP=MetadataTooLarge"
call "%PXLIB%" :has "Over 2 KB of metadata is refused"
!AWSJ! s3api delete-objects --bucket %BUCKET% --delete "Objects=[{Key=meta.txt},{Key=meta2.txt}]" >nul 2>&1
call "%PXLIB%" :ok "DeleteObjects (metadata objects)" !errorlevel!

:: --- headers PepperX refuses (S15) -------------------------------------------
set "SSECKEY=0123456789abcdef0123456789abcdef"
!AWSJ! s3api put-object --bucket %BUCKET% --key sse.txt --body payload.txt --server-side-encryption aws:kms > sseout.txt 2>&1
set "HAYFILE=sseout.txt"
set "EXP=NotImplemented"
call "%PXLIB%" :has "PutObject --server-side-encryption aws:kms is NotImplemented"
!AWSJ! s3 cp payload.txt "s3://%BUCKET%/sse.txt" --sse-c AES256 --sse-c-key !SSECKEY! > sseout.txt 2>&1
set "EXP=NotImplemented"
call "%PXLIB%" :has "s3 cp --sse-c is NotImplemented"
!AWSJ! s3 cp payload.txt "s3://%BUCKET%/sse.txt" --storage-class GLACIER > sseout.txt 2>&1
set "EXP=InvalidStorageClass"
call "%PXLIB%" :has "s3 cp --storage-class GLACIER is InvalidStorageClass"
!AWSJ! s3api put-object --bucket %BUCKET% --key sse.txt --body payload.txt --object-lock-legal-hold-status ON > sseout.txt 2>&1
set "EXP=NotImplemented"
call "%PXLIB%" :has "PutObject with a legal hold is NotImplemented"
!AWSJ! s3api put-object --bucket %BUCKET% --key sse.txt --body payload.txt --expected-bucket-owner 111122223333 > sseout.txt 2>&1
set "EXP=AccessDenied"
call "%PXLIB%" :has "PutObject with a wrong --expected-bucket-owner is AccessDenied"
!AWSJ! s3api head-object --bucket %BUCKET% --key sse.txt >nul 2>&1
if errorlevel 1 (call "%PXLIB%" :ok "The refused writes stored nothing" 0) else (call "%PXLIB%" :ok "The refused writes stored nothing" 1)
!AWSJ! s3api get-object --bucket %BUCKET% --key hello.txt --sse-customer-algorithm AES256 --sse-customer-key !SSECKEY! sse.out > sseout.txt 2>&1
set "EXP=NotImplemented"
call "%PXLIB%" :has "GetObject with SSE-C is NotImplemented"
!AWSJ! s3 cp payload.txt "s3://%BUCKET%/sse.txt" --storage-class STANDARD >nul 2>&1
call "%PXLIB%" :ok "s3 cp --storage-class STANDARD" !errorlevel!
set "C=!AWST! s3api head-object --bucket %BUCKET% --key sse.txt --query StorageClass 2>&1"
call "%PXLIB%" :cap
set "EXP=STANDARD"
call "%PXLIB%" :eq "HeadObject reports STANDARD"
!AWSJ! s3api delete-object --bucket %BUCKET% --key sse.txt >nul 2>&1
call "%PXLIB%" :ok "DeleteObject (STANDARD object)" !errorlevel!
!AWSJ! s3api create-bucket --bucket awslock%RANDOM%%RANDOM% --object-lock-enabled-for-bucket > sseout.txt 2>&1
set "EXP=NotImplemented"
call "%PXLIB%" :has "CreateBucket --object-lock-enabled-for-bucket is NotImplemented"

:: --- ACLs and Object Ownership (S16) -------------------------------------------
:: A bucket with ACLs disabled (Object Ownership BucketOwnerEnforced), answered as Amazon S3 answers for one.
set "C=!AWST! s3api get-bucket-acl --bucket %BUCKET% --query "Grants[0].Permission" 2>&1"
call "%PXLIB%" :cap
set "EXP=FULL_CONTROL"
call "%PXLIB%" :eq "GetBucketAcl is FULL_CONTROL"
set "C=!AWST! s3api get-bucket-acl --bucket %BUCKET% --query "length(Grants)" 2>&1"
call "%PXLIB%" :cap
set "EXP=1"
call "%PXLIB%" :eq "GetBucketAcl has one grant"
set "C=!AWST! s3api get-object-acl --bucket %BUCKET% --key hello.txt --query "Grants[0].Permission" 2>&1"
call "%PXLIB%" :cap
set "EXP=FULL_CONTROL"
call "%PXLIB%" :eq "GetObjectAcl is FULL_CONTROL"
set "C=!AWST! s3api get-bucket-ownership-controls --bucket %BUCKET% --query "OwnershipControls.Rules[0].ObjectOwnership" 2>&1"
call "%PXLIB%" :cap
set "EXP=BucketOwnerEnforced"
call "%PXLIB%" :eq "GetBucketOwnershipControls is BucketOwnerEnforced"
!AWSJ! s3api put-bucket-acl --bucket %BUCKET% --acl private >nul 2>&1
call "%PXLIB%" :ok "PutBucketAcl private" !errorlevel!
!AWSJ! s3api put-object-acl --bucket %BUCKET% --key hello.txt --acl bucket-owner-full-control >nul 2>&1
call "%PXLIB%" :ok "PutObjectAcl bucket-owner-full-control" !errorlevel!
!AWSJ! s3api put-bucket-ownership-controls --bucket %BUCKET% --ownership-controls "Rules=[{ObjectOwnership=BucketOwnerEnforced}]" >nul 2>&1
call "%PXLIB%" :ok "PutBucketOwnershipControls BucketOwnerEnforced" !errorlevel!
!AWSJ! s3api put-object --bucket %BUCKET% --key public.txt --body payload.txt --acl public-read > aclout.txt 2>&1
set "HAYFILE=aclout.txt"
set "EXP=AccessControlListNotSupported"
call "%PXLIB%" :has "PutObject public-read is AccessControlListNotSupported"
!AWSJ! s3api head-object --bucket %BUCKET% --key public.txt > aclout.txt 2>&1
set "EXP=Not Found"
call "%PXLIB%" :has "The refused PutObject stored nothing"
!AWSJ! s3api put-bucket-acl --bucket %BUCKET% --acl public-read > aclout.txt 2>&1
set "EXP=AccessControlListNotSupported"
call "%PXLIB%" :has "PutBucketAcl public-read is AccessControlListNotSupported"
!AWSJ! s3api put-bucket-ownership-controls --bucket %BUCKET% --ownership-controls "Rules=[{ObjectOwnership=ObjectWriter}]" > aclout.txt 2>&1
set "EXP=InvalidRequest"
call "%PXLIB%" :has "PutBucketOwnershipControls ObjectWriter is InvalidRequest"

:: --- conditional reads (S12) ----------------------------------------------------
:: The ETag is passed unquoted (PepperX, like Amazon S3, accepts it), which keeps cmd quoting simple.
set "C=!AWST! s3api head-object --bucket %BUCKET% --key hello.txt --query LastModified 2>&1"
call "%PXLIB%" :cap
set "LASTMOD=!OUT!"
!AWSJ! s3api get-object --bucket %BUCKET% --key hello.txt --if-none-match !PAYLOAD_MD5! cond.out > condout.txt 2>&1
set "HAYFILE=condout.txt"
set "EXP=(304)"
call "%PXLIB%" :has "GetObject with a matching --if-none-match is 304"
!AWSJ! s3api head-object --bucket %BUCKET% --key hello.txt --if-none-match !PAYLOAD_MD5! > condout.txt 2>&1
call "%PXLIB%" :has "HeadObject with a matching --if-none-match is 304"
!AWSJ! s3api get-object --bucket %BUCKET% --key hello.txt --if-modified-since !LASTMOD! cond.out > condout.txt 2>&1
call "%PXLIB%" :has "GetObject --if-modified-since Last-Modified is 304"
!AWSJ! s3api get-object --bucket %BUCKET% --key hello.txt --if-match 0123456789abcdef0123456789abcdef cond.out > condout.txt 2>&1
set "EXP=PreconditionFailed"
call "%PXLIB%" :has "GetObject with a stale --if-match is PreconditionFailed"
!AWSJ! s3api get-object --bucket %BUCKET% --key hello.txt --if-unmodified-since 2000-01-01T00:00:00Z cond.out > condout.txt 2>&1
call "%PXLIB%" :has "GetObject --if-unmodified-since 2000 is PreconditionFailed"
!AWSJ! s3api get-object --bucket %BUCKET% --key hello.txt --if-match !PAYLOAD_MD5! --if-unmodified-since 2000-01-01T00:00:00Z cond.out >nul 2>&1
call "%PXLIB%" :ok "GetObject: a true --if-match overrides a false --if-unmodified-since" !errorlevel!
if not exist sync mkdir sync
> sync\s.txt echo sync me
!AWSJ! s3 sync sync s3://%BUCKET%/sync/ --no-progress >nul 2>&1
call "%PXLIB%" :ok "s3 sync up" !errorlevel!
set "C=!AWSJ! s3 sync sync s3://%BUCKET%/sync/ --no-progress 2>&1"
call "%PXLIB%" :cap
set "EXP="
call "%PXLIB%" :eq "A second s3 sync up transfers nothing"
!AWSJ! s3 sync s3://%BUCKET%/sync/ syncdown --no-progress >nul 2>&1
call "%PXLIB%" :ok "s3 sync down" !errorlevel!
set "C=!AWSJ! s3 sync s3://%BUCKET%/sync/ syncdown --no-progress 2>&1"
call "%PXLIB%" :cap
set "EXP="
call "%PXLIB%" :eq "A second s3 sync down transfers nothing"
!AWSJ! s3 rm s3://%BUCKET%/sync/ --recursive >nul 2>&1
call "%PXLIB%" :ok "s3 rm the synced objects" !errorlevel!

:: --- part-aware reads (S14) -----------------------------------------------------
:: s3 cp uploads 17 MiB + 3 bytes as three parts (8 MiB, 8 MiB, 1 MiB + 3); get-object and head-object --part-number read
:: them back one by one, as part-based downloaders do.
fsutil file createnew parts.bin 17825795 >nul 2>&1
!AWSJ! s3 cp parts.bin s3://%BUCKET%/parts.bin --no-progress >nul 2>&1
call "%PXLIB%" :ok "s3 cp of 17 MiB in three parts (S14)" !errorlevel!
set "C=!AWST! s3api head-object --bucket %BUCKET% --key parts.bin --part-number 1 --query "join(' ', [to_string(PartsCount),to_string(ContentLength),ContentRange])" 2>&1"
call "%PXLIB%" :cap
set "EXP=3 8388608 bytes 0-8388607/17825795"
call "%PXLIB%" :eq "head-object --part-number 1: parts count, length, and range (S14)"
del /q parts.1 parts.2 parts.3 parts.out >nul 2>&1
set "C=!AWST! s3api get-object --bucket %BUCKET% --key parts.bin --part-number 1 parts.1 --query ContentRange 2>&1"
call "%PXLIB%" :cap
set "EXP=bytes 0-8388607/17825795"
call "%PXLIB%" :eq "get-object --part-number 1 (S14)"
set "C=!AWST! s3api get-object --bucket %BUCKET% --key parts.bin --part-number 2 parts.2 --query ContentRange 2>&1"
call "%PXLIB%" :cap
set "EXP=bytes 8388608-16777215/17825795"
call "%PXLIB%" :eq "get-object --part-number 2 (S14)"
set "C=!AWST! s3api get-object --bucket %BUCKET% --key parts.bin --part-number 3 parts.3 --query "join(' ', [to_string(PartsCount),ContentRange])" 2>&1"
call "%PXLIB%" :cap
set "EXP=3 bytes 16777216-17825794/17825795"
call "%PXLIB%" :eq "get-object --part-number 3 (S14)"
copy /b parts.1 + parts.2 + parts.3 parts.out >nul 2>&1
fc /b parts.bin parts.out >nul 2>&1
call "%PXLIB%" :ok "the three parts reassemble the object byte for byte (S14)" !errorlevel!
!AWSJ! s3api get-object --bucket %BUCKET% --key parts.bin --part-number 4 parts.x > partsout.txt 2>&1
set "HAYFILE=partsout.txt"
set "EXP=InvalidPartNumber"
call "%PXLIB%" :has "get-object --part-number 4 of 3 is InvalidPartNumber (S14)"
!AWSJ! s3api get-object --bucket %BUCKET% --key parts.bin --part-number 1 --range bytes=0-9 parts.x > partsout.txt 2>&1
set "EXP=InvalidRequest"
call "%PXLIB%" :has "get-object --part-number with --range is InvalidRequest (S14)"
set "C=!AWST! s3api get-object --bucket %BUCKET% --key hello.txt --part-number 1 parts.x --query "join(' ', [to_string(PartsCount),ContentRange])" 2>&1"
call "%PXLIB%" :cap
set /a "PAYLOAD_LAST=PAYLOAD_LEN-1"
set "EXP=null bytes 0-!PAYLOAD_LAST!/!PAYLOAD_LEN!"
call "%PXLIB%" :eq "get-object --part-number 1 of a single-part object is the whole object (S14)"
!AWSJ! s3api get-object --bucket %BUCKET% --key hello.txt --part-number 2 parts.x > partsout.txt 2>&1
set "EXP=InvalidPartNumber"
call "%PXLIB%" :has "get-object --part-number 2 of a single-part object is InvalidPartNumber (S14)"
!AWSJ! s3api delete-object --bucket %BUCKET% --key parts.bin >nul 2>&1
call "%PXLIB%" :ok "DeleteObject (part-aware reads)" !errorlevel!

:: --- multipart checksums (S11) --------------------------------------------------
:: create-multipart-upload records the algorithm and type; upload-part returns each part's checksum and list-parts reports
:: it; complete-multipart-upload checks the listed part checksums (a wrong one is InvalidPart) and stores a composite
:: checksum with -N, which a part read reports per part; s3 cp at the CLI's defaults stores CRC64NVME FULL_OBJECT (the
:: part CRCs combined), which the CLI validates on download.
set "C=!AWST! s3api create-multipart-upload --bucket %BUCKET% --key mpck.bin --checksum-algorithm CRC32 --query "join(' ', [ChecksumAlgorithm,ChecksumType])" 2>&1"
call "%PXLIB%" :cap
set "EXP=CRC32 COMPOSITE"
call "%PXLIB%" :eq "create-multipart-upload --checksum-algorithm CRC32 is COMPOSITE (S11)"
set "C=!AWST! s3api list-multipart-uploads --bucket %BUCKET% --prefix mpck.bin --query "Uploads[0].UploadId" 2>nul"
call "%PXLIB%" :cap
set "MPCKID=!OUT!"
set "C=!AWST! s3api upload-part --bucket %BUCKET% --key mpck.bin --upload-id "!MPCKID!" --part-number 1 --body payload.txt --checksum-algorithm CRC32 --query ChecksumCRC32 2>&1"
call "%PXLIB%" :cap
set "PARTSUM=!OUT!"
set "OUT=!PARTSUM:~6,2!"
set "EXP==="
call "%PXLIB%" :eq "upload-part returns the part's CRC32 (S11)"
set "C=!AWST! s3api list-parts --bucket %BUCKET% --key mpck.bin --upload-id "!MPCKID!" --query "join(' ', [ChecksumAlgorithm,ChecksumType,Parts[0].ChecksumCRC32])" 2>&1"
call "%PXLIB%" :cap
set "EXP=CRC32 COMPOSITE !PARTSUM!"
call "%PXLIB%" :eq "list-parts reports the algorithm, type, and part checksum (S11)"
> mpck-wrong.json echo {"Parts":[{"PartNumber":1,"ETag":"\"!PAYLOAD_MD5!\"","ChecksumCRC32":"AAAAAA=="}]}
> mpck-right.json echo {"Parts":[{"PartNumber":1,"ETag":"\"!PAYLOAD_MD5!\"","ChecksumCRC32":"!PARTSUM!"}]}
!AWSJ! s3api complete-multipart-upload --bucket %BUCKET% --key mpck.bin --upload-id "!MPCKID!" --multipart-upload file://mpck-wrong.json > mpckout.txt 2>&1
set "HAYFILE=mpckout.txt"
set "EXP=InvalidPart"
call "%PXLIB%" :has "complete-multipart-upload with a wrong part checksum is InvalidPart (S11)"
set "C=!AWST! s3api complete-multipart-upload --bucket %BUCKET% --key mpck.bin --upload-id "!MPCKID!" --multipart-upload file://mpck-right.json --query "join(' ', [ChecksumCRC32,ChecksumType])" 2>&1"
call "%PXLIB%" :cap
set "OUT=!OUT:~8!"
set "EXP=-1 COMPOSITE"
call "%PXLIB%" :eq "complete-multipart-upload stores a composite CRC32 (S11)"
set "C=!AWST! s3api get-object --bucket %BUCKET% --key mpck.bin --part-number 1 --checksum-mode ENABLED mpck.out --query ChecksumCRC32 2>&1"
call "%PXLIB%" :cap
set "EXP=!PARTSUM!"
call "%PXLIB%" :eq "get-object --part-number 1 reports the part's CRC32 (S11)"
!AWSJ! s3api create-multipart-upload --bucket %BUCKET% --key mpck2.bin --checksum-algorithm SHA256 --checksum-type FULL_OBJECT > mpckout.txt 2>&1
set "EXP=InvalidRequest"
call "%PXLIB%" :has "create-multipart-upload with SHA256 FULL_OBJECT is InvalidRequest (S11)"
set "AWS_REQUEST_CHECKSUM_CALCULATION=when_supported"
!AWSJ! s3 cp big.bin s3://%BUCKET%/mpck-default.bin --no-progress >nul 2>&1
call "%PXLIB%" :ok "s3 cp of 20 MiB at default checksum settings (S11)" !errorlevel!
set "AWS_REQUEST_CHECKSUM_CALCULATION=when_required"
set "C=!AWST! s3api head-object --bucket %BUCKET% --key mpck-default.bin --checksum-mode ENABLED --query ChecksumType 2>&1"
call "%PXLIB%" :cap
set "EXP=FULL_OBJECT"
call "%PXLIB%" :eq "s3 cp at defaults stores a FULL_OBJECT checksum (S11)"
del /q mpck-default.out >nul 2>&1
set "AWS_RESPONSE_CHECKSUM_VALIDATION=when_supported"
!AWSJ! s3 cp s3://%BUCKET%/mpck-default.bin mpck-default.out --no-progress >nul 2>&1
call "%PXLIB%" :ok "s3 cp down validates the combined CRC64NVME (S11)" !errorlevel!
set "AWS_RESPONSE_CHECKSUM_VALIDATION=when_required"
fc /b big.bin mpck-default.out >nul 2>&1
call "%PXLIB%" :ok "the FULL_OBJECT round trip is byte-identical (S11)" !errorlevel!
!AWSJ! s3api delete-objects --bucket %BUCKET% --delete "Objects=[{Key=mpck.bin},{Key=mpck-default.bin}]" >nul 2>&1
call "%PXLIB%" :ok "DeleteObjects (multipart checksums)" !errorlevel!

:: --- conditional writes (S13) -------------------------------------------------
:: ETags are passed unquoted, as above. The multipart and CopyObject cases are in AwsCliTest.sh and T-EXT-92.
> cw1.txt echo first
> cw2.txt echo second
set "C=!AWST! s3api put-object --bucket %BUCKET% --key cw.txt --body cw1.txt --if-none-match * --query ETag 2>&1"
call "%PXLIB%" :cap
set "CW1=!OUT:"=!"
!AWSJ! s3api head-object --bucket %BUCKET% --key cw.txt >nul 2>&1
call "%PXLIB%" :ok "PutObject --if-none-match * on a missing key" !errorlevel!
!AWSJ! s3api put-object --bucket %BUCKET% --key cw.txt --body cw2.txt --if-none-match * > cwout.txt 2>&1
set "HAYFILE=cwout.txt"
set "EXP=PreconditionFailed"
call "%PXLIB%" :has "PutObject --if-none-match * on an existing key is PreconditionFailed"
!AWSJ! s3api put-object --bucket %BUCKET% --key cw.txt --body cw2.txt --if-match 0123456789abcdef0123456789abcdef > cwout.txt 2>&1
call "%PXLIB%" :has "PutObject with a stale --if-match is PreconditionFailed"
!AWSJ! s3api delete-object --bucket %BUCKET% --key cw.txt --if-match 0123456789abcdef0123456789abcdef > cwout.txt 2>&1
call "%PXLIB%" :has "DeleteObject with a stale --if-match is PreconditionFailed"
!AWSJ! s3api put-object --bucket %BUCKET% --key cw-missing.txt --body cw2.txt --if-match !CW1! > cwout.txt 2>&1
set "EXP=NoSuchKey"
call "%PXLIB%" :has "PutObject --if-match on a missing key is NoSuchKey"
!AWSJ! s3api put-object --bucket %BUCKET% --key cw.txt --body cw2.txt --if-match !CW1! >nul 2>&1
call "%PXLIB%" :ok "PutObject with a matching --if-match" !errorlevel!
set "C=!AWST! s3api head-object --bucket %BUCKET% --key cw.txt --query ETag 2>&1"
call "%PXLIB%" :cap
set "CW2=!OUT:"=!"
!AWSJ! s3api delete-object --bucket %BUCKET% --key cw.txt --if-match !CW2! >nul 2>&1
call "%PXLIB%" :ok "DeleteObject with a matching --if-match" !errorlevel!

:: --- deletes ----------------------------------------------------------------
!AWSJ! s3api delete-object --bucket %BUCKET% --key hello.txt >nul 2>&1
call "%PXLIB%" :ok "DeleteObject" !errorlevel!
!AWSJ! s3api delete-object --bucket %BUCKET% --key hello.txt >nul 2>&1
call "%PXLIB%" :ok "DeleteObject of the same key again succeeds (S03)" !errorlevel!
!AWSJ! s3 rm s3://%BUCKET%/never-written.txt >nul 2>&1
call "%PXLIB%" :ok "s3 rm of a missing key succeeds (S03)" !errorlevel!
!AWSJ! s3 rm s3://%BUCKET%/never-written.txt >nul 2>&1
call "%PXLIB%" :ok "s3 rm of a missing key succeeds again (S03)" !errorlevel!
set "C=!AWST! s3api delete-object --bucket %BUCKET% --key never-written.txt --version-id 0000000000zzzzzzzzzzzzzzzzzzzzzz --query VersionId 2>&1"
call "%PXLIB%" :cap
set "EXP=0000000000zzzzzzzzzzzzzzzzzzzzzz"
call "%PXLIB%" :eq "DeleteObject of an unknown version succeeds and echoes it (S01.4)"
!AWSJ! s3api delete-object --bucket %BUCKET% --key never-written.txt --version-id not-a-version > badversion.txt 2>&1
set "HAYFILE=badversion.txt"
set "EXP=InvalidArgument"
call "%PXLIB%" :has "DeleteObject of a malformed version is InvalidArgument (S01.4)"
set "C=!AWST! s3api delete-objects --bucket %BUCKET% --delete "Objects=[{Key=second.txt},{Key=copy.txt},{Key=user:1}]" --query "length(Deleted)" 2>&1"
call "%PXLIB%" :cap
set "EXP=3"
call "%PXLIB%" :eq "DeleteObjects (batch) deletes 3"
set "C=!AWST! s3api list-objects-v2 --bucket %BUCKET% --query "Contents[].Key" 2>&1"
call "%PXLIB%" :cap
set "EXP=None"
call "%PXLIB%" :eq "Bucket is empty"
!AWSJ! s3api delete-bucket --bucket %BUCKET% >nul 2>&1
call "%PXLIB%" :ok "DeleteBucket" !errorlevel!

:: --- versioning and the lifecycle subset -------------------------------------
set "VBUCKET=awsver%RANDOM%%RANDOM%"
!AWSJ! s3api create-bucket --bucket %VBUCKET% >nul 2>&1
call "%PXLIB%" :ok "CreateBucket (versioning)" !errorlevel!
set "C=!AWST! s3api get-bucket-versioning --bucket %VBUCKET% --query Status 2>&1"
call "%PXLIB%" :cap
set "EXP=None"
call "%PXLIB%" :eq "GetBucketVersioning before enabling has no status"
!AWSJ! s3api put-bucket-versioning --bucket %VBUCKET% --versioning-configuration Status=Enabled >nul 2>&1
call "%PXLIB%" :ok "PutBucketVersioning (Enabled)" !errorlevel!
set "C=!AWST! s3api get-bucket-versioning --bucket %VBUCKET% --query Status 2>&1"
call "%PXLIB%" :cap
set "EXP=Enabled"
call "%PXLIB%" :eq "GetBucketVersioning is Enabled"

> v1.txt echo version one
> v2.txt echo version two
set "C=!AWST! s3api put-object --bucket %VBUCKET% --key doc.txt --body v1.txt --query VersionId 2>nul"
call "%PXLIB%" :cap
set "V1=!OUT!"
set "C=!AWST! s3api put-object --bucket %VBUCKET% --key doc.txt --body v2.txt --query VersionId 2>nul"
call "%PXLIB%" :cap
set "V2=!OUT!"
set "TWO=yes"
if not defined V1 set "TWO=no"
if "!V1!"=="None" set "TWO=no"
if "!V1!"=="null" set "TWO=no"
if "!V1!"=="!V2!" set "TWO=no"
if "!TWO!"=="yes" ( call "%PXLIB%" :pass "PutObject twice makes two versions" ) else ( call "%PXLIB%" :fail "PutObject twice makes two versions" "got '!V1!' and '!V2!'" )
set "C=!AWST! s3api list-object-versions --bucket %VBUCKET% --query "join(' ', Versions[].VersionId)" 2>&1"
call "%PXLIB%" :cap
set "EXP=!V2! !V1!"
call "%PXLIB%" :eq "ListObjectVersions lists both, newest first"

del v1.out 2>nul
!AWSJ! s3api get-object --bucket %VBUCKET% --key doc.txt --version-id "!V1!" v1.out >nul 2>&1
call "%PXLIB%" :ok "GetObject --version-id" !errorlevel!
fc /b v1.txt v1.out >nul 2>&1
call "%PXLIB%" :ok "GetObject --version-id returns the first version" !errorlevel!

set "C=!AWST! s3api delete-object --bucket %VBUCKET% --key doc.txt --query VersionId 2>nul"
call "%PXLIB%" :cap
set "MARKER=!OUT!"
set "C=!AWST! s3api list-object-versions --bucket %VBUCKET% --query "DeleteMarkers[0].VersionId" 2>&1"
call "%PXLIB%" :cap
set "EXP=!MARKER!"
call "%PXLIB%" :eq "DeleteObject leaves a delete marker"
!AWSJ! s3api head-object --bucket %VBUCKET% --key doc.txt >nul 2>&1
if errorlevel 1 ( call "%PXLIB%" :pass "HeadObject of a deleted key fails" ) else ( call "%PXLIB%" :fail "HeadObject of a deleted key fails" "the object is still there" )
set "C=!AWST! s3api list-objects-v2 --bucket %VBUCKET% --query "Contents[].Key" 2>&1"
call "%PXLIB%" :cap
set "EXP=None"
call "%PXLIB%" :eq "ListObjectsV2 leaves the deleted key out"

!AWSJ! s3api delete-object --bucket %VBUCKET% --key doc.txt --version-id "!MARKER!" >nul 2>&1
call "%PXLIB%" :ok "Undelete (delete the marker by its version ID)" !errorlevel!
set "C=!PX_CMD_AWS! --endpoint-url !EP! --no-cli-pager s3 cp s3://%VBUCKET%/doc.txt - 2>&1"
call "%PXLIB%" :cap
set "EXP=version two"
call "%PXLIB%" :eq "The undeleted key is the second version"
!AWSJ! s3api delete-object --bucket %VBUCKET% --key doc.txt --version-id "!V2!" >nul 2>&1
call "%PXLIB%" :ok "Permanent delete of a version" !errorlevel!
set "C=!PX_CMD_AWS! --endpoint-url !EP! --no-cli-pager s3 cp s3://%VBUCKET%/doc.txt - 2>&1"
call "%PXLIB%" :cap
set "EXP=version one"
call "%PXLIB%" :eq "The first version is current again"

> lifecycle.json echo {"Rules":[{"ID":"retention","Filter":{},"Status":"Enabled","NoncurrentVersionExpiration":{"NoncurrentDays":30,"NewerNoncurrentVersions":3},"Expiration":{"ExpiredObjectDeleteMarker":true},"AbortIncompleteMultipartUpload":{"DaysAfterInitiation":7}}]}
!AWSJ! s3api put-bucket-lifecycle-configuration --bucket %VBUCKET% --lifecycle-configuration file://lifecycle.json >nul 2>&1
call "%PXLIB%" :ok "PutBucketLifecycleConfiguration" !errorlevel!
set "C=!AWST! s3api get-bucket-lifecycle-configuration --bucket %VBUCKET% --query "join(' ', [to_string(Rules[0].NoncurrentVersionExpiration.NoncurrentDays),to_string(Rules[0].NoncurrentVersionExpiration.NewerNoncurrentVersions),to_string(Rules[0].Expiration.ExpiredObjectDeleteMarker),to_string(Rules[0].AbortIncompleteMultipartUpload.DaysAfterInitiation)])" 2>&1"
call "%PXLIB%" :cap
set "EXP=30 3 true 7"
call "%PXLIB%" :eq "GetBucketLifecycleConfiguration"
!AWSJ! s3api delete-bucket-lifecycle --bucket %VBUCKET% >nul 2>&1
call "%PXLIB%" :ok "DeleteBucketLifecycle" !errorlevel!
!AWSJ! s3api get-bucket-lifecycle-configuration --bucket %VBUCKET% > nolifecycle.txt 2>&1
set "HAYFILE=nolifecycle.txt"
set "EXP=NoSuchLifecycleConfiguration"
call "%PXLIB%" :has "GetBucketLifecycleConfiguration after delete"

:: A versioned bucket is empty only when every version and marker is gone.
!AWST! s3api list-object-versions --bucket %VBUCKET% --query "[Versions[].VersionId, DeleteMarkers[].VersionId][]" > vids.txt 2>nul
for /f "usebackq tokens=*" %%L in ("vids.txt") do (
    for %%V in (%%L) do (
        if not "%%V"=="None" !AWSJ! s3api delete-object --bucket %VBUCKET% --key doc.txt --version-id "%%V" >nul 2>&1
    )
)
!AWSJ! s3api delete-bucket --bucket %VBUCKET% >nul 2>&1
call "%PXLIB%" :ok "DeleteBucket (versioning)" !errorlevel!

call "%PXLIB%" :summary
exit /b !errorlevel!

:usage
echo Usage: AwsCliTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY] [--region REGION]
echo   --endpoint URL    S3 endpoint   ^(default http://localhost:8001^)
echo   --access-key KEY  S3 access key ^(default PEPPERX_S3_ACCESS_KEY or pepperx^)
echo   --secret-key KEY  S3 secret key ^(default PEPPERX_S3_SECRET_KEY or pepperx^)
echo   --region REGION   S3 region     ^(default us-west-1^)
echo   --strict          the endpoint verifies signatures: adds tampered and expired presigned URL checks
echo   --virtual-host    the endpoint's host is a base domain and *.host resolves to it: adds virtual-hosted checks ^(S17^)
echo   --large-object BUCKET/KEY --large-size N --large-sha256 HEX    a fixture object to read in one GetObject ^(S26^)
echo   --bucket-fixture PREFIX --bucket-fixture-count N                fixture buckets to list ^(S26^)
exit /b 2
