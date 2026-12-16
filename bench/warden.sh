#!/usr/bin/env bash
#
# The Warden benchmark (archive/WARDEN_PLAN.md W19): the same REST, S3, and RESP workloads on four arms of the running
# Warden stack (docker/compose.warden.yaml), from a harness container on the stack's network:
#
#   direct        one PepperX node, no authentication
#   switchboard   a vanilla Switchboard in front of the nodes, configured as compose.yaml's (today's stack)
#   warden        one Warden replica reached directly (RESP with a PROXY v2 header, as the edge sends)
#   edge          the full stack: the edge, both Warden replicas, both nodes
#
# The Warden arms use tenant acme's seed credential. Results go to bench/results/warden-<commit>-<stamp>.json.
#
#   docker/factory/reset.sh --warden          # a seeded stack first
#   bench/warden.sh                           # defaults: 16 workers, 5 s warmup, 15 s measured, 3 runs, 256 MiB
#   bench/warden.sh -- --workload resp-get,resp-pipeline-16 --runs 5
#
# Options before "--":
#   --keep        leave the bench-switchboard running afterwards
#   --tag TEXT    added to the results file name
# Everything after "--" goes to Test.Performance --mode warden (see its --help).
#
# The stack's images come from the WARDEN_* variables, as for compose; set them to the images the stack runs.
# Sized for a Docker VM with about 8 GiB: the large-object workload holds one object of --s3-large-mib in the
# harness at a time.
#
set -euo pipefail

HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/.." && pwd)"
COMPOSE=(docker compose -f "$ROOT/docker/compose.warden.yaml" --profile bench)
PROJECT="${WARDEN_PROJECT_NAME:-pepperx-warden}"
CREDENTIALS="$ROOT/docker/warden/seed/credentials.local.json"

KEEP=0
TAG=""
while [ $# -gt 0 ]; do
  case "$1" in
    --keep) KEEP=1; shift ;;
    --tag) TAG="-$2"; shift 2 ;;
    --) shift; break ;;
    -h|--help) sed -n '2,25p' "${BASH_SOURCE[0]}"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done
HARNESS_ARGS=("$@")

[ -f "$CREDENTIALS" ] || { echo "No $CREDENTIALS: seed the stack first (docker/factory/reset.sh --warden)." >&2; exit 2; }
read -r AK SK < <(python3 -c 'import json,sys; c=[x for x in json.load(open(sys.argv[1]))["tenants"]["acme"]["credentials"] if x["role"]=="seed"][0]; print(c["accessKey"], c["secretKey"])' "$CREDENTIALS")

NODE="${PROJECT}-node-1"
WARDEN="${PROJECT}-warden-1"
EDGE="${PROJECT}-edge"
SWITCHBOARD="${PROJECT}-bench-switchboard"
for c in "$NODE" "$WARDEN" "$EDGE"; do
  docker inspect "$c" >/dev/null 2>&1 || { echo "$c is not running: start the Warden stack first." >&2; exit 2; }
done

cleanup() { [ "$KEEP" -eq 1 ] || "${COMPOSE[@]}" rm -sf bench-switchboard >/dev/null 2>&1 || true; }
trap cleanup EXIT

echo "==> starting the vanilla Switchboard arm"
"${COMPOSE[@]}" up -d --no-deps --wait bench-switchboard

COMMIT="$(git -C "$ROOT" rev-parse --short HEAD)$(git -C "$ROOT" diff --quiet HEAD -- src docker || echo '+dirty')"
STAMP="$(date -u +%Y%m%dT%H%M%SZ)"
OUT="warden-${COMMIT}${TAG}-${STAMP}.json"
IMAGES="$(for c in "$NODE" "$WARDEN" "$EDGE" "$SWITCHBOARD"; do docker inspect -f '{{.Name}}={{.Config.Image}}@{{.Image}}' "$c"; done | tr '\n' ' ')"

# Build the harness inside the container from a copy of src/ (the host's bin/ and obj/ are left alone).
SCRIPT='set -e
mkdir -p /work/src
tar -C /repo/src --exclude=bin --exclude=obj -cf - . | tar -C /work/src -xf -
dotnet build /work/src/Test.Performance/Test.Performance.csproj -c Release -v q -nologo -clp:ErrorsOnly >/dev/null
exec dotnet /work/src/Test.Performance/bin/Release/net10.0/Test.Performance.dll "$@"'

"${COMPOSE[@]}" run --rm --no-deps \
  -e BENCH_COMMIT="$COMMIT" -e BENCH_HOST="$(uname -srm)" -e BENCH_IMAGES="$IMAGES" \
  -e BENCH_DOCKER="$(docker info --format '{{.OperatingSystem}} {{.KernelVersion}} {{.NCPU}} CPUs {{.MemTotal}} bytes')" \
  bench-harness "$SCRIPT" harness \
  --mode warden \
  --arm "name=direct;rest=http://$NODE:8000;s3=http://$NODE:8001;resp=$NODE:6379" \
  --arm "name=switchboard;rest=http://$SWITCHBOARD:8000;s3=http://$SWITCHBOARD:8001;resp=$SWITCHBOARD:6379" \
  --arm "name=warden;rest=http://$WARDEN:8000;s3=http://$WARDEN:8001;resp=$WARDEN:6379;key=$AK;secret=$SK;auth=1;proxy=1" \
  --arm "name=edge;rest=http://$EDGE:8000;s3=http://$EDGE:8001;resp=$EDGE:6379;key=$AK;secret=$SK;auth=1" \
  --connections 16 --warmup 5 --duration 15 --runs 3 --s3-large-mib 256 \
  --results "/results/$OUT" \
  "${HARNESS_ARGS[@]+"${HARNESS_ARGS[@]}"}"

echo "==> results: bench/results/$OUT"
