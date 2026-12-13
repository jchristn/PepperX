@echo off
setlocal enabledelayedexpansion
::============================================================================
:: MinioClientTest.bat - exercises the PepperX S3 surface via the MinIO client (mc).
:: Matches MinioClientTest.sh step for step.
::
:: Usage:
::   MinioClientTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY]
::                       [--other-access-key KEY --other-secret-key KEY]
::                       [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
::                       [--bucket-fixture PREFIX --bucket-fixture-count N]
::
:: Arguments (all optional):
::   --endpoint URL    S3 endpoint.        Default: http://localhost:8001
::   --access-key KEY  S3 access key.      Default: %PEPPERX_S3_ACCESS_KEY% or pepperx
::   --secret-key KEY  S3 secret key.      Default: %PEPPERX_S3_SECRET_KEY%
::   --other-access-key, --other-secret-key
::                     Through PepperX.Warden: another tenant's credential. Adds
::                     the Warden checks: a wrong secret and the other tenant's
::                     credential are refused, and the other tenant does not
::                     list the bucket.
::   --large-object, --large-size, --large-sha256
::                     A fixture object (S26): mc cat reads it with one
::                     GetObject (into the work directory) and its SHA-256
::                     must match.
::   --bucket-fixture, --bucket-fixture-count
::                     Fixture buckets (S26): mc ls lists every one of them.
::
:: S26 steps as in MinioClientTest.sh: user metadata (--attr), conditional GET
:: and PUT (-H), the stored checksum from stat, and mc cp --checksum (its
:: trailer lines end in LF, which the node accepts; see the S26 and L4 Logs).
::
:: mc refuses a secret key shorter than 8 characters, and the node's default
:: (pepperx) is 7, so give the node a longer S3.StaticSecretKey and pass it here.
:: The keys reach mc through MC_HOST_<alias> in the environment, never on a
:: command line. mc comes from PEPPERX_CLIENT_MC, the PATH, or the image pinned
:: in tests\clients.env; jq likewise (PEPPERX_CLIENT_JQ). Exits 0 when every step
:: passes, 1 on a mismatch, 2 on bad arguments, and 3 when mc or jq is
:: unavailable.
::============================================================================

set "PXLIB=%~dp0clients-lib.bat"
set "ENDPOINT=http://localhost:8001"
set "ACCESSKEY=pepperx"
set "SECRETKEY="
if defined PEPPERX_S3_ACCESS_KEY set "ACCESSKEY=%PEPPERX_S3_ACCESS_KEY%"
if defined PEPPERX_S3_SECRET_KEY set "SECRETKEY=%PEPPERX_S3_SECRET_KEY%"
set "OTHERKEY="
set "OTHERSECRET="
set "PX_LARGE_OBJECT="
set "PX_BUCKET_FIXTURE="

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--endpoint"   ( set "ENDPOINT=%~2"  & shift & shift & goto parse )
if /i "%~1"=="--access-key" ( set "ACCESSKEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--secret-key" ( set "SECRETKEY=%~2" & shift & shift & goto parse )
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
if "!SECRETKEY:~7,1!"=="" (
    echo mc needs a secret key of at least 8 characters: pass --secret-key ^(or PEPPERX_S3_SECRET_KEY^) matching the node's S3.StaticSecretKey.
    exit /b 2
)

set "ALIAS=pxtest%RANDOM%%RANDOM%"
set "PX_DOCKER_ENV=MC_HOST_%ALIAS% MC_HOST_%ALIAS%other MC_HOST_%ALIAS%bad"
call "%PXLIB%" :loadenv
call "%PXLIB%" :work
call "%PXLIB%" :require MC || exit /b 3
call "%PXLIB%" :require JQ || exit /b 3
call "%PXLIB%" :url MC "%ENDPOINT%"
set "EP=!PX_URL!"
for /f "tokens=1,* delims=:" %%a in ("!EP!") do (
    set "SCHEME=%%a"
    set "REST=%%b"
)
set "REST=!REST:~2!"
set "MC_HOST_%ALIAS%=!SCHEME!://!ACCESSKEY!:!SECRETKEY!@!REST!"
if defined OTHERKEY (
    set "MC_HOST_%ALIAS%other=!SCHEME!://!OTHERKEY!:!OTHERSECRET!@!REST!"
    set "MC_HOST_%ALIAS%bad=!SCHEME!://!ACCESSKEY!:!SECRETKEY!x@!REST!"
)
set "MC=!PX_CMD_MC! --no-color"
set "JQ=!PX_CMD_JQ! -r"

> payload.txt echo hello pepperx over mc
call "%PXLIB%" :md5 payload.txt PAYLOAD_MD5
call "%PXLIB%" :size payload.txt PAYLOAD_LEN
mkdir tree\a\b back 2>nul
<nul set /p "=one" > tree\one.txt
<nul set /p "=two" > tree\a\two.txt
<nul set /p "=three" > tree\a\b\three.txt

set "BUCKET=mctest%RANDOM%%RANDOM%"
set "B=%ALIAS%/%BUCKET%"

call "%PXLIB%" :describe MC
set "DMC=!PX_DESC!"
call "%PXLIB%" :describe JQ
echo Running MinIO client (mc) tests against %ENDPOINT%
echo mc: !DMC!    jq: !PX_DESC!
echo Test bucket: %BUCKET%
echo.

!MC! mb %B% >nul 2>&1
call "%PXLIB%" :ok "mb (make bucket)" !errorlevel!
> f.jq echo select(.key == $b) ^| .key
set "C=!MC! ls --json %ALIAS% 2>nul | !JQ! --arg b %BUCKET%/ -f f.jq"
call "%PXLIB%" :cap
set "EXP=%BUCKET%/"
call "%PXLIB%" :eq "ls (list buckets) shows the bucket"

!MC! cp payload.txt %B%/hello.txt >nul 2>&1
call "%PXLIB%" :ok "cp (put object)" !errorlevel!
> f.jq echo "\(.size) \(.etag)"
set "C=!MC! stat --json %B%/hello.txt 2>nul | !JQ! -f f.jq"
call "%PXLIB%" :cap
set "EXP=!PAYLOAD_LEN! !PAYLOAD_MD5!"
call "%PXLIB%" :eq "stat (size and ETag)"
> f2.jq echo .metadata["X-Amz-Meta-Pepperx-Value-Type"]
set "C=!MC! stat --json %B%/hello.txt 2>nul | !JQ! -f f2.jq"
call "%PXLIB%" :cap
set "EXP=String"
call "%PXLIB%" :eq "stat (value type metadata)"

!MC! cp %B%/hello.txt download.txt >nul 2>&1
call "%PXLIB%" :ok "cp (get object)" !errorlevel!
fc /b payload.txt download.txt >nul 2>&1
call "%PXLIB%" :ok "cp (get) byte-identical" !errorlevel!

set "C=!MC! cat %B%/hello.txt 2>&1"
call "%PXLIB%" :cap
set "EXP=hello pepperx over mc"
call "%PXLIB%" :eq "cat (read object)"

!MC! cp %B%/hello.txt %B%/copy.txt >nul 2>&1
call "%PXLIB%" :ok "cp (server-side copy)" !errorlevel!
set "C=!MC! stat --json %B%/copy.txt 2>nul | !JQ! -f f.jq"
call "%PXLIB%" :cap
set "EXP=!PAYLOAD_LEN! !PAYLOAD_MD5!"
call "%PXLIB%" :eq "stat (copy has the same size and ETag)"
!MC! rm %B%/copy.txt >nul 2>&1
call "%PXLIB%" :ok "rm (copied object)" !errorlevel!

!MC! mirror tree %B%/tree >nul 2>&1
call "%PXLIB%" :ok "mirror (local to bucket)" !errorlevel!
> f3.jq echo "\(.key):\(.size)"
set "C=!MC! ls --recursive --json %B% 2>nul | !JQ! -f f3.jq"
call "%PXLIB%" :cap
set "EXP=hello.txt:!PAYLOAD_LEN! tree/a/b/three.txt:5 tree/a/two.txt:3 tree/one.txt:3"
call "%PXLIB%" :eq "ls --recursive (keys and sizes)"
!MC! cp --recursive %B%/tree/ back/ >nul 2>&1
call "%PXLIB%" :ok "cp --recursive (bucket to local)" !errorlevel!
set "RT=0"
fc /b tree\one.txt back\one.txt >nul 2>&1 || set "RT=1"
fc /b tree\a\two.txt back\a\two.txt >nul 2>&1 || set "RT=1"
fc /b tree\a\b\three.txt back\a\b\three.txt >nul 2>&1 || set "RT=1"
call "%PXLIB%" :ok "round-trip identical" !RT!

:: --- multipart (mc cp splits a large object into parts) --------------------
fsutil file createnew big.bin 41943040 >nul 2>&1
!MC! cp big.bin %B%/big.bin >nul 2>&1
call "%PXLIB%" :ok "cp (multipart put, 40 MiB)" !errorlevel!
> f4.jq echo .etag
set "C=!MC! stat --json %B%/big.bin 2>nul | !JQ! -f f4.jq"
call "%PXLIB%" :cap
set "OUT=!OUT:~32,1!"
set "EXP=-"
call "%PXLIB%" :eq "stat (multipart ETag has the -N suffix)"
!MC! cp %B%/big.bin big.out >nul 2>&1
call "%PXLIB%" :ok "cp (multipart get)" !errorlevel!
fc /b big.bin big.out >nul 2>&1
call "%PXLIB%" :ok "multipart round-trip byte-identical" !errorlevel!
!MC! rm %B%/big.bin >nul 2>&1
call "%PXLIB%" :ok "rm (multipart result)" !errorlevel!

:: --- tags -------------------------------------------------------------------
!MC! tag set %B% "team=platform" >nul 2>&1
call "%PXLIB%" :ok "tag set (bucket)" !errorlevel!
> f5.jq echo .tagset.team
set "C=!MC! tag list --json %B% 2>nul | !JQ! -f f5.jq"
call "%PXLIB%" :cap
set "EXP=platform"
call "%PXLIB%" :eq "tag list (bucket)"
!MC! tag remove %B% >nul 2>&1
call "%PXLIB%" :ok "tag remove (bucket)" !errorlevel!
!MC! tag set %B%/hello.txt "env=prod" >nul 2>&1
call "%PXLIB%" :ok "tag set (object)" !errorlevel!
> f6.jq echo .tagset.env
set "C=!MC! tag list --json %B%/hello.txt 2>nul | !JQ! -f f6.jq"
call "%PXLIB%" :cap
set "EXP=prod"
call "%PXLIB%" :eq "tag list (object)"
!MC! tag remove %B%/hello.txt >nul 2>&1
call "%PXLIB%" :ok "tag remove (object)" !errorlevel!

:: --- S26: the conformance features ---------------------------------------------
> other.txt echo replacement
!MC! cp --attr "color=blue;Content-Disposition=inline" payload.txt %B%/meta.txt >nul 2>&1
call "%PXLIB%" :ok "cp --attr (x-amz-meta-color, Content-Disposition)" !errorlevel!
> f9.jq echo "\(.metadata["X-Amz-Meta-Color"]) \(.metadata["Content-Disposition"])"
set "C=!MC! stat --json %B%/meta.txt 2>nul | !JQ! -f f9.jq"
call "%PXLIB%" :cap
set "EXP=blue inline"
call "%PXLIB%" :eq "stat returns the user metadata and Content-Disposition (S08)"
> f10.jq echo .checksum.CRC64NVME // empty
set "C=!MC! stat --json %B%/meta.txt 2>nul | !JQ! -f f10.jq"
call "%PXLIB%" :cap
if defined OUT ( call "%PXLIB%" :pass "stat returns the stored CRC64NVME (D6, S10)" ) else ( call "%PXLIB%" :fail "stat returns the stored CRC64NVME (D6, S10)" "no checksum" )
!MC! cat -H "If-None-Match: \"!PAYLOAD_MD5!\"" %B%/meta.txt > cond.txt 2>&1
set "HAYFILE=cond.txt"
set "EXP=304 Not Modified"
call "%PXLIB%" :has "cat with a matching If-None-Match is 304 (S12)"
!MC! cat -H "If-Match: \"00000000000000000000000000000000\"" %B%/meta.txt > cond.txt 2>&1
set "EXP=pre-conditions you specified did not hold"
call "%PXLIB%" :has "cat with a stale If-Match is refused (412, S12)"
set "C=!MC! cat -H "If-Match: \"!PAYLOAD_MD5!\"" %B%/meta.txt 2>nul"
call "%PXLIB%" :cap
set "EXP=hello pepperx over mc"
call "%PXLIB%" :eq "cat with a matching If-Match returns the object (S12)"
!MC! cp -H "If-None-Match: *" other.txt %B%/meta.txt > cond.txt 2>&1
set "EXP=pre-conditions you specified did not hold"
call "%PXLIB%" :has "cp with If-None-Match: * on an existing key is refused (412, S13)"
set "C=!MC! cat %B%/meta.txt 2>nul"
call "%PXLIB%" :cap
set "EXP=hello pepperx over mc"
call "%PXLIB%" :eq "the refused upload changed nothing (S13)"
!MC! cp -H "If-None-Match: *" other.txt %B%/cas.txt >nul 2>&1
call "%PXLIB%" :ok "cp with If-None-Match: * on a new key (S13)" !errorlevel!
!MC! cp -H "If-Match: \"!PAYLOAD_MD5!\"" payload.txt %B%/cas.txt > cond.txt 2>&1
set "EXP=pre-conditions you specified did not hold"
call "%PXLIB%" :has "cp with a stale If-Match is refused (412, S13)"
rem mc cp --checksum sends trailer lines that end in LF, not CRLF; the node accepts a bare LF on trailer lines.
!MC! cp --checksum CRC32 payload.txt %B%/ck.txt >nul 2>&1
call "%PXLIB%" :ok "cp --checksum CRC32 (LF-terminated trailer)" !errorlevel!
set "C=!MC! cat %B%/ck.txt 2>nul"
call "%PXLIB%" :cap
set "EXP=hello pepperx over mc"
call "%PXLIB%" :eq "cp --checksum CRC32 stored the bytes"
> f11.jq echo .checksum.CRC32 // empty
set "C=!MC! stat --json %B%/ck.txt 2>nul | !JQ! -f f11.jq"
call "%PXLIB%" :cap
if defined OUT ( call "%PXLIB%" :pass "stat returns the CRC32 mc sent in the trailer (S10)" ) else ( call "%PXLIB%" :fail "stat returns the CRC32 mc sent in the trailer (S10)" "no checksum" )
!MC! rm %B%/meta.txt %B%/cas.txt %B%/ck.txt >nul 2>&1
call "%PXLIB%" :ok "rm (S26 objects)" !errorlevel!

if not defined PX_BUCKET_FIXTURE goto :nobucketfixture
> f11.jq echo .key
!MC! ls --json %ALIAS% 2>nul | !JQ! -f f11.jq > fixture.txt 2>nul
call "%PXLIB%" :fixtureeq "ls lists all %PX_BUCKET_FIXTURE_COUNT% fixture buckets (S04)" fixture.txt
:nobucketfixture
if not defined PX_LARGE_OBJECT goto :nolargeobject
call "%PXLIB%" :largegib LARGEGIB
!MC! cat %ALIAS%/%PX_LARGE_OBJECT% > large.out 2>nul
call "%PXLIB%" :largeeq "cat streams the !LARGEGIB! GiB fixture in one GetObject, SHA-256 intact (S02)" large.out
:nolargeobject

:: --- PepperX.Warden: wrong secret, another tenant -----------------------------
if not defined OTHERKEY goto :nowarden
!MC! ls %ALIAS%bad/%BUCKET% >nul 2>&1
if errorlevel 1 ( call "%PXLIB%" :pass "Wrong secret refused" ) else ( call "%PXLIB%" :fail "Wrong secret refused" "the listing succeeded" )
!MC! cat %ALIAS%other/%BUCKET%/hello.txt >nul 2>&1
if errorlevel 1 ( call "%PXLIB%" :pass "Another tenant cannot read the bucket" ) else ( call "%PXLIB%" :fail "Another tenant cannot read the bucket" "the read succeeded" )
!MC! ls --json %ALIAS%other > otherls.txt 2>nul
set "HAYFILE=otherls.txt"
set "EXP=%BUCKET%/"
call "%PXLIB%" :hasnt "Another tenant does not list the bucket"
:nowarden

:: --- cleanup ----------------------------------------------------------------
> f7.jq echo [.[] ^| select(.status == "success")] ^| length
set "C=!MC! rm --recursive --force --json %B% 2>nul | !JQ! -s -f f7.jq"
call "%PXLIB%" :cap
set "EXP=4"
call "%PXLIB%" :eq "rm --recursive removes 4 objects"
> f8.jq echo length
set "C=!MC! ls --recursive --json %B% 2>nul | !JQ! -s -f f8.jq"
call "%PXLIB%" :cap
set "EXP=0"
call "%PXLIB%" :eq "bucket is empty"
!MC! rb %B% >nul 2>&1
call "%PXLIB%" :ok "rb (remove bucket)" !errorlevel!

:: --- versioning -------------------------------------------------------------
set "VB=%ALIAS%/mcver%RANDOM%%RANDOM%"
!MC! mb %VB% >nul 2>&1
call "%PXLIB%" :ok "mb (versioning bucket)" !errorlevel!
!MC! version enable %VB% >nul 2>&1
call "%PXLIB%" :ok "version enable" !errorlevel!
> f9.jq echo .versioning.status
set "C=!MC! version info --json %VB% 2>nul | !JQ! -f f9.jq"
call "%PXLIB%" :cap
set "EXP=Enabled"
call "%PXLIB%" :eq "version info is Enabled"
> v1.txt set /p ="version one" <nul
> v2.txt set /p ="version two" <nul
!MC! cp v1.txt %VB%/doc.txt >nul 2>&1
call "%PXLIB%" :ok "cp (first version)" !errorlevel!
!MC! cp v2.txt %VB%/doc.txt >nul 2>&1
call "%PXLIB%" :ok "cp (second version)" !errorlevel!
> f8.jq echo length
set "C=!MC! ls --versions --json %VB% 2>nul | !JQ! -s -f f8.jq"
call "%PXLIB%" :cap
set "EXP=2"
call "%PXLIB%" :eq "ls --versions lists two versions"
!MC! rm %VB%/doc.txt >nul 2>&1
call "%PXLIB%" :ok "rm (leaves a delete marker)" !errorlevel!
set "C=!MC! ls --json %VB% 2>nul | !JQ! -s -f f8.jq"
call "%PXLIB%" :cap
set "EXP=0"
call "%PXLIB%" :eq "ls leaves the deleted key out"
> f10.jq echo [.[] ^| select(.isDeleteMarker == true)] ^| length
set "C=!MC! ls --versions --json %VB% 2>nul | !JQ! -s -f f10.jq"
call "%PXLIB%" :cap
set "EXP=1"
call "%PXLIB%" :eq "ls --versions shows the delete marker"
!MC! undo %VB%/doc.txt --force >nul 2>&1
call "%PXLIB%" :ok "undo (removes the delete marker)" !errorlevel!
set "C=!MC! cat %VB%/doc.txt 2>&1"
call "%PXLIB%" :cap
set "EXP=version two"
call "%PXLIB%" :eq "undo restores the second version"
!MC! rm --recursive --versions --force %VB% >nul 2>&1
call "%PXLIB%" :ok "rm --versions (every version)" !errorlevel!
!MC! rb %VB% >nul 2>&1
call "%PXLIB%" :ok "rb (versioning bucket)" !errorlevel!

call "%PXLIB%" :summary
exit /b !errorlevel!

:usage
echo Usage: MinioClientTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY]
echo                            [--other-access-key KEY --other-secret-key KEY]
echo                            [--large-object BUCKET/KEY --large-size N --large-sha256 HEX]
echo                            [--bucket-fixture PREFIX --bucket-fixture-count N]
echo   --endpoint URL    S3 endpoint   ^(default http://localhost:8001^)
echo   --access-key KEY  S3 access key ^(default PEPPERX_S3_ACCESS_KEY or pepperx^)
echo   --secret-key KEY  S3 secret key, at least 8 characters ^(default PEPPERX_S3_SECRET_KEY^)
exit /b 2
