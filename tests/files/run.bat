@echo off
setlocal enabledelayedexpansion
::=============================================================================
:: run.bat - runs an NFS or SMB harness of this directory from a clean checkout:
:: builds the images, starts the PepperX nodes it needs, runs it, and removes
:: the nodes with their data. Only Docker is needed.
::
:: Usage:
::   run.bat HARNESS [--mode Durable|Memory|both] [--results DIR] [--keep]
::          [-- HARNESS ARGUMENTS]
::   run.bat all [--mode ...] [--results DIR]
::
:: HARNESS is one of:
::   linux-nfs    Linux kernel NFS client: files, locks, S3, fio, git, a build,
::                and pjdfstest over the mount
::   pjdfstest    pjdfstest over the filesystem REST API
::   pynfs        pynfs, the NFSv4.0, 4.1, and 4.2 conformance suite
::   smb          smbtorture, mount.cifs, smbclient, Python smbprotocol
::   snapshots    .snapshot over NFS and previous versions over SMB, with the
::                kernel clients and smbclient
::   failover     two nodes; one is killed or paused under NFS and SMB clients
::   warden-nfs   Linux kernel NFS client through Warden
::   warden-smb   smbclient and mount.cifs through Warden
::
:: Arguments:
::   --mode MODE    Default: both. failover needs two nodes, so it runs in
::                  Durable mode only; the Warden harnesses choose their own.
::   --results DIR  Default: .\files-results. Each run writes to a directory
::                  of its own in it, HARNESS-MODE.
::   --keep         Leave the nodes running, and say how to remove them.
::   --             What follows goes to the harness; see its run.bat.
::
:: Names of containers, networks, and volumes start with the compose project,
:: px-files-<random> (PX_FILES_PROJECT sets another). No port is published. The
:: images stay as a build cache: px-*:local.
:: Exits 0 when every run did what is expected of it, 1 when one did not, 2 on
:: bad arguments, 3 when docker or a node is unavailable.
::=============================================================================
set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
set "ALL=linux-nfs pjdfstest pynfs smb snapshots failover warden-nfs warden-smb"
set "MODE=both"
set "RESULTS=%CD%\files-results"
set "KEEP=0"
set "PROJECT=%PX_FILES_PROJECT%"
if "%PROJECT%"=="" set "PROJECT=px-files-%RANDOM%"
set "WORST=0"
set "REST="

if "%~1"=="" goto usage
set "HARNESS=%~1"
shift
set "KNOWN=0"
for %%H in (%ALL% all) do if "%HARNESS%"=="%%H" set "KNOWN=1"
if "%KNOWN%"=="0" ( echo unknown harness: %HARNESS%& goto usage )

:args
if "%~1"=="" goto run
if "%~1"=="--mode"    ( set "MODE=%~2"& shift & shift & goto args )
if "%~1"=="--results" ( set "RESULTS=%~2"& shift & shift & goto args )
if "%~1"=="--keep"    ( set "KEEP=1"& shift & goto args )
if "%~1"=="--"        ( shift & goto rest )
if "%~1"=="-h" goto usage
if "%~1"=="--help" goto usage
echo unknown argument: %~1 (arguments of the harness go after --)
goto usage

:rest
if "%~1"=="" goto run
set REST=!REST! %1
shift
goto rest

:usage
for /f "usebackq tokens=* delims=" %%L in (`findstr /b "::" "%~f0"`) do (
  set "LINE=%%L"
  echo(!LINE:~3!
)
exit /b 2

:run
set "MODES="
if "%MODE%"=="both" set "MODES=Durable Memory"
if "%MODE%"=="Durable" set "MODES=Durable"
if "%MODE%"=="Memory" set "MODES=Memory"
if "%MODES%"=="" ( echo --mode is Durable, Memory, or both& exit /b 2 )
if "%HARNESS%"=="all" if defined REST ( echo harness arguments need one harness, not all& exit /b 2 )
docker info >nul 2>&1
if errorlevel 1 ( echo docker is not available& exit /b 3 )
if not exist "%RESULTS%" mkdir "%RESULTS%"
if errorlevel 1 exit /b 2
for %%I in ("%RESULTS%") do set "RESULTS=%%~fI"
set "RUNS=%RESULTS%\runs.txt"
type nul > "%RUNS%"

if "%HARNESS%"=="all" (
  for %%H in (%ALL%) do call :one %%H
) else (
  call :one %HARNESS%
)
echo.
echo Runs:
type "%RUNS%"
exit /b %WORST%

:one
if "%1"=="warden-nfs" goto warden
if "%1"=="warden-smb" goto warden
if "%1"=="failover" goto failover
for %%M in (%MODES%) do call :node %1 %%M
exit /b 0

:warden
echo === %1
call "%HERE%\%1\run.bat" --name "%PROJECT%-%1" --results "%RESULTS%\%1" !REST!
call :report %1 - %ERRORLEVEL% "%RESULTS%\%1"
exit /b 0

:failover
if not "%MODE%"=="Durable" >>"%RUNS%" echo   failover Memory: SKIPPED: a Memory node keeps its state to itself, so there is no other node to move to
if "%MODE%"=="Memory" exit /b 0
echo === failover (Durable)
set "KEEPARG="
if "%KEEP%"=="1" set "KEEPARG=--keep"
call "%HERE%\failover\run.bat" --project "%PROJECT%-failover" --results "%RESULTS%\failover-Durable" %KEEPARG% !REST!
call :report failover Durable %ERRORLEVEL% "%RESULTS%\failover-Durable"
exit /b 0

:node
set "PROFILE=durable"
set "NODE=node"
if "%2"=="Memory" ( set "PROFILE=memory"& set "NODE=memory" )
set "OUT=%RESULTS%\%1-%2"
set "NET=%PROJECT%_default"
set COMPOSE=docker compose -p "%PROJECT%" -f "%HERE%\compose.yaml" --profile %PROFILE%
echo === %1 (%2)
%COMPOSE% up -d --build --wait --quiet-pull > "%RESULTS%\compose.log" 2>&1
if errorlevel 1 (
  echo the node did not start:
  type "%RESULTS%\compose.log"
  call :report %1 %2 3 "%RESULTS%\compose.log"
  %COMPOSE% down -v --remove-orphans --timeout 5 >nul 2>&1
  exit /b 0
)
if "%1"=="linux-nfs" call "%HERE%\linux-nfs\run.bat" --network "%NET%" --host "%NODE%" --mode "%2" --label "%2" --name "%PROJECT%-harness" --results "%OUT%" !REST!
if "%1"=="pjdfstest" call "%HERE%\pjdfstest\run.bat" --network "%NET%" --url "http://%NODE%:8000" --label "%2" --name "%PROJECT%-harness" --results "%OUT%" !REST!
if "%1"=="pynfs" call "%HERE%\pynfs\run.bat" --network "%NET%" --host "%NODE%" --mode "%2" --name "%PROJECT%-harness" --results "%OUT%" !REST!
if "%1"=="smb" call "%HERE%\smb\run.bat" --network "%NET%" --url "http://%NODE%:8000" --label "%2" --name "%PROJECT%-harness" --results "%OUT%" !REST!
if "%1"=="snapshots" call "%HERE%\snapshots\run.bat" --network "%NET%" --host "%NODE%" --name "%PROJECT%-harness" --results "%OUT%" !REST!
set "RC=%ERRORLEVEL%"
:: The node's log stays in the container, which goes.
%COMPOSE% cp "%NODE%:/app/logs/pepperx.log" "%OUT%\node.log" >nul 2>&1
call :report %1 %2 %RC% "%OUT%"
set "DROP=1"
if "%KEEP%"=="1" set "DROP=0"
if "%KEEP%"=="1" if "%MODE%"=="both" if "%2"=="Durable" ( set "DROP=1"& echo --keep keeps the last mode only )
if "%DROP%"=="1" (
  %COMPOSE% down -v --remove-orphans --timeout 5 >nul 2>&1
  if errorlevel 1 echo WARNING: compose project %PROJECT% was not removed
) else (
  echo kept: %COMPOSE% down -v
)
exit /b 0

:report
set "WORD=did not run (exit %3), see %~4"
if "%3"=="0" set "WORD=as expected"
if "%3"=="1" set "WORD=NOT as expected, see %~4"
>>"%RUNS%" echo   %1 %2: %WORD%
if %3 GTR %WORST% set "WORST=%3"
exit /b 0
