#!/usr/bin/env bash
set -euo pipefail

if [ $# -lt 1 ] || [ -z "$1" ]; then
    echo "Usage: build-server.sh [version-tag]"
    echo "Example: build-server.sh v0.1.0"
    exit 1
fi

VERSION_TAG="$1"
DOCKER_BUILD_CLOUD_REF="jchristn77/jchristn77"
DOCKER_BUILD_CLOUD_BUILDER="cloud-jchristn77-jchristn77"
IMAGE="jchristn77/pepperx-server"

cd "$(dirname "$0")"

echo "Building PepperX Server ${VERSION_TAG} with Docker Build Cloud builder ${DOCKER_BUILD_CLOUD_BUILDER}..."
if ! docker buildx inspect "${DOCKER_BUILD_CLOUD_BUILDER}" >/dev/null 2>&1; then
    echo "Connecting Docker Build Cloud builder ${DOCKER_BUILD_CLOUD_REF}..."
    docker buildx create --driver cloud "${DOCKER_BUILD_CLOUD_REF}" >/dev/null
fi

# The build context is the repository root, not docker/server: the Dockerfile copies src/ and
# pepperx.json. .dockerignore keeps the uploaded context small.
docker buildx build \
    --builder "${DOCKER_BUILD_CLOUD_BUILDER}" \
    --platform linux/amd64,linux/arm64/v8 \
    -t "${IMAGE}:${VERSION_TAG}" \
    -t "${IMAGE}:latest" \
    -f docker/server/Dockerfile \
    --push \
    .

# The multi-arch build above pushes to Docker Hub but leaves nothing in the local image store:
# a multi-platform manifest cannot be --load'ed, and a second --load build would invoke the build
# cloud again. Pull the tags we just pushed instead -- that hydrates the local store for the current
# platform without a second cloud build.
echo "Updating local image store from registry..."
docker pull "${IMAGE}:${VERSION_TAG}"
docker pull "${IMAGE}:latest"

echo "Done."
