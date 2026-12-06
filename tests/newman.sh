#!/usr/bin/env bash
#=============================================================================
# newman.sh - runs the PepperX Postman collection against a running node with
# Newman and exits non-zero when any request or assertion fails.
#
# Usage:
#   tests/newman.sh <baseUrl> [options] [-- newman arguments]
#
# Arguments:
#   baseUrl                  REST endpoint of the node under test, for example
#                            http://localhost:8000. Durable or Memory mode; the
#                            collection asks the node which and picks its
#                            expectations (Durable-only requests are skipped
#                            on a Memory node).
#
# Options:
#   --memory-endpoint URL    REST endpoint of a Memory-mode node for the
#                            Memory mode folder and the backup refusal. Default:
#                            none (baseUrl is used when it is a Memory node,
#                            otherwise those requests are skipped).
#   --s3-endpoint URL        S3 endpoint. Default: baseUrl with its port + 1.
#   --container NAME         Container the run creates and deletes. Default:
#                            newman-<time>-<pid>. Never point it at a
#                            container you care about.
#   --folder NAME            Run only this folder (repeatable), for example
#                            --folder "Data types".
#   --allow-restart          Let "Restart with confirmation" end the Memory node.
#   --help                   Show this help.
#
# Everything after -- goes to newman unchanged (for example --reporters cli,json).
# The script starts nothing: start the node(s) first. Newman comes from PATH, or
# from npx (newman 6) when it is not installed.
#=============================================================================
set -u

usage() { sed -n '2,32p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }

[ $# -ge 1 ] || usage
case "$1" in --help|-h) usage ;; -*) echo "First argument must be the base URL." >&2; usage ;; esac

BASE_URL="${1%/}"; shift
MEMORY_URL=""
S3_URL=""
CONTAINER="newman-$(date +%s)-$$"
ALLOW_RESTART="false"
FOLDERS=()
EXTRA=()

while [ $# -gt 0 ]; do
  case "$1" in
    --memory-endpoint) MEMORY_URL="${2%/}"; shift 2 ;;
    --s3-endpoint)     S3_URL="${2%/}"; shift 2 ;;
    --container)       CONTAINER="$2"; shift 2 ;;
    --folder)          FOLDERS+=(--folder "$2"); shift 2 ;;
    --allow-restart)   ALLOW_RESTART="true"; shift ;;
    --help|-h)         usage ;;
    --)                shift; EXTRA=("$@"); break ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done

if [ -z "$S3_URL" ]; then
  if [[ "$BASE_URL" =~ ^(https?://[^/:]+):([0-9]+)$ ]]; then
    S3_URL="${BASH_REMATCH[1]}:$(( BASH_REMATCH[2] + 1 ))"
  else
    echo "Cannot derive the S3 endpoint from $BASE_URL; pass --s3-endpoint." >&2
    exit 2
  fi
fi

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
COLLECTION="$ROOT/postman/PepperX.postman_collection.json"
[ -f "$COLLECTION" ] || { echo "Collection not found: $COLLECTION" >&2; exit 2; }

if command -v newman >/dev/null 2>&1; then
  NEWMAN=(newman)
elif command -v npx >/dev/null 2>&1; then
  NEWMAN=(npx --yes newman@6)
else
  echo "Newman is not installed and npx is not available (install Node.js, then npm install -g newman)." >&2
  exit 2
fi

if ! curl -sf -o /dev/null "$BASE_URL/"; then
  echo "No PepperX node answers at $BASE_URL." >&2
  exit 2
fi

echo "Newman: $BASE_URL (S3 $S3_URL, Memory ${MEMORY_URL:-none}), container $CONTAINER"

"${NEWMAN[@]}" run "$COLLECTION" \
  --env-var "baseUrl=$BASE_URL" \
  --env-var "s3BaseUrl=$S3_URL" \
  --env-var "memoryBaseUrl=$MEMORY_URL" \
  --env-var "container=$CONTAINER" \
  --env-var "objectKey=metrics/cpu.json" \
  --env-var "allowRestart=$ALLOW_RESTART" \
  ${FOLDERS[@]+"${FOLDERS[@]}"} \
  ${EXTRA[@]+"${EXTRA[@]}"}
STATUS=$?

if [ $STATUS -ne 0 ]; then
  echo "Newman reported failures (exit $STATUS)." >&2
  exit 1
fi
echo "Newman: all requests and assertions passed."
exit 0
