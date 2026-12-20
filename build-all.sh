#!/usr/bin/env bash
set -euo pipefail

if [ $# -lt 1 ] || [ -z "$1" ]; then
    echo "Usage: build-all.sh [version-tag]"
    echo "Example: build-all.sh v0.5.0"
    exit 1
fi

VERSION_TAG="$1"
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"

echo "Using Docker Build Cloud builder cloud-jchristn77-jchristn77."

"${SCRIPT_DIR}/build-dashboard.sh" "${VERSION_TAG}"
"${SCRIPT_DIR}/build-server.sh" "${VERSION_TAG}"
"${SCRIPT_DIR}/build-storage.sh" "${VERSION_TAG}"
"${SCRIPT_DIR}/build-warden.sh" "${VERSION_TAG}"
"${SCRIPT_DIR}/build-warden-dashboard.sh" "${VERSION_TAG}"

echo "Done."
