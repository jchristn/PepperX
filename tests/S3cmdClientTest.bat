@echo off
setlocal enabledelayedexpansion
::============================================================================
:: S3cmdClientTest.bat - exercises the PepperX S3 surface via s3cmd.
:: Matches S3cmdClientTest.sh step for step.
::
:: Usage:
::   S3cmdClientTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY]
::                       [--region REGION] [--other-access-key KEY --other-secret-key KEY]
::                       [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
::                       [--bucket-fixture PREFIX --bucket-fixture-count N]
::
:: Arguments (all optional):
::   --endpoint URL    S3 endpoint.        Default: http://127.0.0.1:8001
::   --access-key KEY  S3 access key.      Default: %PEPPERX_S3_ACCESS_KEY% or pepperx
::   --secret-key KEY  S3 secret key.      Default: %PEPPERX_S3_SECRET_KEY% or pepperx
::   --region REGION   S3 region.          Default: us-west-1
::   --other-access-key, --other-secret-key
::                     Through PepperX.Warden: another tenant's credential. Adds
::                     the Warden checks: a wrong secret and the other tenant's
::                     credential are refused, and the other tenant does not
::                     list the bucket.
::   --large-object, --large-size, --large-sha256
::                     A fixture object (S26): s3cmd get reads it with one
::                     GetObject (into the work directory) and its SHA-256
::                     must match.
::   --bucket-fixture, --bucket-fixture-count
::                     Fixture buckets (S26): ls lists every one of them.
::
:: S26 steps as in S3cmdClientTest.sh: user metadata and conditional PUT
:: (--add-header), a wrong Content-MD5 refused, and the MD5 s3cmd checks on
:: download. s3cmd has no conditional GET.
::
:: s3cmd comes from PEPPERX_CLIENT_S3CMD, the PATH, or the s3cmd image pinned in
:: tests\clients.env (see clients-lib.bat). Keys travel in AWS_ACCESS_KEY_ID and
:: AWS_SECRET_ACCESS_KEY, which s3cmd reads when its configuration has none, so
:: they never appear on a command line. Steps marked "(S01 baseline, Sxx flips)"
:: record today's behavior for a gap in S3_IMPROVEMENTS_PLAN.md; the item named
:: changes them. Exits 0 when every step passes, 1 on a mismatch, 2 on bad
:: arguments, and 3 when s3cmd is unavailable.
::============================================================================

set "PXLIB=%~dp0clients-lib.bat"
set "ENDPOINT=http://127.0.0.1:8001"
set "ACCESSKEY=pepperx"
set "SECRETKEY=pepperx"
if defined PEPPERX_S3_ACCESS_KEY set "ACCESSKEY=%PEPPERX_S3_ACCESS_KEY%"
if defined PEPPERX_S3_SECRET_KEY set "SECRETKEY=%PEPPERX_S3_SECRET_KEY%"
set "REGION=us-west-1"
set "OTHERKEY="
set "OTHERSECRET="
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

set "AWS_ACCESS_KEY_ID=%ACCESSKEY%"
set "AWS_SECRET_ACCESS_KEY=%SECRETKEY%"
set "PX_DOCKER_ENV=AWS_ACCESS_KEY_ID AWS_SECRET_ACCESS_KEY"

call "%PXLIB%" :loadenv
call "%PXLIB%" :work
call "%PXLIB%" :require S3CMD || exit /b 3
call "%PXLIB%" :url S3CMD "%ENDPOINT%"
set "EP=!PX_URL!"
set "SSL=--no-ssl"
if /i "!EP:~0,8!"=="https://" ( set "SSL=--ssl" & set "HOSTPORT=!EP:~8!" ) else ( set "HOSTPORT=!EP:~7!" )
:: --config keeps any s3cmd.ini of the user's out of the run.
set "CFG=NUL"
if "!PX_MODE_S3CMD!"=="docker" set "CFG=/dev/null"
set "S3=!PX_CMD_S3CMD! --config=!CFG! --host=!HOSTPORT! --host-bucket=!HOSTPORT! !SSL! --region=%REGION%"
call "%PXLIB%" :describe S3CMD

> payload.txt echo hello pepperx over s3cmd
call "%PXLIB%" :md5 payload.txt PAYLOAD_MD5
mkdir tree\a 2>nul
<nul set /p "=one" > tree\one.txt
<nul set /p "=two" > tree\a\two.txt
powershell -NoProfile -Command "$b = New-Object byte[] 20971520; (New-Object Random).NextBytes($b); [IO.File]::WriteAllBytes('big.bin', $b)" >nul 2>&1
set "BUCKET=sctest%RANDOM%%RANDOM%"

echo Running s3cmd tests against %ENDPOINT%  (region %REGION%)
echo s3cmd: !PX_DESC!
echo Test bucket: %BUCKET%
echo.

!S3! mb s3://%BUCKET% >nul 2>&1
call "%PXLIB%" :ok "mb (CreateBucket)" !errorlevel!
!S3! ls > ls.txt 2>&1
set "HAYFILE=ls.txt"
set "EXP=s3://%BUCKET%"
call "%PXLIB%" :has "ls lists the bucket"
!S3! put payload.txt s3://%BUCKET%/payload.txt >nul 2>&1
call "%PXLIB%" :ok "put (PutObject)" !errorlevel!
!S3! get --force s3://%BUCKET%/payload.txt got.txt >nul 2>&1
call "%PXLIB%" :ok "get (GetObject)" !errorlevel!
fc /b payload.txt got.txt >nul 2>&1
call "%PXLIB%" :ok "get is byte-identical" !errorlevel!
!S3! info s3://%BUCKET%/payload.txt > info.txt 2>&1
set "HAYFILE=info.txt"
set "EXP=MD5 sum:   !PAYLOAD_MD5!"
call "%PXLIB%" :has "info reports the MD5"
set "EXP=Storage:   STANDARD"
call "%PXLIB%" :has "info reports STANDARD storage"
:: s3cmd keeps file attributes (mtime, mode, owner) in x-amz-meta-s3cmd-attrs, which the node stores and returns (S08).
set "EXP=s3cmd-attrs"
call "%PXLIB%" :has "file attributes are kept (S08)"
!S3! info s3://%BUCKET% > binfo.txt 2>&1
set "HAYFILE=binfo.txt"
set "EXP=Location:  %REGION%"
call "%PXLIB%" :has "info on the bucket reports the region"
!S3! put big.bin s3://%BUCKET%/big.bin >nul 2>&1
call "%PXLIB%" :ok "put 20 MiB (multipart)" !errorlevel!
!S3! get --force s3://%BUCKET%/big.bin big.out >nul 2>&1
call "%PXLIB%" :ok "get 20 MiB" !errorlevel!
fc /b big.bin big.out >nul 2>&1
call "%PXLIB%" :ok "20 MiB round trip byte-identical" !errorlevel!
!S3! sync tree/ s3://%BUCKET%/tree/ >nul 2>&1
call "%PXLIB%" :ok "sync a directory up" !errorlevel!
!S3! ls -r s3://%BUCKET%/tree/ > lsr.txt 2>&1
set "HAYFILE=lsr.txt"
set "EXP=s3://%BUCKET%/tree/a/two.txt"
call "%PXLIB%" :has "ls -r lists tree/a/two.txt"
set "EXP=s3://%BUCKET%/tree/one.txt"
call "%PXLIB%" :has "ls -r lists tree/one.txt"
!S3! cp s3://%BUCKET%/payload.txt s3://%BUCKET%/copy.txt >nul 2>&1
call "%PXLIB%" :ok "cp (CopyObject)" !errorlevel!

:: S16: a bucket with ACLs disabled (BucketOwnerEnforced). info reads the ACL; a private ACL is accepted (it changes
:: nothing); a public one is refused, as Amazon S3 refuses it on such a bucket.
!S3! info s3://%BUCKET%/payload.txt > aclinfo.txt 2>&1
set "HAYFILE=aclinfo.txt"
set "EXP=: FULL_CONTROL"
call "%PXLIB%" :has "info reports the owner's FULL_CONTROL (S16)"
!S3! setacl --acl-private s3://%BUCKET%/payload.txt >nul 2>&1
call "%PXLIB%" :ok "setacl --acl-private (S16)" !errorlevel!
!S3! setacl --acl-public s3://%BUCKET%/payload.txt > setacl.txt 2>&1
set "HAYFILE=setacl.txt"
set "EXP=AccessControlListNotSupported"
call "%PXLIB%" :has "setacl --acl-public is AccessControlListNotSupported (S16)"

:: --- S26: the conformance features ---------------------------------------------
> other.txt echo replacement
!S3! put --add-header=x-amz-meta-color:blue payload.txt s3://%BUCKET%/meta.txt >nul 2>&1
call "%PXLIB%" :ok "put --add-header x-amz-meta-color" !errorlevel!
!S3! info s3://%BUCKET%/meta.txt > info.txt 2>&1
set "HAYFILE=info.txt"
set "EXP=x-amz-meta-color: blue"
call "%PXLIB%" :has "info returns the user metadata (S08)"
!S3! put "--add-header=If-None-Match:*" other.txt s3://%BUCKET%/meta.txt > cond.txt 2>&1
set "HAYFILE=cond.txt"
set "EXP=412 (PreconditionFailed)"
call "%PXLIB%" :has "put with If-None-Match: * on an existing key is 412 (S13)"
!S3! info s3://%BUCKET%/meta.txt > info.txt 2>&1
set "HAYFILE=info.txt"
set "EXP=MD5 sum:   !PAYLOAD_MD5!"
call "%PXLIB%" :has "the refused upload changed nothing (S13)"
!S3! put "--add-header=If-None-Match:*" other.txt s3://%BUCKET%/cas.txt >nul 2>&1
call "%PXLIB%" :ok "put with If-None-Match: * on a new key (S13)" !errorlevel!
!S3! put "--add-header=If-Match:\"!PAYLOAD_MD5!\"" payload.txt s3://%BUCKET%/cas.txt > cond.txt 2>&1
set "HAYFILE=cond.txt"
set "EXP=412 (PreconditionFailed)"
call "%PXLIB%" :has "put with a stale If-Match is 412 (S13)"
set "OTHERMD5="
for /f "usebackq delims=" %%h in (`powershell -NoProfile -Command "[Convert]::ToBase64String([Security.Cryptography.MD5]::Create().ComputeHash([IO.File]::ReadAllBytes('other.txt')))"`) do set "OTHERMD5=%%h"
!S3! put "--add-header=Content-MD5:!OTHERMD5!" payload.txt s3://%BUCKET%/md5.txt > cond.txt 2>&1
set "EXP=BadDigest"
call "%PXLIB%" :has "put with a wrong Content-MD5 is BadDigest (S09)"
!S3! get --force s3://%BUCKET%/md5.txt md5.out > cond.txt 2>&1
set "EXP=does not exist"
call "%PXLIB%" :has "the refused upload stored nothing (S09)"
rem s3cmd signs the SHA-256 of every body (verified by the node) and checks the MD5 of what it downloads.
!S3! get --force s3://%BUCKET%/cas.txt cas.out > cond.txt 2>&1
set "EXP=MD5 signatures do not match"
call "%PXLIB%" :hasnt "get verifies the MD5 of the download"
fc /b other.txt cas.out >nul 2>&1
call "%PXLIB%" :ok "get is byte-identical" !errorlevel!
!S3! del s3://%BUCKET%/cas.txt s3://%BUCKET%/meta.txt >nul 2>&1
call "%PXLIB%" :ok "del (S26 objects)" !errorlevel!

if not defined PX_BUCKET_FIXTURE goto :nobucketfixture
!S3! ls > fixture.txt 2>nul
call "%PXLIB%" :fixtureeq "ls lists all %PX_BUCKET_FIXTURE_COUNT% fixture buckets (S04)" fixture.txt
:nobucketfixture
if not defined PX_LARGE_OBJECT goto :nolargeobject
call "%PXLIB%" :largegib LARGEGIB
!S3! get s3://%PX_LARGE_OBJECT% - > large.out 2>nul
call "%PXLIB%" :largeeq "get to stdout streams the !LARGEGIB! GiB fixture in one GetObject, SHA-256 intact (S02)" large.out
:nolargeobject

:: --- PepperX.Warden: wrong secret, another tenant -----------------------------
if not defined OTHERKEY goto :nowarden
set "AWS_SECRET_ACCESS_KEY=%SECRETKEY%x"
!S3! ls s3://%BUCKET% >nul 2>&1
if errorlevel 1 ( call "%PXLIB%" :pass "Wrong secret refused" ) else ( call "%PXLIB%" :fail "Wrong secret refused" "the listing succeeded" )
set "AWS_ACCESS_KEY_ID=%OTHERKEY%"
set "AWS_SECRET_ACCESS_KEY=%OTHERSECRET%"
!S3! get --force s3://%BUCKET%/payload.txt other.txt >nul 2>&1
if errorlevel 1 ( call "%PXLIB%" :pass "Another tenant cannot read the bucket" ) else ( call "%PXLIB%" :fail "Another tenant cannot read the bucket" "the read succeeded" )
!S3! ls > otherls.txt 2>&1
set "HAYFILE=otherls.txt"
set "EXP=%BUCKET%"
call "%PXLIB%" :hasnt "Another tenant does not list the bucket"
set "AWS_ACCESS_KEY_ID=%ACCESSKEY%"
set "AWS_SECRET_ACCESS_KEY=%SECRETKEY%"
:nowarden

!S3! del s3://%BUCKET%/copy.txt >nul 2>&1
call "%PXLIB%" :ok "del (DeleteObject)" !errorlevel!
!S3! del s3://%BUCKET%/copy.txt >nul 2>&1
call "%PXLIB%" :ok "del of the same key again succeeds (S03)" !errorlevel!
!S3! rb --recursive --force s3://%BUCKET% >nul 2>&1
call "%PXLIB%" :ok "rb --recursive (empty and delete the bucket)" !errorlevel!
!S3! ls > ls2.txt 2>&1
set "HAYFILE=ls2.txt"
set "EXP=s3://%BUCKET%"
call "%PXLIB%" :hasnt "the bucket is gone"

call "%PXLIB%" :summary
exit /b !errorlevel!

:usage
echo Usage: S3cmdClientTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY] [--region REGION]
echo                            [--other-access-key KEY --other-secret-key KEY]
echo                            [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
echo                            [--bucket-fixture PREFIX --bucket-fixture-count N]
echo   --endpoint URL    S3 endpoint   ^(default http://127.0.0.1:8001^)
echo   --access-key KEY  S3 access key ^(default PEPPERX_S3_ACCESS_KEY or pepperx^)
echo   --secret-key KEY  S3 secret key ^(default PEPPERX_S3_SECRET_KEY or pepperx^)
echo   --region REGION   S3 region     ^(default us-west-1^)
exit /b 2
