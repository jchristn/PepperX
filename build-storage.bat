@echo off
if "%~1"=="" (
    echo Usage: build-storage.bat [version-tag]
    echo Example: build-storage.bat v0.5.0
    exit /b 1
)

set "VERSION_TAG=%~1"
set "DOCKER_BUILD_CLOUD_REF=jchristn77/jchristn77"
set "DOCKER_BUILD_CLOUD_BUILDER=cloud-jchristn77-jchristn77"

echo Building PepperX storage node %VERSION_TAG% with Docker Build Cloud builder %DOCKER_BUILD_CLOUD_BUILDER%...
docker buildx inspect "%DOCKER_BUILD_CLOUD_BUILDER%" >nul 2>&1
if errorlevel 1 (
    echo Connecting Docker Build Cloud builder %DOCKER_BUILD_CLOUD_REF%...
    docker buildx create --driver cloud "%DOCKER_BUILD_CLOUD_REF%" >nul
    if errorlevel 1 (
        echo Failed to connect Docker Build Cloud builder %DOCKER_BUILD_CLOUD_REF%.
        exit /b %errorlevel%
    )
)

rem The build context is the repository root, not docker/storage: the Dockerfile copies src/. .dockerignore keeps the uploaded context small.
docker buildx build ^
    --builder "%DOCKER_BUILD_CLOUD_BUILDER%" ^
    --platform linux/amd64,linux/arm64/v8 ^
    -t jchristn77/pepperx-storage:%VERSION_TAG% ^
    -t jchristn77/pepperx-storage:latest ^
    -f docker/storage/Dockerfile ^
    --push ^
    .
if errorlevel 1 (
    echo PepperX storage node build failed.
    exit /b %errorlevel%
)

rem The multi-arch build above pushes to Docker Hub but leaves nothing in the local image store:
rem a multi-platform manifest cannot be --load'ed, and a second --load build would invoke the build
rem cloud again. Pull the tags we just pushed instead -- that hydrates the local store for the current
rem platform without a second cloud build.
echo Updating local image store from registry...
docker pull jchristn77/pepperx-storage:%VERSION_TAG%
if errorlevel 1 (
    echo Failed to pull jchristn77/pepperx-storage:%VERSION_TAG% into the local store.
    exit /b %errorlevel%
)
docker pull jchristn77/pepperx-storage:latest
if errorlevel 1 (
    echo Failed to pull jchristn77/pepperx-storage:latest into the local store.
    exit /b %errorlevel%
)

echo Done.
exit /b 0
