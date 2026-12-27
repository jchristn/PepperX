@echo off
setlocal enabledelayedexpansion
::=============================================================================
:: run.bat - node failover with real clients: two PepperX nodes on one database,
:: two Linux clients (NFS v3 with NLM, 4.0, 4.1, and SMB 3.1.1), and a floating
:: address (HAProxy). Kills or pauses a node under a client that holds a lock
:: and writes, while another client asks for the same lock. Checks before that
:: that no client reads old data from its cache.
::
:: Usage:
::   run.bat [--scenarios "coherence kill client-died short-pause long-pause"]
::          [--protocols "3 4.0 4.1 smb"] [--lease S] [--grace S]
::          [--move-after S] [--results DIR] [--project NAME] [--keep]
::
:: Arguments (all optional):
::   --scenarios LIST  Default: all five; driver.py describes them.
::   --protocols LIST  Run at the same time, each on its own file.
::                     Default: "3 4.0 4.1 smb"
::   --lease S         Files.LockLeaseSeconds, 15 to 600. Default: 90
::   --grace S         Nfs.GracePeriodSeconds. Default: 90
::   --move-after S    How long a node is dead before the floating address
::                     leads NFS to the other. Default: 4/3 of the lease plus
::                     5 s. An earlier move costs NFSv4 clients their locks.
::   --results DIR     Where checks.txt, summary.txt, and the logs of clients
::                     and nodes go. Default: .\failover-results
::   --project NAME    Compose project. Default: px-files-failover-<random>
::   --keep            Leave the cluster running.
::
:: The whole set takes about 28 minutes with the default lease and grace.
:: Exits 0 when only the checks of expected-failures.txt failed, 1 when another
:: failed or a listed one passed, 2 on bad arguments, 3 when docker or the
:: cluster is unavailable.
::=============================================================================
set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
set "SCENARIOS=coherence kill client-died short-pause long-pause"
set "PROTOCOLS=3 4.0 4.1 smb"
set "LEASE=90"
set "GRACE=90"
set "MOVE="
set "RESULTS=%CD%\failover-results"
set "PROJECT=px-files-failover-%RANDOM%"
set "KEEP=0"

:args
if "%~1"=="" goto run
if "%~1"=="--scenarios"  ( set "SCENARIOS=%~2"& shift & shift & goto args )
if "%~1"=="--protocols"  ( set "PROTOCOLS=%~2"& shift & shift & goto args )
if "%~1"=="--lease"      ( set "LEASE=%~2"& shift & shift & goto args )
if "%~1"=="--grace"      ( set "GRACE=%~2"& shift & shift & goto args )
if "%~1"=="--move-after" ( set "MOVE=%~2"& shift & shift & goto args )
if "%~1"=="--results"    ( set "RESULTS=%~2"& shift & shift & goto args )
if "%~1"=="--project"    ( set "PROJECT=%~2"& shift & shift & goto args )
if "%~1"=="--keep"       ( set "KEEP=1"& shift & goto args )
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
for %%S in (%SCENARIOS%) do (
  set "KNOWN=0"
  for %%K in (coherence kill client-died short-pause long-pause) do if "%%S"=="%%K" set "KNOWN=1"
  if "!KNOWN!"=="0" ( echo unknown scenario: %%S& exit /b 2 )
)
for %%P in (%PROTOCOLS%) do (
  set "KNOWN=0"
  for %%K in (3 4.0 4.1 smb) do if "%%P"=="%%K" set "KNOWN=1"
  if "!KNOWN!"=="0" ( echo unknown protocol: %%P& exit /b 2 )
)
if %LEASE% LSS 15 ( echo --lease is 15 to 600 seconds& exit /b 2 )
if "%MOVE%"=="" set /a MOVE=LEASE*4/3+5
docker info >nul 2>&1
if errorlevel 1 ( echo docker is not available& exit /b 3 )
if not exist "%RESULTS%" mkdir "%RESULTS%"
if errorlevel 1 exit /b 2
for %%I in ("%RESULTS%") do set "RESULTS=%%~fI"
set "PX_FILES_RESULTS=%RESULTS%"
set "PX_FILES_LEASE_SECONDS=%LEASE%"
set "PX_FILES_GRACE_SECONDS=%GRACE%"
set /a PX_FILES_NFS_FALL=(MOVE+4)/5
set COMPOSE=docker compose -p "%PROJECT%" -f "%HERE%\..\compose.yaml" --profile cluster

docker build -q -t px-files-failover-driver:local -f "%HERE%\Dockerfile.driver" "%HERE%" >nul
if errorlevel 1 ( echo image build failed& exit /b 3 )
%COMPOSE% up -d --build --wait --quiet-pull > "%RESULTS%\compose.log" 2>&1
if errorlevel 1 (
  echo the cluster did not start:
  type "%RESULTS%\compose.log"
  set "RC=3"
  goto down
)

:: The driver controls the cluster's containers through the Docker socket.
docker run --rm --init --name "%PROJECT%-driver" -v /var/run/docker.sock:/var/run/docker.sock -v "%RESULTS%:/results" ^
  -e PROJECT="%PROJECT%" -e SCENARIOS="%SCENARIOS%" -e PROTOCOLS="%PROTOCOLS%" -e LEASE="%LEASE%" -e GRACE="%GRACE%" ^
  px-files-failover-driver:local
set "RC=%ERRORLEVEL%"
echo results: %RESULTS%\summary.txt, checks.txt, and a directory for each scenario

:down
docker stop --time 180 "%PROJECT%-driver" >nul 2>&1
if "%KEEP%"=="1" (
  echo kept: %COMPOSE% down -v
) else (
  %COMPOSE% down -v --remove-orphans --timeout 5 >nul 2>&1
  if errorlevel 1 echo WARNING: compose project %PROJECT% was not removed
)
exit /b %RC%
