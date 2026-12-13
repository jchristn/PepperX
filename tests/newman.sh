#!/usr/bin/env bash
#=============================================================================
# newman.sh - runs the PepperX Postman collections with Newman: the node
# collection against a running node, the Warden collection against a running
# Warden, or both, and exits non-zero when any request or assertion fails.
#
# Usage:
#   tests/newman.sh <baseUrl> [options] [-- newman arguments]
#   tests/newman.sh --warden URL [warden options] [-- newman arguments]
#   tests/newman.sh <baseUrl> [options] --warden URL [warden options]
#
# Arguments:
#   baseUrl                  REST endpoint of the node under test, for example
#                            http://localhost:8000. Durable or Memory mode; the
#                            collection asks the node which and picks its
#                            expectations (Durable-only requests are skipped
#                            on a Memory node). Leave it out to run only the
#                            Warden collection.
#
# Options (node collection):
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
#
# Options (Warden collection):
#   --warden URL             Warden's management endpoint, for example
#                            http://localhost:9000: run the Warden collection.
#   --warden-rest-endpoint URL  Warden's REST data port. Default: the
#                            management port - 1000 (9000 -> 8000).
#   --warden-s3-endpoint URL    Warden's S3 data port. Default: the management
#                            port - 999 (9000 -> 8001).
#   --warden-password PW     The bootstrap administrator's password. Default:
#                            the environment file's (password).
#   --warden-api-key KEY     One of Warden's auth.adminApiKeys, for the API key
#                            requests. Default: none (those requests fail).
#   --help                   Show this help.
#
# Everything after -- goes to newman unchanged (for example --reporters cli,json),
# on each run. The script starts nothing: start the node(s) and Warden first.
# Newman comes from PATH, or from npx (newman 6) when it is not installed.
#=============================================================================
set -u

usage() { sed -n '2,49p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }

[ $# -ge 1 ] || usage
BASE_URL=""
case "$1" in
  --help|-h) usage ;;
  --warden) ;;
  -*) echo "First argument must be the base URL (or --warden)." >&2; usage ;;
  *) BASE_URL="${1%/}"; shift ;;
esac

MEMORY_URL=""
S3_URL=""
CONTAINER="newman-$(date +%s)-$$"
ALLOW_RESTART="false"
FOLDERS=()
EXTRA=()
WARDEN_URL=""
WARDEN_REST_URL=""
WARDEN_S3_URL=""
WARDEN_PASSWORD=""
WARDEN_API_KEY=""

while [ $# -gt 0 ]; do
  case "$1" in
    --memory-endpoint) MEMORY_URL="${2%/}"; shift 2 ;;
    --s3-endpoint)     S3_URL="${2%/}"; shift 2 ;;
    --container)       CONTAINER="$2"; shift 2 ;;
    --folder)          FOLDERS+=(--folder "$2"); shift 2 ;;
    --allow-restart)   ALLOW_RESTART="true"; shift ;;
    --warden)          WARDEN_URL="${2%/}"; shift 2 ;;
    --warden-rest-endpoint) WARDEN_REST_URL="${2%/}"; shift 2 ;;
    --warden-s3-endpoint)   WARDEN_S3_URL="${2%/}"; shift 2 ;;
    --warden-password) WARDEN_PASSWORD="$2"; shift 2 ;;
    --warden-api-key)  WARDEN_API_KEY="$2"; shift 2 ;;
    --help|-h)         usage ;;
    --)                shift; EXTRA=("$@"); break ;;
    *) echo "Unknown argument: $1" >&2; usage ;;
  esac
done

[ -n "$BASE_URL" ] || [ -n "$WARDEN_URL" ] || usage

# offset_port URL DELTA: the URL with its port moved by DELTA, or empty.
offset_port() {
  if [[ "$1" =~ ^(https?://[^/:]+):([0-9]+)$ ]]; then
    echo "${BASH_REMATCH[1]}:$(( BASH_REMATCH[2] + $2 ))"
  fi
}

ROOT="$(cd "$(dirname "$0")/.." && pwd)"

if command -v newman >/dev/null 2>&1; then
  NEWMAN=(newman)
elif command -v npx >/dev/null 2>&1; then
  NEWMAN=(npx --yes newman@6)
else
  echo "Newman is not installed and npx is not available (install Node.js, then npm install -g newman)." >&2
  exit 2
fi

FAILED=0

if [ -n "$BASE_URL" ]; then
  if [ -z "$S3_URL" ]; then
    S3_URL="$(offset_port "$BASE_URL" 1)"
    [ -n "$S3_URL" ] || { echo "Cannot derive the S3 endpoint from $BASE_URL; pass --s3-endpoint." >&2; exit 2; }
  fi

  COLLECTION="$ROOT/postman/PepperX.postman_collection.json"
  [ -f "$COLLECTION" ] || { echo "Collection not found: $COLLECTION" >&2; exit 2; }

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
    echo "Newman reported failures in the node collection (exit $STATUS)." >&2
    FAILED=1
  fi
fi

if [ -n "$WARDEN_URL" ]; then
  [ -n "$WARDEN_REST_URL" ] || WARDEN_REST_URL="$(offset_port "$WARDEN_URL" -1000)"
  [ -n "$WARDEN_S3_URL" ] || WARDEN_S3_URL="$(offset_port "$WARDEN_URL" -999)"
  if [ -z "$WARDEN_REST_URL" ] || [ -z "$WARDEN_S3_URL" ]; then
    echo "Cannot derive Warden's data ports from $WARDEN_URL; pass --warden-rest-endpoint and --warden-s3-endpoint." >&2
    exit 2
  fi

  WCOLLECTION="$ROOT/postman/PepperX.Warden.postman_collection.json"
  WENVIRONMENT="$ROOT/postman/PepperX.Warden.postman_environment.json"
  [ -f "$WCOLLECTION" ] || { echo "Collection not found: $WCOLLECTION" >&2; exit 2; }

  if ! curl -sf -o /dev/null "$WARDEN_URL/v1.0/api/health"; then
    echo "No Warden answers at $WARDEN_URL." >&2
    exit 2
  fi

  WARGS=(--env-var "baseUrl=$WARDEN_URL" --env-var "restUrl=$WARDEN_REST_URL" --env-var "s3Url=$WARDEN_S3_URL")
  [ -z "$WARDEN_PASSWORD" ] || WARGS+=(--env-var "adminPassword=$WARDEN_PASSWORD")
  [ -z "$WARDEN_API_KEY" ] || WARGS+=(--env-var "adminApiKey=$WARDEN_API_KEY")

  echo "Newman: Warden $WARDEN_URL (REST $WARDEN_REST_URL, S3 $WARDEN_S3_URL)"

  "${NEWMAN[@]}" run "$WCOLLECTION" -e "$WENVIRONMENT" "${WARGS[@]}" ${EXTRA[@]+"${EXTRA[@]}"}
  STATUS=$?
  if [ $STATUS -ne 0 ]; then
    echo "Newman reported failures in the Warden collection (exit $STATUS)." >&2
    FAILED=1
  fi
fi

if [ $FAILED -ne 0 ]; then
  exit 1
fi
echo "Newman: all requests and assertions passed."
exit 0
