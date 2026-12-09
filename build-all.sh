#!/usr/bin/env bash
set -euo pipefail

if [ $# -lt 1 ] || [ -z "$1" ]; then
    echo "Usage: build-all.sh [version-tag]"
    echo "Example: build-all.sh v0.2.0"
    exit 1
fi

VERSION_TAG="$1"
SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"

echo "Using Docker Build Cloud builder cloud-jchristn77-jchristn77."

"${SCRIPT_DIR}/build-dashboard.sh" "${VERSION_TAG}"
"${SCRIPT_DIR}/build-server.sh" "${VERSION_TAG}"
"${SCRIPT_DIR}/build-warden.sh" "${VERSION_TAG}"

# The Warden dashboard (WARDEN_PLAN.md W16) has no Dockerfile until it ships. Skip it until then rather
# than fail the release of everything else; build-warden-dashboard.sh on its own still fails clearly.
if [ -f "${SCRIPT_DIR}/docker/warden/dashboard/Dockerfile" ]; then
    "${SCRIPT_DIR}/build-warden-dashboard.sh" "${VERSION_TAG}"
else
    echo "Skipping PepperX.Warden Dashboard: docker/warden/dashboard/Dockerfile does not exist yet (WARDEN_PLAN.md W16)."
fi

echo "Done."
