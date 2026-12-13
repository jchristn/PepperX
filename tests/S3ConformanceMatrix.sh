#!/usr/bin/env bash
#=============================================================================
# S3ConformanceMatrix.sh - the S3 client conformance matrix (S3_IMPROVEMENTS_PLAN.md
# S26): every real S3 client against a node and through PepperX.Warden, with
# one summary.
#
# Usage:
#   tests/S3ConformanceMatrix.sh [options]
#
# Runs tests/s3-conformance/s3_conformance_matrix.py with the arguments given;
# --help lists them. With none it builds the node and Warden (Release), starts
# a Memory node, a Durable node (when PostgreSQL answers on PEPPERX_TEST_DB_*,
# default 127.0.0.1:5433), and a Warden in front of a node, runs the
# reference-probe gate on each node, builds the shared fixtures (a 3 GiB
# object and 1,005 buckets), runs every client, and stops what it started.
# Examples:
#   tests/S3ConformanceMatrix.sh --stacks memory --large-gib 0
#   tests/S3ConformanceMatrix.sh --stacks node --node-endpoint http://127.0.0.1:8001
#
# Needs python3 (3.10 or later); see the Python script for the rest. Exits 0
# when everything passed, 1 otherwise, 2 on bad arguments.
#=============================================================================
set -u
PYTHON="${PYTHON:-python3}"
if ! command -v "$PYTHON" >/dev/null 2>&1; then
  echo "python3 is required (set PYTHON to use another interpreter)." >&2
  exit 2
fi
exec "$PYTHON" "$(cd "$(dirname "$0")" && pwd)/s3-conformance/s3_conformance_matrix.py" "$@"
