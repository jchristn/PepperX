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
# This is for images from a registry. A stack running images you built yourself (for example
# WARDEN_VERSION=local) has nothing to pull: rebuild them with the `docker build` commands in
# docker/README.md, then run `docker compose up -d` (with -f compose.warden.yaml for Warden).
#
set -euo pipefail

WARDEN=0
for arg in "$@"; do
  case "$arg" in
    --warden) WARDEN=1 ;;
    -h|--help) sed -n '2,15p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown option: $arg" >&2; exit 1 ;;
  esac
done

cd "$(dirname "${BASH_SOURCE[0]}")"

# Pull, or explain why not and stop. A locally built image has no registry digest (or a "local"
# tag), and pulling it fails with "pull access denied": say how a local build is updated instead.
pull() {
  if "${COMPOSE[@]}" pull; then
    return 0
  fi
  local image digests
  local local_images=()
  while IFS= read -r image; do
    [ -n "$image" ] || continue
    digests="$(docker image inspect --format '{{len .RepoDigests}}' "$image" 2>/dev/null || true)"
    if [ "$digests" = "0" ] || [ "${image##*:}" = "local" ]; then
      local_images+=("$image")
    fi
  done < <("${COMPOSE[@]}" config --images 2>/dev/null || true)
  echo >&2
  if [ "$WARDEN" -eq 1 ]; then
    echo "The pull failed; the stack was not changed." >&2
  else
    echo "The pull failed; the stack is stopped (start it again with: docker compose up -d)." >&2
  fi
  if [ "${#local_images[@]}" -gt 0 ]; then
    echo "These images are local builds, not registry images: ${local_images[*]}" >&2
    echo "update.sh only updates registry images. To update a local build, rebuild its images with the" >&2
    if [ "$WARDEN" -eq 1 ]; then
      echo "docker build commands in docker/README.md (PepperX.Warden, Images), then run:" >&2
    else
      echo "docker build commands in docker/README.md (Running a local build), then run:" >&2
    fi
    echo "  ${COMPOSE[*]} up -d" >&2
  fi
  exit 1
}

if [ "$WARDEN" -eq 1 ]; then
  # Pull first, so a failed pull leaves the running stack untouched. `ps -a` lists the stack's
  # containers, stopped ones included, under the project name compose reads from .env.
  COMPOSE=(docker compose -f compose.warden.yaml)
  pull
  "${COMPOSE[@]}" down
  "${COMPOSE[@]}" up -d
  "${COMPOSE[@]}" ps -a
else
  COMPOSE=(docker compose)
  docker compose down
  pull
  docker compose up -d
  docker compose ps
fi
