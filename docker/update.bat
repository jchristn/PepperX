@echo off
setlocal

rem Pull the latest published images and restart the stack on them.
rem
rem   update.bat            the highly available stack (compose.yaml)
rem   update.bat --warden   the Warden stack (compose.warden.yaml)
rem
rem Volumes survive: `docker compose down` without -v keeps postgres-data and extent-data, so this
rem updates the running version without touching stored objects. Use factory\reset.bat when you
rem actually want the data gone.

cd /d "%~dp0"

set "WARDEN=0"
:args
if "%~1"=="" goto :argsdone
if /I "%~1"=="--warden" (set "WARDEN=1" & shift & goto :args)
if /I "%~1"=="-h" goto :usage
if /I "%~1"=="--help" goto :usage
echo Unknown option: %~1 1>&2
exit /b 1
:argsdone

if "%WARDEN%"=="1" goto :warden

docker compose down
if errorlevel 1 exit /b %errorlevel%

docker compose pull
if errorlevel 1 exit /b %errorlevel%

docker compose up -d
if errorlevel 1 exit /b %errorlevel%

docker ps -a

endlocal
exit /b 0

:warden
rem Pull first, so a failed pull leaves the running stack untouched. `ps -a` lists the stack's
rem containers, stopped ones included, under the project name compose reads from .env.
docker compose -f compose.warden.yaml pull
if errorlevel 1 exit /b %errorlevel%

docker compose -f compose.warden.yaml down
if errorlevel 1 exit /b %errorlevel%

docker compose -f compose.warden.yaml up -d
if errorlevel 1 exit /b %errorlevel%

docker compose -f compose.warden.yaml ps -a

endlocal
exit /b 0

:usage
echo Usage: update.bat [--warden]
echo   --warden  update the Warden stack (compose.warden.yaml) instead of compose.yaml
exit /b 0
