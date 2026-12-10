@echo off
setlocal EnableDelayedExpansion

rem Pull the latest published images and restart the stack on them.
rem
rem   update.bat            the highly available stack (compose.yaml)
rem   update.bat --warden   the Warden stack (compose.warden.yaml)
rem
rem Volumes survive: `docker compose down` without -v keeps postgres-data and extent-data, so this
rem updates the running version without touching stored objects. Use factory\reset.bat when you
rem actually want the data gone.
rem
rem This is for images from a registry. A stack running images you built yourself (for example
rem WARDEN_VERSION=local) has nothing to pull: rebuild them with the `docker build` commands in
rem docker\README.md, then run `docker compose up -d` (with -f compose.warden.yaml for Warden).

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
if errorlevel 1 (
    set "HINT_COMPOSE=docker compose"
    set "HINT_SECTION=Running a local build"
    set "HINT_STATE=The pull failed; the stack is stopped. Start it again with: docker compose up -d"
    goto :pullfailed
)

docker compose up -d
if errorlevel 1 exit /b %errorlevel%

docker ps -a

endlocal
exit /b 0

:warden
rem Pull first, so a failed pull leaves the running stack untouched. `ps -a` lists the stack's
rem containers, stopped ones included, under the project name compose reads from .env.
docker compose -f compose.warden.yaml pull
if errorlevel 1 (
    set "HINT_COMPOSE=docker compose -f compose.warden.yaml"
    set "HINT_SECTION=PepperX.Warden, Images"
    set "HINT_STATE=The pull failed; the stack was not changed."
    goto :pullfailed
)

docker compose -f compose.warden.yaml down
if errorlevel 1 exit /b %errorlevel%

docker compose -f compose.warden.yaml up -d
if errorlevel 1 exit /b %errorlevel%

docker compose -f compose.warden.yaml ps -a

endlocal
exit /b 0

:pullfailed
rem A locally built image has no registry digest (or a "local" tag), and pulling it fails with
rem "pull access denied": say how a local build is updated instead.
set "LOCAL_IMAGES="
for /f "usebackq delims=" %%I in (`%HINT_COMPOSE% config --images 2^>NUL`) do (
    set "IMAGE=%%I"
    set "DIGESTS="
    for /f "usebackq delims=" %%D in (`docker image inspect --format "{{len .RepoDigests}}" %%I 2^>NUL`) do set "DIGESTS=%%D"
    set "ISLOCAL=0"
    if "!DIGESTS!"=="0" set "ISLOCAL=1"
    if /I "!IMAGE:~-6!"==":local" set "ISLOCAL=1"
    if "!ISLOCAL!"=="1" set "LOCAL_IMAGES=!LOCAL_IMAGES! %%I"
)
echo. 1>&2
echo %HINT_STATE% 1>&2
if not defined LOCAL_IMAGES exit /b 1
echo These images are local builds, not registry images:!LOCAL_IMAGES! 1>&2
echo update.bat only updates registry images. To update a local build, rebuild its images with the 1>&2
echo docker build commands in docker\README.md, section "%HINT_SECTION%", then run: 1>&2
echo   %HINT_COMPOSE% up -d 1>&2
exit /b 1

:usage
echo Usage: update.bat [--warden]
echo   --warden  update the Warden stack (compose.warden.yaml) instead of compose.yaml
exit /b 0
