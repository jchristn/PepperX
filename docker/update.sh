#!/usr/bin/env bash
#
# Pull the latest published images and restart a stack on them.
#
#   ./update.sh            the scale-out stack (compose.yaml)
#   ./update.sh --single   the single-node stack (compose.single.yaml)
#   ./update.sh --memory   the Memory-mode stack (compose.memory.yaml); its data is lost, as on every restart
#   ./update.sh --warden   the Warden stack (compose.warden.yaml)
#
# The images are pulled first, so a failed pull leaves the running stack as it is. Volumes survive:
# `docker compose down` without -v keeps the metadata and every storage node's data. Use factory/reset.sh
# when you actually want the data gone. To restart without downtime instead, see docker/README.md.
#
# This is for images from a registry. A stack running images you built yourself (for example
# PEPPERX_VERSION=local) has nothing to pull: rebuild them with the `docker build` commands in
# docker/README.md, then run `docker compose up -d` (with -f and the stack's file for the other stacks).
#
set -euo pipefail

FILE=""
pick() {
  if [ -n "$FILE" ]; then
    echo "--single, --memory, and --warden name different stacks; pass one of them." >&2
    exit 1
  fi
  FILE="$1"
}
for arg in "$@"; do
  case "$arg" in
    --single) pick compose.single.yaml ;;
    --memory) pick compose.memory.yaml ;;
    --warden) pick compose.warden.yaml ;;
    -h|--help) sed -n '2,17p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown option: $arg" >&2; exit 1 ;;
  esac
done

cd "$(dirname "${BASH_SOURCE[0]}")"

COMPOSE=(docker compose)
SECTION="Running a local build"
if [ -n "$FILE" ]; then COMPOSE=(docker compose -f "$FILE"); fi
if [ "$FILE" = "compose.warden.yaml" ]; then SECTION="Warden images"; fi

# Pull, or explain why not and stop. Pulling an image that was built here fails with "pull access denied":
# say how a local build is updated instead.
if ! "${COMPOSE[@]}" pull; then
  local_images=()
  while IFS= read -r image; do
    [ -n "$image" ] || continue
    # The build commands in docker/README.md name their images pepperx-server and so on, with no account.
    case "$image" in
      pepperx-* | *:local) local_images+=("$image") ;;
    esac
  done < <("${COMPOSE[@]}" config --images 2>/dev/null | sort -u || true)
  echo >&2
  echo "The pull failed; the stack was not changed." >&2
  if [ "${#local_images[@]}" -gt 0 ]; then
    echo "These images are local builds, not registry images: ${local_images[*]}" >&2
    echo "update.sh only updates registry images. To update a local build, rebuild its images with the" >&2
    echo "docker build commands in docker/README.md (${SECTION}), then run:" >&2
    echo "  ${COMPOSE[*]} up -d" >&2
  fi
  exit 1
fi

"${COMPOSE[@]}" down
"${COMPOSE[@]}" up -d
# The stack's containers, stopped ones included, under the project name compose reads from .env.
"${COMPOSE[@]}" ps -a
