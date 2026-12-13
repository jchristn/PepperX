@echo off
::============================================================================
:: clients-lib.bat - shared helpers for the real-client test scripts (D42).
:: Called, not run:  call "%~dp0clients-lib.bat" :label [args]
:: It never calls setlocal, so what it sets is visible to the caller. Callers
:: run with "setlocal enabledelayedexpansion" and pushd into %PX_WORK%.
::
:: Tool resolution (:resolve TOOL), in order:
::   1. PEPPERX_CLIENT_<TOOL>=<path>|docker|off
::   2. the tool on the PATH
::   3. its pinned Docker image from tests\clients.env, when docker answers
::   4. unavailable: PX_REASON names the tool
:: TOOL is one of AWS, MC, REDIS_CLI, REDIS_BENCHMARK, CURL, JQ, WEBSOCAT, RCLONE,
:: S3CMD.
:: Sets PX_MODE_<TOOL> (local, docker, off) and PX_CMD_<TOOL>, the command to
:: run it. A Docker run mounts %PX_WORK% at /work and runs there, so file
:: arguments are relative paths; a server on 127.0.0.1 or localhost is reached
:: as host.docker.internal (:host). Secrets travel only in the environment:
:: list variable names in PX_DOCKER_ENV (space separated) before :resolve and
:: docker copies their values (docker run -e NAME).
::
:: Result helpers compare the variable OUT with the variable EXP, so values
:: holding quotes never pass through an argument:
::   set "EXP=..." ^& call "%PXLIB%" :eq "step name"
::============================================================================
set "PXLIB_FN=%~1"
shift /1
goto %PXLIB_FN%

:loadenv
for /f "usebackq eol=# tokens=1,* delims==" %%a in ("%~dp0clients.env") do set "PXENV_%%a=%%b"
exit /b 0

:resolve
:: %1 = TOOL
set "PXT=%~1"
set "PXT_BIN="
set "PXT_IMAGE="
set "PXT_PREFIX="
if /i "%PXT%"=="AWS"             ( set "PXT_BIN=aws"             & set "PXT_IMAGE=%PXENV_AWS_IMAGE%" )
if /i "%PXT%"=="MC"              ( set "PXT_BIN=mc"              & set "PXT_IMAGE=%PXENV_MC_IMAGE%" )
if /i "%PXT%"=="REDIS_CLI"       ( set "PXT_BIN=redis-cli"       & set "PXT_IMAGE=%PXENV_REDIS_IMAGE%" & set "PXT_PREFIX=redis-cli" )
if /i "%PXT%"=="REDIS_BENCHMARK" ( set "PXT_BIN=redis-benchmark" & set "PXT_IMAGE=%PXENV_REDIS_IMAGE%" & set "PXT_PREFIX=redis-benchmark" )
if /i "%PXT%"=="CURL"            ( set "PXT_BIN=curl"            & set "PXT_IMAGE=%PXENV_CURL_IMAGE%" )
if /i "%PXT%"=="JQ"              ( set "PXT_BIN=jq"              & set "PXT_IMAGE=%PXENV_JQ_IMAGE%" )
if /i "%PXT%"=="WEBSOCAT"        ( set "PXT_BIN=websocat"        & set "PXT_IMAGE=%PXENV_WEBSOCAT_IMAGE%" )
if /i "%PXT%"=="RCLONE"          ( set "PXT_BIN=rclone"          & set "PXT_IMAGE=%PXENV_RCLONE_IMAGE%" )
if /i "%PXT%"=="S3CMD"           ( set "PXT_BIN=s3cmd"           & set "PXT_IMAGE=%PXENV_S3CMD_IMAGE%" )
if not defined PXT_BIN ( echo clients-lib: unknown tool %PXT% & exit /b 2 )
set "PX_MODE_%PXT%=off"
set "PX_CMD_%PXT%="
set "PX_REASON="
call set "PXT_OV=%%PEPPERX_CLIENT_%PXT%%%"
if /i "%PXT_OV%"=="off" (
    set "PX_REASON=%PXT_BIN% disabled by PEPPERX_CLIENT_%PXT%=off"
    exit /b 1
)
if /i "%PXT_OV%"=="docker" goto resolve_docker
if not "%PXT_OV%"=="" (
    if exist "%PXT_OV%" (
        set "PX_MODE_%PXT%=local"
        set "PX_CMD_%PXT%="%PXT_OV%""
        exit /b 0
    )
    set "PX_REASON=%PXT_BIN%: PEPPERX_CLIENT_%PXT%=%PXT_OV% is not an executable"
    exit /b 1
)
where %PXT_BIN% >nul 2>nul
if not errorlevel 1 (
    set "PX_MODE_%PXT%=local"
    set "PX_CMD_%PXT%=%PXT_BIN%"
    exit /b 0
)
:resolve_docker
call :dockerok
if errorlevel 1 (
    set "PX_REASON=%PXT_BIN% not found on the PATH and docker is not available for %PXT_IMAGE%"
    exit /b 1
)
set "PXT_ENV="
for %%e in (%PX_DOCKER_ENV%) do call set "PXT_ENV=%%PXT_ENV%% -e %%e"
set "PX_MODE_%PXT%=docker"
set "PX_CMD_%PXT%=docker run --rm -i --add-host host.docker.internal:host-gateway -v "%PX_WORK%:/work" -w /work%PXT_ENV% %PXT_IMAGE% %PXT_PREFIX%"
exit /b 0

:dockerok
if defined PX_DOCKER_AVAILABLE goto dockerok_done
set "PX_DOCKER_AVAILABLE=0"
where docker >nul 2>nul
if errorlevel 1 goto dockerok_done
docker version --format "{{.Server.Version}}" >nul 2>nul
if not errorlevel 1 set "PX_DOCKER_AVAILABLE=1"
:dockerok_done
if "%PX_DOCKER_AVAILABLE%"=="1" exit /b 0
exit /b 1

:require
:: %1 = TOOL. Resolves it, or prints the reason, removes %PX_WORK%, and
:: returns 3; the caller then runs "exit /b 3":
::   call "%PXLIB%" :require AWS || exit /b 3
call :resolve %1
if not errorlevel 1 exit /b 0
echo SKIP: !PX_REASON! 1>&2
if defined PX_WORK (
    popd 2>nul
    rd /s /q "%PX_WORK%" 2>nul
)
exit /b 3

:describe
:: %1 = TOOL. Sets PX_DESC.
call set "PX_DESC=%%PX_CMD_%~1%%"
call set "PXT_M=%%PX_MODE_%~1%%"
if "%PXT_M%"=="docker" set "PX_DESC=docker image (see clients.env)"
exit /b 0

:host
:: %1 = TOOL, %2 = host. Sets PX_HOST.
set "PX_HOST=%~2"
call set "PXT_M=%%PX_MODE_%~1%%"
if not "%PXT_M%"=="docker" exit /b 0
if /i "%~2"=="127.0.0.1" set "PX_HOST=host.docker.internal"
if /i "%~2"=="localhost" set "PX_HOST=host.docker.internal"
exit /b 0

:url
:: %1 = TOOL, %2 = URL. Sets PX_URL with the host rewritten for the tool.
set "PX_URL=%~2"
call set "PXT_M=%%PX_MODE_%~1%%"
if not "%PXT_M%"=="docker" exit /b 0
set "PX_URL=!PX_URL:://127.0.0.1=://host.docker.internal!"
set "PX_URL=!PX_URL:://localhost=://host.docker.internal!"
exit /b 0

:work
:: Create %PX_WORK% and pushd into it.
set "PX_WORK=%TEMP%\pxclients_%RANDOM%%RANDOM%"
mkdir "%PX_WORK%" 2>nul
pushd "%PX_WORK%"
set /a PX_PASS=0
set /a PX_FAIL=0
type nul > "%PX_WORK%\fails.txt"
exit /b 0

:cap
:: Runs the command line in variable C (from %PX_WORK%) and sets OUT to its
:: output lines joined by single spaces. Empty lines are dropped.
set "OUT="
for /f "usebackq delims=" %%a in (`!C!`) do (
    if defined OUT (set "OUT=!OUT! %%a") else (set "OUT=%%a")
)
exit /b 0

:md5
:: %1 = file, %2 = variable to set to its lowercase MD5 hex.
set "%~2="
for /f "usebackq delims=" %%h in (`powershell -NoProfile -Command "(Get-FileHash -Algorithm MD5 -LiteralPath '%~1').Hash.ToLower()"`) do set "%~2=%%h"
exit /b 0

:size
:: %1 = file, %2 = variable to set to its size in bytes.
set "%~2=%~z1"
exit /b 0

:sha256
:: %1 = file, %2 = variable to set to its lowercase SHA-256 hex.
set "%~2="
for /f "usebackq delims=" %%h in (`powershell -NoProfile -Command "(Get-FileHash -Algorithm SHA256 -LiteralPath '%~1').Hash.ToLower()"`) do set "%~2=%%h"
exit /b 0

:: --- shared fixtures (S3_IMPROVEMENTS_PLAN.md S26) ---------------------------
:: tests\s3-conformance\s3_conformance_matrix.py passes --large-object BUCKET/KEY,
:: --large-size, --large-sha256, --bucket-fixture PREFIX, and
:: --bucket-fixture-count to the S3 scripts, which keep them in PX_LARGE_OBJECT,
:: PX_LARGE_SIZE, PX_LARGE_SHA256, PX_BUCKET_FIXTURE, and PX_BUCKET_FIXTURE_COUNT.

:largegib
:: %1 = variable to set to the large object's size in GiB, one decimal.
set "%~1="
for /f "usebackq delims=" %%g in (`powershell -NoProfile -Command "[string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0:0.0}', %PX_LARGE_SIZE% / 1073741824)"`) do set "%~1=%%g"
exit /b 0

:largeeq
:: %1 = name, %2 = the downloaded file. Passes when its SHA-256 is PX_LARGE_SHA256.
call :sha256 "%~2" PXL_SHA
set "OUT=!PXL_SHA!"
set "EXP=%PX_LARGE_SHA256%"
call :eq "%~1"
del /q "%~2" 2>nul
exit /b 0

:fixtureeq
:: %1 = name, %2 = a file listing bucket names (any layout: every whitespace
:: separated token counts, an s3:// prefix and a trailing / are dropped). Passes
:: when the names with the PX_BUCKET_FIXTURE prefix are exactly the fixture's.
powershell -NoProfile -Command "$p='%PX_BUCKET_FIXTURE%'; $n=%PX_BUCKET_FIXTURE_COUNT%; $got=@(Get-Content -LiteralPath '%~2' | ForEach-Object { $_ -split '\s+' } | ForEach-Object { $_ -replace '^s3://','' -replace '/$','' } | Where-Object { $_.StartsWith($p) } | Sort-Object); $exp=@(0..($n-1) | ForEach-Object { $p + $_.ToString('0000') }); if (($got -join ',') -ceq ($exp -join ',')) { exit 0 } else { exit 1 }" >nul 2>&1
if errorlevel 1 ( call :fail "%~1" "expected %PX_BUCKET_FIXTURE_COUNT% buckets named %PX_BUCKET_FIXTURE%NNNN" ) else ( call :pass "%~1" )
exit /b 0

:pass
set /a PX_PASS+=1
echo [PASS] %~1
exit /b 0

:fail
:: %1 = name, %2 = detail
set /a PX_FAIL+=1
echo [FAIL] %~1
echo        %~2
>> "%PX_WORK%\fails.txt" echo   - %~1 [%~2]
exit /b 0

:ok
:: %1 = name, %2 = exit code (0 passes)
if "%~2"=="0" ( call :pass "%~1" ) else ( call :fail "%~1" "exit code %~2" )
exit /b 0

:eq
:: %1 = name. Passes when OUT equals EXP.
if "!OUT!"=="!EXP!" ( call :pass "%~1" & exit /b 0 )
set /a PX_FAIL+=1
echo [FAIL] %~1
echo        expected '!EXP!', got '!OUT!'
>> "%PX_WORK%\fails.txt" echo   - %~1 [expected '!EXP!', got '!OUT!']
exit /b 0

:has
:: %1 = name. Passes when the file named in variable HAYFILE contains EXP.
findstr /L /C:"!EXP!" "!HAYFILE!" >nul 2>nul
if errorlevel 1 ( call :fail "%~1" "missing '!EXP!'" ) else ( call :pass "%~1" )
exit /b 0

:hasnt
:: %1 = name. Passes when the file named in variable HAYFILE does not contain EXP.
findstr /L /C:"!EXP!" "!HAYFILE!" >nul 2>nul
if errorlevel 1 ( call :pass "%~1" ) else ( call :fail "%~1" "unexpected '!EXP!'" )
exit /b 0

:summary
:: Prints the summary, leaves %PX_WORK%, removes it, and sets errorlevel 0 or 1.
echo.
echo ============================================================
echo   Passed: !PX_PASS!    Failed: !PX_FAIL!
if !PX_FAIL! GTR 0 (
    echo   Failed tests:
    type "%PX_WORK%\fails.txt"
)
echo ============================================================
popd
rd /s /q "%PX_WORK%" 2>nul
if !PX_FAIL! GTR 0 exit /b 1
exit /b 0
