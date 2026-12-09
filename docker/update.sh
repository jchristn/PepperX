#!/usr/bin/env bash
#
# Pull the latest published images and restart the stack on them.
#
#   ./update.sh            the highly available stack (compose.yaml)
#   ./update.sh --warden   the Warden stack (compose.warden.yaml)
#
# Volumes survive: `docker compose down` without -v keeps postgres-data and extent-data, so this
# updates the running version without touching stored objects. Use factory/reset.sh when you
# actually want the data gone. For an update without downtime, pull and then run
# switchboard/rolling-restart.sh instead (docs/OPERATIONS.md, "Upgrading").
#
set -euo pipefail

WARDEN=0
for arg in "$@"; do
  case "$arg" in
    --warden) WARDEN=1 ;;
    -h|--help) sed -n '2,11p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown option: $arg" >&2; exit 1 ;;
  esac
done

cd "$(dirname "${BASH_SOURCE[0]}")"

if [ "$WARDEN" -eq 1 ]; then
  # Pull first, so a failed pull leaves the running stack untouched. `ps -a` lists the stack's
  # containers, stopped ones included, under the project name compose reads from .env.
  COMPOSE=(docker compose -f compose.warden.yaml)
  "${COMPOSE[@]}" pull
  "${COMPOSE[@]}" down
  "${COMPOSE[@]}" up -d
  "${COMPOSE[@]}" ps -a
else
  docker compose down
  docker compose pull
  docker compose up -d
  docker compose ps
fi
