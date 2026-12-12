@echo off
setlocal enabledelayedexpansion
::============================================================================
:: clients.bat - runs every real-client test script (D42) against one PepperX
:: node and prints one summary. Matches clients.sh.
::
:: Usage:
::   tests\clients.bat <restBaseUrl> [options]
::
:: Arguments:
::   restBaseUrl            REST endpoint of the node, for example
::                          http://localhost:8000. Durable or Memory mode.
::
:: Options:
::   --resp-port N          RESP port.           Default: 6379
::   --resp-db N            RESP database the redis-cli script flushes. Default: 15
::   --s3-endpoint URL      S3 endpoint.         Default: REST port + 1
::   --ws-endpoint URL      WebSocket endpoint.  Default: REST port + 2
::   --mcp-endpoint URL     MCP endpoint.        Default: REST port + 3, path /mcp
::   --access-key KEY       S3 access key.       Default: %PEPPERX_S3_ACCESS_KEY% or pepperx
::   --secret-key KEY       S3 secret key.       Default: %PEPPERX_S3_SECRET_KEY%
::                          (mc needs at least 8 characters; without one the
::                          MinIO script fails its argument check)
::   --help                 Show this help.
::
:: Scripts: AwsCliTest, MinioClientTest, RcloneClientTest, S3cmdClientTest,
:: RedisClientTest, RestClientTest, McpClientTest, WebsocketClientTest. Each
:: tool comes from PEPPERX_CLIENT_<TOOL>, the PATH, or its pinned image in
:: tests\clients.env; a script whose tool is unavailable is reported as SKIP with
:: the reason. Exits 0 when nothing failed, 1 otherwise, 2 on bad arguments.
::============================================================================

set "HERE=%~dp0"
if "%~1"=="" goto usage
if /i "%~1"=="--help" goto usage
set "BASE_URL=%~1"
shift
if "%BASE_URL:~-1%"=="/" set "BASE_URL=%BASE_URL:~0,-1%"
set "RESP_PORT=6379"
set "RESP_DB=15"
set "S3_URL="
set "WS_URL="
set "MCP_URL="
if not defined PEPPERX_S3_ACCESS_KEY set "PEPPERX_S3_ACCESS_KEY=pepperx"

:parse
if "%~1"=="" goto parsed
if /i "%~1"=="--resp-port"    ( set "RESP_PORT=%~2" & shift & shift & goto parse )
if /i "%~1"=="--resp-db"      ( set "RESP_DB=%~2" & shift & shift & goto parse )
if /i "%~1"=="--s3-endpoint"  ( set "S3_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--ws-endpoint"  ( set "WS_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--mcp-endpoint" ( set "MCP_URL=%~2" & shift & shift & goto parse )
if /i "%~1"=="--access-key"   ( set "PEPPERX_S3_ACCESS_KEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--secret-key"   ( set "PEPPERX_S3_SECRET_KEY=%~2" & shift & shift & goto parse )
if /i "%~1"=="--help"         ( goto usage )
echo Unknown argument: %~1
goto usage
:parsed

:: http://host:port -> SCHEME, HOST, PORT
for /f "tokens=1,2,3 delims=:/" %%a in ("%BASE_URL%") do (
    set "SCHEME=%%a"
    set "HOST=%%b"
    set "PORT=%%c"
)
if not defined PORT ( echo The REST base URL must look like http://host:port: %BASE_URL% & exit /b 2 )
set "WSSCHEME=ws"
if /i "%SCHEME%"=="https" set "WSSCHEME=wss"
set /a P1=PORT+1
set /a P2=PORT+2
set /a P3=PORT+3
if not defined S3_URL  set "S3_URL=%SCHEME%://%HOST%:%P1%"
if not defined WS_URL  set "WS_URL=%WSSCHEME%://%HOST%:%P2%/"
if not defined MCP_URL set "MCP_URL=%SCHEME%://%HOST%:%P3%/mcp"

set "LOG=%TEMP%\pxclients_run_%RANDOM%%RANDOM%"
mkdir "%LOG%" 2>nul
set "ANYFAIL=0"
set "N=0"

echo PepperX real-client tests: REST %BASE_URL%, S3 %S3_URL%, WS %WS_URL%, MCP %MCP_URL%, RESP %HOST%:%RESP_PORT% db %RESP_DB%

call :run AwsCliTest          --endpoint "%S3_URL%"
call :run MinioClientTest     --endpoint "%S3_URL%"
call :run RcloneClientTest    --endpoint "%S3_URL%"
call :run S3cmdClientTest     --endpoint "%S3_URL%"
call :run RedisClientTest     --host %HOST% --port %RESP_PORT% --db %RESP_DB%
call :run RestClientTest      --endpoint "%BASE_URL%"
call :run McpClientTest       --endpoint "%MCP_URL%"
call :run WebsocketClientTest --endpoint "%WS_URL%" --rest-endpoint "%BASE_URL%"

echo.
echo ============================================================
echo   Real-client summary (%BASE_URL%)
echo ------------------------------------------------------------
for /l %%i in (1,1,!N!) do echo   !R_NAME_%%i!    !R_RES_%%i!  !R_DET_%%i!
echo ============================================================
rd /s /q "%LOG%" 2>nul
exit /b %ANYFAIL%

:run
:: %1 = script name, then its arguments.
set "SN=%~1"
echo.
echo ################ %SN% ################
call "%HERE%%SN%.bat" %2 %3 %4 %5 %6 %7 %8 %9 > "%LOG%\%SN%.out" 2> "%LOG%\%SN%.err"
set "ST=!errorlevel!"
type "%LOG%\%SN%.out"
set /a N+=1
set "R_NAME_!N!=%SN%"
set "DET="
for /f "usebackq delims=" %%l in (`findstr /b /c:"  Passed: " "%LOG%\%SN%.out"`) do set "DET=%%l"
if defined DET set "DET=!DET:~2!"
if "!ST!"=="0" (
    set "R_RES_!N!=PASS"
    set "R_DET_!N!=!DET!"
    exit /b 0
)
if "!ST!"=="3" (
    set "R_RES_!N!=SKIP"
    set "REASON="
    for /f "usebackq tokens=1,* delims= " %%a in (`findstr /b /c:"SKIP: " "%LOG%\%SN%.err"`) do set "REASON=%%b"
    set "R_DET_!N!=!REASON!"
    exit /b 0
)
type "%LOG%\%SN%.err"
set "ANYFAIL=1"
set "R_RES_!N!=FAIL"
if not defined DET set "DET=exit code !ST!"
set "R_DET_!N!=!DET!"
exit /b 0

:usage
echo Usage: clients.bat ^<restBaseUrl^> [--resp-port N] [--resp-db N] [--s3-endpoint URL]
echo                    [--ws-endpoint URL] [--mcp-endpoint URL] [--access-key KEY] [--secret-key KEY]
exit /b 2
