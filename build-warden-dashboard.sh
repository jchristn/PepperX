#!/usr/bin/env bash
set -euo pipefail

if [ $# -lt 1 ] || [ -z "$1" ]; then
    echo "Usage: build-warden-dashboard.sh [version-tag]"
    echo "Example: build-warden-dashboard.sh v0.2.0"
    exit 1
fi

VERSION_TAG="$1"
DOCKER_BUILD_CLOUD_REF="jchristn77/jchristn77"
DOCKER_BUILD_CLOUD_BUILDER="cloud-jchristn77-jchristn77"
IMAGE="jchristn77/pepperx-warden-dashboard"
DOCKERFILE="docker/warden/dashboard/Dockerfile"

cd "$(dirname "$0")"

# The Warden dashboard is WARDEN_PLAN.md W16. Until it ships there is nothing to build; fail clearly so
# build-all.sh stops here instead of publishing a stale or empty image.
if [ ! -f "${DOCKERFILE}" ]; then
    echo "PepperX.Warden Dashboard cannot be built yet: ${DOCKERFILE} does not exist (WARDEN_PLAN.md W16, pending)." >&2
    exit 1
fi

echo "Building PepperX.Warden Dashboard ${VERSION_TAG} with Docker Build Cloud builder ${DOCKER_BUILD_CLOUD_BUILDER}..."
if ! docker buildx inspect "${DOCKER_BUILD_CLOUD_BUILDER}" >/dev/null 2>&1; then
    echo "Connecting Docker Build Cloud builder ${DOCKER_BUILD_CLOUD_REF}..."
    docker buildx create --driver cloud "${DOCKER_BUILD_CLOUD_REF}" >/dev/null
fi

# The build context is the repository root, like the PepperX dashboard's.
docker buildx build \
    --builder "${DOCKER_BUILD_CLOUD_BUILDER}" \
    --platform linux/amd64,linux/arm64/v8 \
    -t "${IMAGE}:${VERSION_TAG}" \
    -t "${IMAGE}:latest" \
    -f "${DOCKERFILE}" \
    --push \
    .

# The multi-arch build above pushes to Docker Hub but leaves nothing in the local image store:
# a multi-platform manifest cannot be --load'ed, and a second --load build would invoke the build
# cloud again. Pull the tags we just pushed instead: that hydrates the local store for the current
# platform without a second cloud build.
echo "Updating local image store from registry..."
docker pull "${IMAGE}:${VERSION_TAG}"
docker pull "${IMAGE}:latest"

echo "Done."
