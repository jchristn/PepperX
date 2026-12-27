#!/usr/bin/env sh
#=============================================================================
# run-suite-in-linux.sh - runs Warden's NFS suites inside a Linux .NET SDK
# container, where the RPC-with-TLS cases can run.
#
# RFC 9289 (RPC-with-TLS) requires TLS 1.3, and .NET on macOS does not offer
# TLS 1.3 to SslStream, so the client certificate cases of WardenNfs skip on
# macOS. This script copies src/ and sdk/csharp into a throwaway container
# (OpenSSL, TLS 1.3), builds, and runs the suites there. Nothing is written
# back to the working tree except the results file.
#
# Usage: tests/files/warden-nfs/run-suite-in-linux.sh [suite ...]
#   Default suites: WardenNfs
# Environment:
#   PX_DOCKER_PREFIX  Prefix for the container and the NuGet cache volume.
#                     Default: px-warden-nfs
#   PX_TEST_IMAGE     SDK image. Default: mcr.microsoft.com/dotnet/sdk:10.0
#   PEPPERX_TEST_DB_* Passed on when set, for suites that need PostgreSQL (use
#                     host.docker.internal for a database on this host).
#   PEPPERX_BENCH     Passed on when set: run the measurement suites, such as
#                     WardenStateBench.
#   PX_RESULTS        Results JSON written on the host.
#                     Default: ./warden-nfs-suite-results.json
# Exits with the test run's exit code (0 when every case passed).
#=============================================================================
set -eu

repo_root=$(CDPATH= cd -- "$(dirname -- "$0")/../../.." && pwd)
prefix=${PX_DOCKER_PREFIX:-px-warden-nfs}
image=${PX_TEST_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}
results=${PX_RESULTS:-$(pwd)/warden-nfs-suite-results.json}
name="${prefix}-suite-$$"
volume="${prefix}-nuget"

if [ "$#" -eq 0 ]; then
  set -- WardenNfs
fi
suites=$(echo "$@" | tr ' ' ',')

cleanup() {
  docker rm --force "$name" >/dev/null 2>&1 || true
}
trap cleanup EXIT INT TERM

docker volume create "$volume" >/dev/null
results_dir=$(dirname "$results")
mkdir -p "$results_dir"
results_dir=$(CDPATH= cd -- "$results_dir" && pwd)
results_file=$(basename "$results")

docker run --name "$name" --add-host host.docker.internal:host-gateway \
  --env PEPPERX_TEST_DB_HOST --env PEPPERX_TEST_DB_PORT --env PEPPERX_TEST_DB_USER --env PEPPERX_TEST_DB_PASSWORD --env PEPPERX_TEST_DB_NAME \
  --env PEPPERX_BENCH --env PEPPERX_BENCH_STATE_CALLS \
  --volume "$repo_root/src:/repo/src:ro" \
  --volume "$repo_root/sdk/csharp:/repo/sdk/csharp:ro" \
  --volume "$volume:/root/.nuget/packages" \
  --volume "$results_dir:/results" \
  --env DOTNET_CLI_TELEMETRY_OPTOUT=1 \
  --env DOTNET_NOLOGO=1 \
  "$image" \
  sh -c "mkdir -p /work && cd /repo && tar --exclude='*/bin' --exclude='*/obj' -cf - src sdk/csharp | tar -C /work -xf - \
    && cd /work/src && dotnet build Test.Automated -c Release -v q -nologo \
    && dotnet run --project Test.Automated -c Release --no-build -- --suite $suites --results /results/$results_file"
