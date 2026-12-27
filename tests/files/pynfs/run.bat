@echo off
setlocal enabledelayedexpansion
::=============================================================================
:: run.bat - runs pynfs, the NFSv4 server conformance suite, against a PepperX
:: node and compares the failures with nfs40-, nfs41-, and
:: nfs42-expected-failures.txt.
::
:: Usage:
::   run.bat [--host HOST] [--network NET] [--rest-port N] [--nfs-port N]
::          [--mode Durable|Memory] [--minors "0 1 2"] [--codes "all"]
::          [--results DIR] [--image TAG] [--name NAME] [--keep]
::
:: Arguments (all optional):
::   --host HOST     The PepperX node as the harness container sees it.
::                   Default: host.docker.internal
::   --network NET   Docker network to join (for a node running in a container
::                   on that network; --host is then its container name).
::   --rest-port N   REST port. Default: 8000
::   --nfs-port N    NFS port. Default: 2049
::   --mode MODE     Durable or Memory: which expected failures apply.
::                   Default: Durable
::   --minors LIST   NFSv4 minor versions, of 0, 1, and 2. Default: all three
::   --codes LIST    pynfs test codes and flags, for example "RNM21 LOCK1" or
::                   "lock nodeleg". Default: all
::   --results DIR   Where nfs40/, nfs41/, and nfs42/ go, each with summary.txt,
::                   output.log, and results.json. Default: .\pynfs-results
::   --image TAG     Image tag to build and run. Default: px-pynfs:local
::   --name NAME     Container name. Default: px-pynfs-<random>
::   --keep          Leave the PepperX container and export of the run.
::
:: The node needs Nfs.Enabled and REST without credentials. To have a node
:: started and removed as well: ..\run.bat pynfs
:: Exits 0 when exactly the listed tests failed, 1 when an unlisted test failed
:: or a listed one passed, 2 on bad arguments, 3 when docker or the server is
:: unavailable.
::=============================================================================
set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
set "HOST=host.docker.internal"
set "NETWORK="
set "REST_PORT=8000"
set "NFS_PORT=2049"
set "MODE=Durable"
set "MINORS=0 1 2"
set "CODES=all"
set "RESULTS=%CD%\pynfs-results"
set "IMAGE=px-pynfs:local"
set "NAME=px-pynfs-%RANDOM%"
set "KEEP=0"

:args
if "%~1"=="" goto run
if "%~1"=="--host"      ( set "HOST=%~2"& shift & shift & goto args )
if "%~1"=="--network"   ( set "NETWORK=%~2"& shift & shift & goto args )
if "%~1"=="--rest-port" ( set "REST_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--nfs-port"  ( set "NFS_PORT=%~2"& shift & shift & goto args )
if "%~1"=="--mode"      ( set "MODE=%~2"& shift & shift & goto args )
if "%~1"=="--minors"    ( set "MINORS=%~2"& shift & shift & goto args )
if "%~1"=="--codes"     ( set "CODES=%~2"& shift & shift & goto args )
if "%~1"=="--results"   ( set "RESULTS=%~2"& shift & shift & goto args )
if "%~1"=="--image"     ( set "IMAGE=%~2"& shift & shift & goto args )
if "%~1"=="--name"      ( set "NAME=%~2"& shift & shift & goto args )
if "%~1"=="--keep"      ( set "KEEP=1"& shift & goto args )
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
if not "%MODE%"=="Durable" if not "%MODE%"=="Memory" ( echo --mode is Durable or Memory& exit /b 2 )
for %%M in (%MINORS%) do if not "%%M"=="0" if not "%%M"=="1" if not "%%M"=="2" ( echo --minors takes 0, 1, and 2& exit /b 2 )
where docker >nul 2>&1
if errorlevel 1 ( echo docker is not available& exit /b 3 )
if not exist "%RESULTS%" mkdir "%RESULTS%"
if errorlevel 1 exit /b 2
for %%I in ("%RESULTS%") do set "RESULTS=%%~fI"

docker build -q -t "%IMAGE%" "%HERE%" >nul
if errorlevel 1 ( echo image build failed& exit /b 3 )

set "NET_ARGS=--add-host host.docker.internal:host-gateway"
if not "%NETWORK%"=="" set "NET_ARGS=--network %NETWORK%"
docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --name "%NAME%" %NET_ARGS% ^
  -e PX_HOST="%HOST%" -e PX_REST_PORT="%REST_PORT%" -e PX_NFS_PORT="%NFS_PORT%" -e PX_MODE="%MODE%" ^
  -e MINORS="%MINORS%" -e CODES="%CODES%" -e KEEP="%KEEP%" ^
  -v "%RESULTS%:/results" ^
  "%IMAGE%"
set "RC=%ERRORLEVEL%"
echo results: %RESULTS%\nfs4*\summary.txt, output.log, results.json
exit /b %RC%
