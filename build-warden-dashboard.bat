@echo off
if "%~1"=="" (
    echo Usage: build-warden-dashboard.bat [version-tag]
    echo Example: build-warden-dashboard.bat v0.2.0
    exit /b 1
)

set "VERSION_TAG=%~1"
set "DOCKER_BUILD_CLOUD_REF=jchristn77/jchristn77"
set "DOCKER_BUILD_CLOUD_BUILDER=cloud-jchristn77-jchristn77"
set "DOCKERFILE=docker\warden\dashboard\Dockerfile"

rem The Warden dashboard is WARDEN_PLAN.md W16. Until it ships there is nothing to build; fail clearly so
rem build-all.bat stops here instead of publishing a stale or empty image.
if not exist "%~dp0%DOCKERFILE%" (
    echo PepperX.Warden Dashboard cannot be built yet: %DOCKERFILE% does not exist ^(WARDEN_PLAN.md W16, pending^). 1>&2
    exit /b 1
)

echo Building PepperX.Warden Dashboard %VERSION_TAG% with Docker Build Cloud builder %DOCKER_BUILD_CLOUD_BUILDER%...
docker buildx inspect "%DOCKER_BUILD_CLOUD_BUILDER%" >nul 2>&1
if errorlevel 1 (
    echo Connecting Docker Build Cloud builder %DOCKER_BUILD_CLOUD_REF%...
    docker buildx create --driver cloud "%DOCKER_BUILD_CLOUD_REF%" >nul
    if errorlevel 1 (
        echo Failed to connect Docker Build Cloud builder %DOCKER_BUILD_CLOUD_REF%.
        exit /b %errorlevel%
    )
)

rem The build context is the repository root, like the PepperX dashboard's.
docker buildx build ^
    --builder "%DOCKER_BUILD_CLOUD_BUILDER%" ^
    --platform linux/amd64,linux/arm64/v8 ^
    -t jchristn77/pepperx-warden-dashboard:%VERSION_TAG% ^
    -t jchristn77/pepperx-warden-dashboard:latest ^
    -f docker/warden/dashboard/Dockerfile ^
    --push ^
    .
if errorlevel 1 (
    echo PepperX.Warden Dashboard build failed.
    exit /b %errorlevel%
)

rem The multi-arch build above pushes to Docker Hub but leaves nothing in the local image store:
rem a multi-platform manifest cannot be --load'ed, and a second --load build would invoke the build
rem cloud again. Pull the tags we just pushed instead: that hydrates the local store for the current
rem platform without a second cloud build.
echo Updating local image store from registry...
docker pull jchristn77/pepperx-warden-dashboard:%VERSION_TAG%
if errorlevel 1 (
    echo Failed to pull jchristn77/pepperx-warden-dashboard:%VERSION_TAG% into the local store.
    exit /b %errorlevel%
)
docker pull jchristn77/pepperx-warden-dashboard:latest
if errorlevel 1 (
    echo Failed to pull jchristn77/pepperx-warden-dashboard:latest into the local store.
    exit /b %errorlevel%
)

echo Done.
exit /b 0
