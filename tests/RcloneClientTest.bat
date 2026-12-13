@echo off
setlocal enabledelayedexpansion
::============================================================================
:: RcloneClientTest.bat - exercises the PepperX S3 surface via rclone.
:: Matches RcloneClientTest.sh step for step.
::
:: Usage:
::   RcloneClientTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY]
::                        [--region REGION] [--other-access-key KEY --other-secret-key KEY]
::                        [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
::                        [--bucket-fixture PREFIX --bucket-fixture-count N]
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
::                     A fixture object (S26): rclone cat reads it with one
::                     GetObject (into the work directory) and its SHA-256
::                     must match.
::   --bucket-fixture, --bucket-fixture-count
::                     Fixture buckets (S26): lsd lists every one of them.
::
:: S26 steps as in RcloneClientTest.sh: user metadata, conditional GET and PUT,
:: MD5 upload and verified download, and DeleteObject of a missing key, twice.
::
:: rclone comes from PEPPERX_CLIENT_RCLONE, the PATH, or the rclone/rclone image
:: pinned in tests\clients.env (see clients-lib.bat). The remote is configured
:: with RCLONE_CONFIG_<REMOTE>_* variables, so keys never appear on a command
:: line. Steps marked "(S01 baseline, Sxx flips)" record today's behavior for a
:: gap in S3_IMPROVEMENTS_PLAN.md; the item named changes them. Exits 0 when
:: every step passes, 1 on a mismatch, 2 on bad arguments, and 3 when rclone is
:: unavailable.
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

:: Every remote's variables are named before :require, so a Docker run copies them.
set "PX_DOCKER_ENV=RCLONE_CONFIG"
for %%R in (PX OTHER BAD) do (
    for %%F in (TYPE PROVIDER ENDPOINT REGION FORCE_PATH_STYLE ACCESS_KEY_ID SECRET_ACCESS_KEY) do set "PX_DOCKER_ENV=!PX_DOCKER_ENV! RCLONE_CONFIG_%%R_%%F"
)

call "%PXLIB%" :loadenv
call "%PXLIB%" :work
call "%PXLIB%" :require RCLONE || exit /b 3
call "%PXLIB%" :url RCLONE "%ENDPOINT%"
set "EP=!PX_URL!"
call "%PXLIB%" :describe RCLONE

:: Keep any rclone.conf of the user's out of the run: point at a file that does not exist.
set "RCLONE_CONFIG=%PX_WORK%\rclone-none.conf"
if "!PX_MODE_RCLONE!"=="docker" set "RCLONE_CONFIG=/work/rclone-none.conf"
call :remote PX "%ACCESSKEY%" "%SECRETKEY%"
if defined OTHERKEY (
    call :remote OTHER "%OTHERKEY%" "%OTHERSECRET%"
    call :remote BAD "%ACCESSKEY%" "%SECRETKEY%x"
)
set "RC=!PX_CMD_RCLONE! --retries 1 --low-level-retries 1"

> payload.txt echo hello pepperx over rclone
mkdir tree\a\b 2>nul
<nul set /p "=one" > tree\one.txt
<nul set /p "=two" > tree\a\two.txt
<nul set /p "=three" > tree\a\b\three.txt
powershell -NoProfile -Command "$b = New-Object byte[] 20971520; (New-Object Random).NextBytes($b); [IO.File]::WriteAllBytes('big.bin', $b); (Get-Item 'payload.txt').LastWriteTimeUtc = [DateTime]::new(2001,2,3,4,5,6,'Utc')" >nul 2>&1
set "BUCKET=rctest%RANDOM%%RANDOM%"

echo Running rclone tests against %ENDPOINT%  (region %REGION%)
echo rclone: !PX_DESC!
echo Test bucket: %BUCKET%
echo.

!RC! mkdir PX:%BUCKET% >nul 2>&1
call "%PXLIB%" :ok "mkdir (CreateBucket)" !errorlevel!
!RC! lsd PX: > lsd.txt 2>nul
set "HAYFILE=lsd.txt"
set "EXP=%BUCKET%"
call "%PXLIB%" :has "lsd lists the bucket"
!RC! copyto payload.txt PX:%BUCKET%/payload.txt >nul 2>&1
call "%PXLIB%" :ok "copyto (PutObject)" !errorlevel!
set "C=!RC! cat PX:%BUCKET%/payload.txt 2>nul"
call "%PXLIB%" :cap
set "EXP=hello pepperx over rclone"
call "%PXLIB%" :eq "cat (GetObject)"
!RC! copy tree PX:%BUCKET%/tree >nul 2>&1
call "%PXLIB%" :ok "copy a directory" !errorlevel!
!RC! lsf -R --files-only PX:%BUCKET%/tree 2>nul | sort > lsf.txt
set "C=type lsf.txt"
call "%PXLIB%" :cap
set "EXP=a/b/three.txt a/two.txt one.txt"
call "%PXLIB%" :eq "lsf -R lists every key"
!RC! check tree PX:%BUCKET%/tree >nul 2>&1
call "%PXLIB%" :ok "check (sizes and MD5 match)" !errorlevel!
!RC! sync PX:%BUCKET%/tree back >nul 2>&1
call "%PXLIB%" :ok "sync back down" !errorlevel!
set "SAME=0"
fc /b tree\one.txt back\one.txt >nul 2>&1 || set "SAME=1"
fc /b tree\a\two.txt back\a\two.txt >nul 2>&1 || set "SAME=1"
fc /b tree\a\b\three.txt back\a\b\three.txt >nul 2>&1 || set "SAME=1"
call "%PXLIB%" :ok "sync back is identical" !SAME!
!RC! copy --checksum --dry-run tree PX:%BUCKET%/tree > rcout.txt 2>&1
set "HAYFILE=rcout.txt"
set "EXP=Skipped copy"
call "%PXLIB%" :hasnt "a second copy --checksum up would transfer nothing (S12)"
!RC! sync --checksum --dry-run PX:%BUCKET%/tree back > rcout.txt 2>&1
call "%PXLIB%" :hasnt "a second sync --checksum down would transfer nothing (S12)"
> tree\one.txt echo changed
!RC! copy --checksum --dry-run tree PX:%BUCKET%/tree > rcout.txt 2>&1
call "%PXLIB%" :has "a changed file would be copied by copy --checksum"
!RC! copyto big.bin PX:%BUCKET%/big.bin >nul 2>&1
call "%PXLIB%" :ok "copyto 20 MiB (multipart)" !errorlevel!
!RC! copyto PX:%BUCKET%/big.bin big.out >nul 2>&1
call "%PXLIB%" :ok "copyto 20 MiB down" !errorlevel!
fc /b big.bin big.out >nul 2>&1
call "%PXLIB%" :ok "20 MiB round trip byte-identical" !errorlevel!
!RC! copyto PX:%BUCKET%/payload.txt PX:%BUCKET%/copy.txt >nul 2>&1
call "%PXLIB%" :ok "server-side copy (CopyObject)" !errorlevel!

:: rclone keeps a file's mtime in x-amz-meta-mtime, which the node stores and returns (S08).
!RC! lsjson PX:%BUCKET%/payload.txt > lsjson.txt 2>nul
set "HAYFILE=lsjson.txt"
set "EXP=2001-02-03T04:05:06"
call "%PXLIB%" :has "mtime is kept (S08)"

:: --- S26: the conformance features ---------------------------------------------
call "%PXLIB%" :md5 payload.txt PAYLOAD_MD5
> other.txt echo replacement
!RC! copyto --metadata --metadata-set color=blue --metadata-set content-disposition=inline payload.txt PX:%BUCKET%/meta.txt >nul 2>&1
call "%PXLIB%" :ok "copyto --metadata-set (x-amz-meta-color, Content-Disposition)" !errorlevel!
!RC! lsjson --metadata PX:%BUCKET%/meta.txt > meta.txt 2>nul
set "HAYFILE=meta.txt"
set "EXP=blue"
call "%PXLIB%" :has "lsjson --metadata returns the user metadata (S08)"
set "EXP=inline"
call "%PXLIB%" :has "lsjson --metadata returns Content-Disposition (S08)"
!RC! cat --header-download "If-None-Match: \"!PAYLOAD_MD5!\"" PX:%BUCKET%/payload.txt > cond.txt 2>&1
set "HAYFILE=cond.txt"
set "EXP=StatusCode: 304"
call "%PXLIB%" :has "cat with a matching If-None-Match is 304 (S12)"
!RC! cat --header-download "If-Match: \"00000000000000000000000000000000\"" PX:%BUCKET%/payload.txt > cond.txt 2>&1
set "EXP=PreconditionFailed"
call "%PXLIB%" :has "cat with a stale If-Match is 412 PreconditionFailed (S12)"
set "C=!RC! cat --header-download "If-Match: \"!PAYLOAD_MD5!\"" PX:%BUCKET%/payload.txt 2>nul"
call "%PXLIB%" :cap
set "EXP=hello pepperx over rclone"
call "%PXLIB%" :eq "cat with a matching If-Match returns the object (S12)"
rem --no-check-dest makes rclone upload without comparing first, so the header decides.
!RC! copyto --no-check-dest --header-upload "If-None-Match: *" other.txt PX:%BUCKET%/payload.txt > cond.txt 2>&1
set "EXP=PreconditionFailed"
call "%PXLIB%" :has "copyto with If-None-Match: * on an existing key is 412 (S13)"
set "C=!RC! cat PX:%BUCKET%/payload.txt 2>nul"
call "%PXLIB%" :cap
set "EXP=hello pepperx over rclone"
call "%PXLIB%" :eq "the refused upload changed nothing (S13)"
!RC! copyto --no-check-dest --header-upload "If-None-Match: *" other.txt PX:%BUCKET%/cas.txt >nul 2>&1
call "%PXLIB%" :ok "copyto with If-None-Match: * on a new key (S13)" !errorlevel!
!RC! copyto --no-check-dest --header-upload "If-Match: \"!PAYLOAD_MD5!\"" payload.txt PX:%BUCKET%/cas.txt > cond.txt 2>&1
set "EXP=PreconditionFailed"
call "%PXLIB%" :has "copyto with a stale If-Match is 412 (S13)"
set "OUT="
for /f "tokens=1" %%h in ('!RC! md5sum PX:%BUCKET%/payload.txt 2^>nul') do set "OUT=%%h"
set "EXP=!PAYLOAD_MD5!"
call "%PXLIB%" :eq "md5sum reports the stored MD5 (S09)"
!RC! check --download back PX:%BUCKET%/tree >nul 2>&1
call "%PXLIB%" :ok "check --download (every byte read back and compared)" !errorlevel!
> delete.txt echo cas.txt
!RC! delete -v --no-traverse --files-from delete.txt --s3-no-head-object PX:%BUCKET% > del.txt 2>&1
set "HAYFILE=del.txt"
set "EXP=cas.txt: Deleted"
call "%PXLIB%" :has "delete --no-traverse sends DeleteObject (S03)"
!RC! delete -v --no-traverse --files-from delete.txt --s3-no-head-object PX:%BUCKET% > del.txt 2>&1
call "%PXLIB%" :has "DeleteObject of the same, now missing, key succeeds again (S03)"
!RC! deletefile PX:%BUCKET%/meta.txt >nul 2>&1

if not defined PX_BUCKET_FIXTURE goto :nobucketfixture
!RC! lsd PX: > fixture.txt 2>nul
call "%PXLIB%" :fixtureeq "lsd lists all %PX_BUCKET_FIXTURE_COUNT% fixture buckets (S04)" fixture.txt
:nobucketfixture
if not defined PX_LARGE_OBJECT goto :nolargeobject
call "%PXLIB%" :largegib LARGEGIB
!RC! cat PX:%PX_LARGE_OBJECT% > large.out 2>nul
call "%PXLIB%" :largeeq "cat streams the !LARGEGIB! GiB fixture in one GetObject, SHA-256 intact (S02)" large.out
:nolargeobject

:: --- PepperX.Warden: wrong secret, another tenant -----------------------------
if not defined OTHERKEY goto :nowarden
!RC! lsf BAD:%BUCKET% >nul 2>&1
if errorlevel 1 ( call "%PXLIB%" :pass "Wrong secret refused" ) else ( call "%PXLIB%" :fail "Wrong secret refused" "the listing succeeded" )
!RC! cat OTHER:%BUCKET%/payload.txt >nul 2>&1
if errorlevel 1 ( call "%PXLIB%" :pass "Another tenant cannot read the bucket" ) else ( call "%PXLIB%" :fail "Another tenant cannot read the bucket" "the read succeeded" )
!RC! lsd OTHER: > otherlsd.txt 2>nul
set "HAYFILE=otherlsd.txt"
set "EXP=%BUCKET%"
call "%PXLIB%" :hasnt "Another tenant does not list the bucket"
:nowarden

!RC! deletefile PX:%BUCKET%/copy.txt >nul 2>&1
call "%PXLIB%" :ok "deletefile (DeleteObject)" !errorlevel!
rem deletefile of a missing file fails in rclone itself (it looks the file up first), so the repeat is "delete".
!RC! delete PX:%BUCKET%/copy.txt >nul 2>&1
call "%PXLIB%" :ok "delete of the deleted file succeeds (S03)" !errorlevel!
!RC! purge PX:%BUCKET% >nul 2>&1
call "%PXLIB%" :ok "purge (empty and delete the bucket)" !errorlevel!
!RC! lsd PX: > lsd2.txt 2>nul
set "HAYFILE=lsd2.txt"
set "EXP=%BUCKET%"
call "%PXLIB%" :hasnt "the bucket is gone"

call "%PXLIB%" :summary
exit /b !errorlevel!

:remote
:: %1 = remote name, %2 = access key, %3 = secret key
set "RCLONE_CONFIG_%~1_TYPE=s3"
set "RCLONE_CONFIG_%~1_PROVIDER=Other"
set "RCLONE_CONFIG_%~1_ENDPOINT=!EP!"
set "RCLONE_CONFIG_%~1_REGION=%REGION%"
set "RCLONE_CONFIG_%~1_FORCE_PATH_STYLE=true"
set "RCLONE_CONFIG_%~1_ACCESS_KEY_ID=%~2"
set "RCLONE_CONFIG_%~1_SECRET_ACCESS_KEY=%~3"
exit /b 0

:usage
echo Usage: RcloneClientTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY] [--region REGION]
echo                             [--other-access-key KEY --other-secret-key KEY]
echo                             [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
echo                             [--bucket-fixture PREFIX --bucket-fixture-count N]
echo   --endpoint URL    S3 endpoint   ^(default http://127.0.0.1:8001^)
echo   --access-key KEY  S3 access key ^(default PEPPERX_S3_ACCESS_KEY or pepperx^)
echo   --secret-key KEY  S3 secret key ^(default PEPPERX_S3_SECRET_KEY or pepperx^)
echo   --region REGION   S3 region     ^(default us-west-1^)
exit /b 2
