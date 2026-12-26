@echo off
setlocal enabledelayedexpansion
::============================================================================
:: run.bat - mounts NFS through Warden with the Linux kernel client inside a
:: privileged container and checks files, locks, roles, and tenant isolation
:: (run-inside.sh). Matches run.sh.
::
:: Usage:
::   run.bat [--results DIR] [--image TAG] [--name NAME] [--volume NAME]
::
:: Arguments (all optional):
::   --results DIR   Where results go. Default: .\warden-nfs-results
::   --image TAG     Image tag. Default: px-warden-nfs:local
::   --name NAME     Container name. Default: px-warden-nfs-<random>
::   --volume NAME   NuGet cache volume. Default: px-warden-nfs-nuget
::
:: Exits 0 when every check passed, 1 when one failed, 2 on bad arguments,
:: 3 when docker is unavailable.
::============================================================================
set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
for %%I in ("%HERE%\..\..\..") do set "ROOT=%%~fI"
set "RESULTS=%CD%\warden-nfs-results"
set "IMAGE=px-warden-nfs:local"
set "NAME=px-warden-nfs-%RANDOM%"
set "VOLUME=px-warden-nfs-nuget"

:args
if "%~1"=="" goto run
if "%~1"=="--results" ( set "RESULTS=%~2"& shift & shift & goto args )
if "%~1"=="--image"   ( set "IMAGE=%~2"& shift & shift & goto args )
if "%~1"=="--name"    ( set "NAME=%~2"& shift & shift & goto args )
if "%~1"=="--volume"  ( set "VOLUME=%~2"& shift & shift & goto args )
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
docker volume create "%VOLUME%" >nul

docker run --rm --init -e TINI_KILL_PROCESS_GROUP=1 --privileged --name "%NAME%" ^
  -v "%ROOT%\src:/repo/src:ro" -v "%ROOT%\sdk\csharp:/repo/sdk/csharp:ro" ^
  -v "%VOLUME%:/root/.nuget/packages" -v "%RESULTS%:/results" ^
  "%IMAGE%"
set "RC=%ERRORLEVEL%"
echo results: %RESULTS%\checks.txt, suite.json, relay-*.log
exit /b %RC%
