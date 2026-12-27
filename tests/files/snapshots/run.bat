@echo off
setlocal enabledelayedexpansion
::============================================================================
:: run.bat - reads a PepperX node's snapshots with real Linux clients in a
:: privileged container: the kernel NFS client (.snapshot, NFS v3 to v4.2), the
:: kernel SMB client (@GMT- paths), and smbclient (the list of versions).
::
:: Usage:
::   run.bat [--host HOST] [--network NET] [--rest-port N] [--nfs-port N]
::          [--mount-port N] [--smb-port N] [--nfs-versions "3 4.0 4.1 4.2"]
::          [--smb-versions "2.1 3.0 3.1.1"] [--results DIR] [--image TAG]
::          [--name NAME]
::
:: Arguments (all optional):
::   --host HOST         The node as the harness container sees it.
::                       Default: host.docker.internal
::   --network NET       Docker network to join (--host is then a container).
::   --rest-port N       REST port. Default: 8000
::   --nfs-port N        NFS port. Default: 2049
::   --mount-port N      MOUNT port (NFS v3). Default: 20048
::   --smb-port N        SMB port. Default: 445
::   --nfs-versions L    NFS versions. Default: "3 4.0 4.1 4.2"
::   --smb-versions L    mount.cifs versions. Default: "2.1 3.0 3.1.1"
::   --results DIR       Where checks.txt goes. Default: .\snapshots-results
::   --image TAG         Image tag to build and run. Default: px-snapshots:local
::   --name NAME         Container name. Default: px-snapshots-<random>
::
:: The node needs Nfs.Enabled, Smb.Enabled, and REST without credentials.
:: Exits 0 when no check failed, 1 when one failed, 2 on bad arguments, 3 when
:: docker or the server is unavailable.
::============================================================================
set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
set "HOST=host.docker.internal"
set "NETWORK="
set "REST_PORT=8000"
set "NFS_PORT=2049"
set "MOUNT_PORT=20048"
set "SMB_PORT=445"
set "NFS_VERSIONS=3 4.0 4.1 4.2"
set "SMB_VERSIONS=2.1 3.0 3.1.1"
set "RESULTS=%CD%\snapshots-results"
set "IMAGE=px-snapshots:local"
set "NAME=px-snapshots-%RANDOM%"

:args
if "%~1"=="" goto run
if "%~1"=="--host"         ( set "HOST=%~2"& shift & shift & goto args )
if "%~1"=="--network"      ( set "NETWORK=%~2"& shift & shift & goto args )
if "%~1"=="--rest-port"    ( set "REST_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--nfs-port"     ( set "NFS_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--mount-port"   ( set "MOUNT_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--smb-port"     ( set "SMB_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--nfs-versions" ( set "NFS_VERSIONS=%~2"& shift & shift & goto args )
if "%~1"=="--smb-versions" ( set "SMB_VERSIONS=%~2"& shift & shift & goto args )
if "%~1"=="--results"      ( set "RESULTS=%~2"& shift & shift & goto args )
if "%~1"=="--image"        ( set "IMAGE=%~2"& shift & shift & goto args )
if "%~1"=="--name"         ( set "NAME=%~2"& shift & shift & goto args )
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
where docker >nul 2>&1
if errorlevel 1 ( echo docker is not available & exit /b 3 )
if not exist "%RESULTS%" mkdir "%RESULTS%"
if errorlevel 1 exit /b 2
for %%I in ("%RESULTS%") do set "RESULTS=%%~fI"
docker build -q -t "%IMAGE%" "%HERE%" >nul
if errorlevel 1 ( echo image build failed & exit /b 3 )
set "NET_ARGS=--add-host host.docker.internal:host-gateway"
if not "%NETWORK%"=="" set "NET_ARGS=--network %NETWORK%"

:: --privileged lets the container mount NFS and CIFS; it is removed when it exits.
docker run --rm --privileged --name "%NAME%" %NET_ARGS% ^
  -e PX_HOST=%HOST% -e PX_REST_PORT=%REST_PORT% -e PX_NFS_PORT=%NFS_PORT% -e PX_MOUNT_PORT=%MOUNT_PORT% ^
  -e PX_SMB_PORT=%SMB_PORT% -e "NFS_VERSIONS=%NFS_VERSIONS%" -e "SMB_VERSIONS=%SMB_VERSIONS%" ^
  -v "%RESULTS%:/results" "%IMAGE%"
set "RC=%ERRORLEVEL%"
echo results: %RESULTS%\checks.txt
exit /b %RC%
