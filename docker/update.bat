@echo off
setlocal EnableDelayedExpansion

rem Pull the latest published images and restart a stack on them.
rem
rem   update.bat            the scale-out stack (compose.yaml)
rem   update.bat --single   the single-node stack (compose.single.yaml)
rem   update.bat --memory   the Memory-mode stack (compose.memory.yaml); its data is lost, as on every restart
rem   update.bat --warden   the Warden stack (compose.warden.yaml)
rem
rem The images are pulled first, so a failed pull leaves the running stack as it is. Volumes survive:
rem `docker compose down` without -v keeps the metadata and every storage node's data. Use
rem factory\reset.bat when you actually want the data gone.
rem
rem This is for images from a registry. A stack running images you built yourself (for example
rem PEPPERX_VERSION=local) has nothing to pull: rebuild them with the `docker build` commands in
rem docker\README.md, then run `docker compose up -d` (with -f and the stack's file for the other stacks).

cd /d "%~dp0"

set "FILE="
set "PICKED=0"
:args
if "%~1"=="" goto :argsdone
if /I "%~1"=="--single" (set "FILE=compose.single.yaml" & set /a PICKED+=1 & shift & goto :args)
if /I "%~1"=="--memory" (set "FILE=compose.memory.yaml" & set /a PICKED+=1 & shift & goto :args)
if /I "%~1"=="--warden" (set "FILE=compose.warden.yaml" & set /a PICKED+=1 & shift & goto :args)
if /I "%~1"=="-h" goto :usage
if /I "%~1"=="--help" goto :usage
echo Unknown option: %~1 1>&2
exit /b 1
:argsdone
if %PICKED% GTR 1 (
    echo --single, --memory, and --warden name different stacks; pass one of them. 1>&2
    exit /b 1
)

set "COMPOSE=docker compose"
set "SECTION=Running a local build"
if defined FILE set "COMPOSE=docker compose -f %FILE%"
if "%FILE%"=="compose.warden.yaml" set "SECTION=Warden images"

%COMPOSE% pull
if errorlevel 1 goto :pullfailed

%COMPOSE% down
if errorlevel 1 exit /b 1

%COMPOSE% up -d
if errorlevel 1 exit /b 1

rem The stack's containers, stopped ones included, under the project name compose reads from .env.
%COMPOSE% ps -a

endlocal
exit /b 0

:pullfailed
rem Pulling an image that was built here fails with "pull access denied": say how a local build is updated
rem instead. The build commands in docker\README.md name their images pepperx-server and so on, with no account.
set "LOCAL_IMAGES="
for /f "usebackq delims=" %%I in (`%COMPOSE% config --images 2^>NUL`) do (
    set "IMAGE=%%I"
    set "ISLOCAL=0"
    if /I "!IMAGE:~0,8!"=="pepperx-" set "ISLOCAL=1"
    if /I "!IMAGE:~-6!"==":local" set "ISLOCAL=1"
    if "!ISLOCAL!"=="1" set "LOCAL_IMAGES=!LOCAL_IMAGES! %%I"
)
echo. 1>&2
echo The pull failed; the stack was not changed. 1>&2
if not defined LOCAL_IMAGES exit /b 1
echo These images are local builds, not registry images:!LOCAL_IMAGES! 1>&2
echo update.bat only updates registry images. To update a local build, rebuild its images with the 1>&2
echo docker build commands in docker\README.md, section "%SECTION%", then run: 1>&2
echo   %COMPOSE% up -d 1>&2
exit /b 1

:usage
echo Usage: update.bat [--single ^| --memory ^| --warden]
echo   no option  update the scale-out stack (compose.yaml)
echo   --single   update the single-node stack (compose.single.yaml)
echo   --memory   update the Memory-mode stack (compose.memory.yaml); its data is lost, as on every restart
echo   --warden   update the Warden stack (compose.warden.yaml)
exit /b 0
