@echo off
if "%~1"=="" (
    echo Usage: build-all.bat [version-tag]
    echo Example: build-all.bat v0.2.0
    exit /b 1
)

set "VERSION_TAG=%~1"
set "DOCKER_BUILD_CLOUD_BUILDER=cloud-jchristn77-jchristn77"

pushd "%~dp0" >nul
if errorlevel 1 exit /b 1

echo Using Docker Build Cloud builder %DOCKER_BUILD_CLOUD_BUILDER%.

rem Called by full path, not by bare name: when NoDefaultCurrentDirectoryInExePath is set -- which
rem Git Bash and some CI shells do -- cmd will not search the current directory, and a bare
rem `call build-dashboard.bat` fails with "not recognized" even after the pushd above.
call "%~dp0build-dashboard.bat" "%VERSION_TAG%"
if errorlevel 1 (
    popd
    exit /b %errorlevel%
)

call "%~dp0build-server.bat" "%VERSION_TAG%"
if errorlevel 1 (
    popd
    exit /b %errorlevel%
)

call "%~dp0build-warden.bat" "%VERSION_TAG%"
if errorlevel 1 (
    popd
    exit /b %errorlevel%
)

rem The Warden dashboard (WARDEN_PLAN.md W16) has no Dockerfile until it ships. Skip it until then rather
rem than fail the release of everything else; build-warden-dashboard.bat on its own still fails clearly.
if not exist "%~dp0docker\warden\dashboard\Dockerfile" goto :skipwardendashboard
call "%~dp0build-warden-dashboard.bat" "%VERSION_TAG%"
if errorlevel 1 (
    popd
    exit /b %errorlevel%
)
goto :wardendashboarddone
:skipwardendashboard
echo Skipping PepperX.Warden Dashboard: docker\warden\dashboard\Dockerfile does not exist yet ^(WARDEN_PLAN.md W16^).
:wardendashboarddone

popd
echo Done.
exit /b 0
