#!/usr/bin/env bash
#
# Pull the latest published images and restart the stack on them.
#
# Volumes survive: `docker compose down` without -v keeps postgres-data and extent-data, so this
# updates the running version without touching stored objects. Use factory/reset.sh when you
# actually want the data gone. For an update without downtime, pull and then run
# switchboard/rolling-restart.sh instead (docs/OPERATIONS.md, "Upgrading").
#
set -euo pipefail
cd "$(dirname "${BASH_SOURCE[0]}")"
docker compose down
docker compose pull
docker compose up -d
docker compose ps
