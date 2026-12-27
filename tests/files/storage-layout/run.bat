@echo off
setlocal enabledelayedexpansion
::=============================================================================
:: run.bat - performs the walkthroughs of docs/MULTIPROTOCOL_STORAGE_LAYOUT.md on
:: a running PepperX node, over S3, REST, WebSocket, MCP, RESP, NFS, and SMB, and
:: checks the PostgreSQL rows, manifest records, and shard files they leave.
::
:: Usage:
::   set PX_DB=host=... port=... dbname=... user=... password=...
::   run.bat [options]
::   run.bat --memory [options]
::
:: Arguments (all optional):
::   --memory            The node is in Memory mode: only bytes are checked.
::   --volume DIR        A storage volume on this machine (repeat for each).
::                       Without it the shard files are not looked at.
::   --only "NAMES"      Walkthroughs to run, by name. Default: all
::   --host HOST         The node as the harness container sees it.
::                       Default: host.docker.internal
::   --network NET       Docker network to join (--host is then a container).
::   --rest-port N       REST port. Default: 8000
::   --s3-port N         S3 port. Default: 8001
::   --ws-port N         WebSocket port. Default: 8002
::   --mcp-port N        MCP port (HTTP). Default: 8003
::   --resp-port N       RESP port. Default: 6379
::   --nfs-port N        NFS port. Default: 2049
::   --mount-port N      MOUNT port. Default: 20048
::   --smb-port N        SMB port. Default: 445
::   --results DIR       Where walkthroughs.txt goes. Default: .\layout-results
::   --image TAG         Image to build and run. Default: px-storage-layout:local
::   --name NAME         Container name. Default: px-storage-layout-<random>
::
:: Environment:
::   PX_DB               The node's database as the container sees it, as a libpq
::                       connection string. It is not printed.
::
:: The node needs Nfs.Enabled, Smb.Enabled, and REST and S3 without credentials.
:: Exits 0 when every check held, 1 when one did not, 2 on bad arguments, 3 when
:: docker is unavailable.
::=============================================================================
set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
set "HOST=host.docker.internal"
set "NETWORK="
set "ONLY="
set "MEMORY=0"
set "REST_PORT=8000"
set "S3_PORT=8001"
set "WS_PORT=8002"
set "MCP_PORT=8003"
set "RESP_PORT=6379"
set "NFS_PORT=2049"
set "MOUNT_PORT=20048"
set "SMB_PORT=445"
set "RESULTS=%CD%\layout-results"
set "IMAGE=px-storage-layout:local"
set "NAME=px-storage-layout-%RANDOM%"
set "VOLUME_ARGS="
set "INSIDE="
set "COUNT=0"

:args
if "%~1"=="" goto run
if "%~1"=="--memory" ( set "MEMORY=1"& shift & goto args )
if "%~1"=="--volume" (
  if not exist "%~2\" ( echo no such folder: %~2 & exit /b 2 )
  set /a COUNT+=1
  set "VOLUME_ARGS=!VOLUME_ARGS! -v "%~f2:/volumes/!COUNT!:ro""
  if defined INSIDE ( set "INSIDE=!INSIDE!:/volumes/!COUNT!" ) else ( set "INSIDE=/volumes/!COUNT!" )
  shift & shift & goto args
)
if "%~1"=="--host"        ( set "HOST=%~2"& shift & shift & goto args )
if "%~1"=="--network"     ( set "NETWORK=%~2"& shift & shift & goto args )
if "%~1"=="--only"        ( set "ONLY=%~2"& shift & shift & goto args )
if "%~1"=="--rest-port"   ( set "REST_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--s3-port"     ( set "S3_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--ws-port"     ( set "WS_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--mcp-port"    ( set "MCP_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--resp-port"   ( set "RESP_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--nfs-port"    ( set "NFS_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--mount-port"  ( set "MOUNT_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--smb-port"    ( set "SMB_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--results"     ( set "RESULTS=%~2"& shift & shift & goto args )
if "%~1"=="--image"       ( set "IMAGE=%~2"& shift & shift & goto args )
if "%~1"=="--name"        ( set "NAME=%~2"& shift & shift & goto args )
if "%~1"=="-h" goto usage
if "%~1"=="--help" goto usage
echo unknown argument: %~1
goto usage

:usage
for /f "usebackq tokens=* delims=" %%L in (`findstr /b "::" "%~f0"`) do (
  set "LINE=%%L"
  echo(!LINE:~3!
)
exit /b 2

:run
if "%MEMORY%"=="1" set "PX_DB="
if "%MEMORY%"=="0" if not defined PX_DB ( echo set PX_DB, or give --memory & exit /b 2 )
where docker >nul 2>&1
if errorlevel 1 ( echo docker is not available & exit /b 3 )
if not exist "%RESULTS%" mkdir "%RESULTS%"
if errorlevel 1 exit /b 2
for %%I in ("%RESULTS%") do set "RESULTS=%%~fI"
docker build -q -t "%IMAGE%" "%HERE%" >nul
if errorlevel 1 ( echo image build failed & exit /b 3 )
set "NET_ARGS=--add-host host.docker.internal:host-gateway"
if not "%NETWORK%"=="" set "NET_ARGS=--network %NETWORK%"

rem PX_DB goes in by name, so it is on no command line.
docker run --rm --name "%NAME%" %NET_ARGS% -e PX_DB ^
  -e PX_HOST=%HOST% -e PX_REST_PORT=%REST_PORT% -e PX_S3_PORT=%S3_PORT% -e PX_WS_PORT=%WS_PORT% -e PX_MCP_PORT=%MCP_PORT% ^
  -e PX_RESP_PORT=%RESP_PORT% -e PX_NFS_PORT=%NFS_PORT% -e PX_MOUNT_PORT=%MOUNT_PORT% -e PX_SMB_PORT=%SMB_PORT% ^
  -e "PX_VOLUMES=%INSIDE%" -e "PX_ONLY=%ONLY%" %VOLUME_ARGS% "%IMAGE%" > "%RESULTS%\walkthroughs.txt"
set "RC=%ERRORLEVEL%"
type "%RESULTS%\walkthroughs.txt"
echo results: %RESULTS%\walkthroughs.txt
exit /b %RC%
