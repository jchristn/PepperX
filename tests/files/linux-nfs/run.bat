@echo off
setlocal enabledelayedexpansion
::============================================================================
:: run.bat - mounts a PepperX node's NFS exports with the Linux kernel client
:: (NFS v3, v4.0, v4.1, v4.2) inside a privileged container and runs the
:: file, lock, cross-protocol (S3), build, and pjdfstest checks in
:: run-inside.sh. Matches run.sh.
::
:: Usage:
::   run.bat [--host HOST] [--network NET] [--rest-port N] [--s3-port N]
::           [--mode Durable|Memory] [--versions "3 4.0 4.1 4.2"]
::           [--pjd-version V|none] [--dirs "chmod chown ..."] [--jobs N]
::           [--timeout S] [--skip-build] [--results DIR] [--label TEXT]
::           [--image TAG] [--name NAME] [--tls-ca FILE]
::
:: Arguments (all optional):
::   --host HOST     The PepperX node as the harness container sees it.
::                   Default: host.docker.internal
::   --network NET   Docker network to join (--host is then a container name).
::   --rest-port N   REST port. Default: 8000
::   --s3-port N     S3 port (anonymous access on). Default: 8001
::   --mode MODE     Durable or Memory. Default: Durable
::   --versions LIST NFS versions to mount, quoted. Default: "3 4.0 4.1 4.2"
::   --pjd-version V The mount pjdfstest runs over, or none. Default: 4.2
::   --dirs LIST     pjdfstest directories, quoted. Default: all of them
::   --jobs N        pjdfstest files run at once. Default: 4
::   --timeout S     Seconds per pjdfstest file. Default: 900
::   --skip-build    Skip the builds and the git clone.
::   --fio-mib N     Sequential size for fio; 0 skips fio. Default: 128
::   --keep          Leave the PepperX container and export of the run.
::   --results DIR   Where results go. Default: .\linux-nfs-results
::   --label TEXT    Label for the pjdfstest summary. Default: nfs
::   --image TAG     Image tag. Default: px-linux-nfs:local
::   --name NAME     Container name. Default: px-linux-nfs-<random>
::   --tls-ca FILE   Mount over RPC-with-TLS (TLS 1.3) through a relay that
::                   verifies the node's certificate with this CA; its name
::                   must be HOST. NFSv4 only: --versions "4.0 4.1 4.2".
::
:: Each run removes the PepperX container and export it made (--keep leaves
:: them).
:: Exits 0 when every check passed, 1 when one failed, 2 on bad arguments,
:: 3 when docker or the server is unavailable.
::============================================================================
set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
set "HOST=host.docker.internal"
set "NETWORK="
set "REST_PORT=8000"
set "S3_PORT=8001"
set "MODE=Durable"
set "VERSIONS=3 4.0 4.1 4.2"
set "PJD_VERSION=4.2"
set "DIRS="
set "JOBS=4"
set "TIMEOUT=900"
set "SKIP_BUILD=0"
set "TLS_CA="
set "RESULTS=%CD%\linux-nfs-results"
set "LABEL=nfs"
set "FIO_MIB=128"
set "KEEP=0"
set "IMAGE=px-linux-nfs:local"
set "NAME=px-linux-nfs-%RANDOM%"

:args
if "%~1"=="" goto run
if "%~1"=="--host"        ( set "HOST=%~2"& shift & shift & goto args )
if "%~1"=="--network"     ( set "NETWORK=%~2"& shift & shift & goto args )
if "%~1"=="--rest-port"   ( set "REST_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--s3-port"     ( set "S3_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--mode"        ( set "MODE=%~2"& shift & shift & goto args )
if "%~1"=="--versions"    ( set "VERSIONS=%~2"& shift & shift & goto args )
if "%~1"=="--pjd-version" ( set "PJD_VERSION=%~2"& shift & shift & goto args )
if "%~1"=="--dirs"        ( set "DIRS=%~2"& shift & shift & goto args )
if "%~1"=="--jobs"        ( set "JOBS=%~2"& shift & shift & goto args )
if "%~1"=="--timeout"     ( set "TIMEOUT=%~2"& shift & shift & goto args )
if "%~1"=="--skip-build"  ( set "SKIP_BUILD=1"& shift & goto args )
if "%~1"=="--fio-mib"     ( set "FIO_MIB=%~2"& shift & shift & goto args )
if "%~1"=="--keep"        ( set "KEEP=1"& shift & goto args )
if "%~1"=="--results"     ( set "RESULTS=%~2"& shift & shift & goto args )
if "%~1"=="--label"       ( set "LABEL=%~2"& shift & shift & goto args )
if "%~1"=="--image"       ( set "IMAGE=%~2"& shift & shift & goto args )
if "%~1"=="--name"        ( set "NAME=%~2"& shift & shift & goto args )
if "%~1"=="--tls-ca"      ( set "TLS_CA=%~f2"& shift & shift & goto args )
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

docker build -q -t "%IMAGE%" -f "%HERE%\Dockerfile" "%HERE%\.." >nul
if errorlevel 1 ( echo image build failed & exit /b 3 )

set "NET_ARGS=--add-host host.docker.internal:host-gateway"
if not "%NETWORK%"=="" set "NET_ARGS=--network %NETWORK%"
set "DIR_ARGS="
if not "%DIRS%"=="" set DIR_ARGS=-e "PJD_DIRS=%DIRS%"
if not "%TLS_CA%"=="" (
  if not exist "%TLS_CA%" ( echo no such file: %TLS_CA%& exit /b 2 )
  if "%VERSIONS:~0,1%"=="3" ( echo --tls-ca needs --versions without 3& exit /b 2 )
  set DIR_ARGS=!DIR_ARGS! -e "PX_TLS_CA=/tls/ca.pem" -v "%TLS_CA%:/tls/ca.pem:ro"
)

docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --privileged --name "%NAME%" %NET_ARGS% ^
  -e PX_HOST="%HOST%" -e PX_REST_PORT="%REST_PORT%" -e PX_S3_PORT="%S3_PORT%" ^
  -e PX_MODE="%MODE%" -e NFS_VERSIONS="%VERSIONS%" -e PJD_VERSION="%PJD_VERSION%" ^
  -e PJD_JOBS="%JOBS%" -e PJD_TIMEOUT="%TIMEOUT%" -e PJD_LABEL="%LABEL%" -e SKIP_BUILD="%SKIP_BUILD%" ^
  -e FIO_MIB="%FIO_MIB%" -e KEEP="%KEEP%" ^
  !DIR_ARGS! ^
  -v "%RESULTS%:/results" ^
  "%IMAGE%"
set "RC=%ERRORLEVEL%"
echo results: %RESULTS%\checks.txt, summary.txt, failures.tsv, tap\
exit /b %RC%
