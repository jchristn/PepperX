@echo off
setlocal enabledelayedexpansion
::============================================================================
:: AwsCliTest.bat - exercises the PepperX S3-compatible surface via the AWS CLI.
:: Matches AwsCliTest.sh step for step.
::
:: Usage:
::   AwsCliTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY]
::                  [--region REGION] [--other-access-key KEY --other-secret-key KEY]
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

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--endpoint"   ( set "ENDPOINT=%~2"  & shift & shift & goto parse )
if /i "%~1"=="--access-key" ( set "ACCESSKEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--secret-key" ( set "SECRETKEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--region"     ( set "REGION=%~2"    & shift & shift & goto parse )
if /i "%~1"=="--other-access-key" ( set "OTHERKEY=%~2"    & shift & shift & goto parse )
if /i "%~1"=="--other-secret-key" ( set "OTHERSECRET=%~2" & shift & shift & goto parse )
if /i "%~1"=="--help"       ( goto usage )
echo Unknown argument: %~1
goto usage
:parsed
if "%ENDPOINT:~-1%"=="/" set "ENDPOINT=%ENDPOINT:~0,-1%"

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

:: --- PepperX.Warden: wrong secret, another tenant, expired presign -----------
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
:nowarden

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

:: --- deletes ----------------------------------------------------------------
!AWSJ! s3api delete-object --bucket %BUCKET% --key hello.txt >nul 2>&1
call "%PXLIB%" :ok "DeleteObject" !errorlevel!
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

call "%PXLIB%" :summary
exit /b !errorlevel!

:usage
echo Usage: AwsCliTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY] [--region REGION]
echo   --endpoint URL    S3 endpoint   ^(default http://localhost:8001^)
echo   --access-key KEY  S3 access key ^(default PEPPERX_S3_ACCESS_KEY or pepperx^)
echo   --secret-key KEY  S3 secret key ^(default PEPPERX_S3_SECRET_KEY or pepperx^)
echo   --region REGION   S3 region     ^(default us-west-1^)
exit /b 2
