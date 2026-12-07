@echo off
setlocal enabledelayedexpansion
::============================================================================
:: MinioClientTest.bat - exercises the PepperX S3 surface via the MinIO client (mc).
:: Matches MinioClientTest.sh step for step.
::
:: Usage:
::   MinioClientTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY]
::
:: Arguments (all optional):
::   --endpoint URL    S3 endpoint.        Default: http://localhost:8001
::   --access-key KEY  S3 access key.      Default: %PEPPERX_S3_ACCESS_KEY% or pepperx
::   --secret-key KEY  S3 secret key.      Default: %PEPPERX_S3_SECRET_KEY%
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

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--endpoint"   ( set "ENDPOINT=%~2"  & shift & shift & goto parse )
if /i "%~1"=="--access-key" ( set "ACCESSKEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--secret-key" ( set "SECRETKEY=%~2" & shift & shift & goto parse )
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
set "PX_DOCKER_ENV=MC_HOST_%ALIAS%"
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

call "%PXLIB%" :summary
exit /b !errorlevel!

:usage
echo Usage: MinioClientTest.bat [--endpoint URL] [--access-key KEY] [--secret-key KEY]
echo   --endpoint URL    S3 endpoint   ^(default http://localhost:8001^)
echo   --access-key KEY  S3 access key ^(default PEPPERX_S3_ACCESS_KEY or pepperx^)
echo   --secret-key KEY  S3 secret key, at least 8 characters ^(default PEPPERX_S3_SECRET_KEY^)
exit /b 2
