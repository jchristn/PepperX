@echo off
setlocal enabledelayedexpansion
::============================================================================
:: run-suite-in-linux.bat - runs Warden's NFS suites inside a Linux .NET SDK
:: container, where the RPC-with-TLS cases can run (TLS 1.3). Matches
:: run-suite-in-linux.sh.
::
:: Usage: run-suite-in-linux.bat [suite ...]
::   Default suites: WardenNfs
:: Environment:
::   PX_DOCKER_PREFIX  Prefix for the container and the NuGet cache volume.
::                     Default: px-warden-nfs
::   PX_TEST_IMAGE     SDK image. Default: mcr.microsoft.com/dotnet/sdk:10.0
::   PX_RESULTS        Results JSON written on the host.
::                     Default: .\warden-nfs-suite-results.json
:: Exits with the test run's exit code, or 3 when docker is unavailable.
::============================================================================
for %%I in ("%~dp0..\..\..") do set "ROOT=%%~fI"
if "%PX_DOCKER_PREFIX%"=="" set "PX_DOCKER_PREFIX=px-warden-nfs"
if "%PX_TEST_IMAGE%"=="" set "PX_TEST_IMAGE=mcr.microsoft.com/dotnet/sdk:10.0"
if "%PX_RESULTS%"=="" set "PX_RESULTS=%CD%\warden-nfs-suite-results.json"
for %%I in ("%PX_RESULTS%") do ( set "RESULTS_DIR=%%~dpI"& set "RESULTS_FILE=%%~nxI" )
if "%RESULTS_DIR:~-1%"=="\" set "RESULTS_DIR=%RESULTS_DIR:~0,-1%"
set "SUITES="
:args
if "%~1"=="" goto run
if "!SUITES!"=="" ( set "SUITES=%~1" ) else ( set "SUITES=!SUITES!,%~1" )
shift
goto args

:run
if "!SUITES!"=="" set "SUITES=WardenNfs"
where docker >nul 2>&1
if errorlevel 1 ( echo docker is not available & exit /b 3 )
if not exist "%RESULTS_DIR%" mkdir "%RESULTS_DIR%"
docker volume create "%PX_DOCKER_PREFIX%-nuget" >nul
docker run --rm --name "%PX_DOCKER_PREFIX%-suite-%RANDOM%" --add-host host.docker.internal:host-gateway ^
  -e PEPPERX_TEST_DB_HOST -e PEPPERX_TEST_DB_PORT -e PEPPERX_TEST_DB_USER -e PEPPERX_TEST_DB_PASSWORD -e PEPPERX_TEST_DB_NAME -e PEPPERX_BENCH -e PEPPERX_BENCH_STATE_CALLS ^
  -v "%ROOT%\src:/repo/src:ro" -v "%ROOT%\sdk\csharp:/repo/sdk/csharp:ro" ^
  -v "%PX_DOCKER_PREFIX%-nuget:/root/.nuget/packages" -v "%RESULTS_DIR%:/results" ^
  -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 "%PX_TEST_IMAGE%" ^
  sh -c "mkdir -p /work && cd /repo && tar --exclude='*/bin' --exclude='*/obj' -cf - src sdk/csharp | tar -C /work -xf - && cd /work/src && dotnet build Test.Automated -c Release -v q -nologo && dotnet run --project Test.Automated -c Release --no-build -- --suite !SUITES! --results /results/%RESULTS_FILE%"
exit /b %ERRORLEVEL%
