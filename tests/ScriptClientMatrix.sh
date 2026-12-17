#!/usr/bin/env bash
#=============================================================================
# ScriptClientMatrix.sh - the client libraries that use Lua scripts (redis-py,
# ioredis, BullMQ, node-redlock, StackExchange.Redis, DistributedLock.Redis,
# asynq, Sidekiq, Redisson) against one or more servers, with one summary.
#
# Usage:
#   tests/ScriptClientMatrix.sh --target NAME=[USER@]HOST:PORT[,HOST:PORT] [options]
#
# Runs tests/script-matrix/script_client_matrix.py with the arguments given;
# --help lists them. Needs python3 (3.10 or later) and Docker. Exits 0 when
# everything passed, 1 otherwise, 2 on bad arguments.
#=============================================================================
set -u
PYTHON="${PYTHON:-python3}"
if ! command -v "$PYTHON" >/dev/null 2>&1; then
  echo "python3 is required (set PYTHON to use another interpreter)." >&2
  exit 2
fi
exec "$PYTHON" "$(cd "$(dirname "$0")" && pwd)/script-matrix/script_client_matrix.py" "$@"
