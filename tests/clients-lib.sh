#!/usr/bin/env bash
#=============================================================================
# clients-lib.sh - shared helpers for the real-client test scripts (D42).
# Sourced, not run: . "$(dirname "$0")/clients-lib.sh"
#
# Tool resolution (px_resolve TOOL), in order:
#   1. PEPPERX_CLIENT_<TOOL>=<path>|docker|off
#   2. the tool on the PATH
#   3. its pinned Docker image from tests/clients.env, when docker answers
#   4. unavailable: PX_REASON names the tool
# TOOL is one of AWS, MC, REDIS_CLI, REDIS_BENCHMARK, CURL, JQ, WEBSOCAT, RCLONE,
# S3CMD.
#
# A Docker run mounts the work directory ($PX_WORK) at /work and runs there,
# so file arguments are always relative paths. On Linux it uses --network host;
# elsewhere a server on 127.0.0.1 or localhost is reached as
# host.docker.internal (px_host rewrites the host). Secrets are passed only
# through the environment: list variable names in PX_DOCKER_ENV and docker
# copies their values (docker run -e NAME), so they never appear on a command
# line.
#
# Exit codes used by every script: 0 all passed, 1 a mismatch, 2 bad
# arguments, 3 a required tool is unavailable.
#=============================================================================

PX_TESTS_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
PX_PASS=0
PX_FAIL=0
PX_FAILURES=()
PX_DOCKER_ENV=()
PX_WORK=""
PX_REASON=""

# --- clients.env ----------------------------------------------------------------
px_load_env() {
  local line key value
  [ -f "$PX_TESTS_DIR/clients.env" ] || return 0
  while IFS= read -r line || [ -n "$line" ]; do
    line="${line%$'\r'}"
    case "$line" in ''|'#'*) continue ;; esac
    key="${line%%=*}"
    value="${line#*=}"
    case "$key" in *[!A-Za-z0-9_]*) continue ;; esac
    printf -v "PXENV_$key" '%s' "$value"
  done < "$PX_TESTS_DIR/clients.env"
}
px_load_env

px_is_linux() { [ "$(uname -s)" = "Linux" ]; }

px_docker_ok() {
  if [ -z "${PX_DOCKER_CHECKED:-}" ]; then
    PX_DOCKER_CHECKED=1
    if command -v docker >/dev/null 2>&1 && docker version --format '{{.Server.Version}}' >/dev/null 2>&1; then
      PX_DOCKER_AVAILABLE=1
    else
      PX_DOCKER_AVAILABLE=0
    fi
  fi
  [ "$PX_DOCKER_AVAILABLE" = "1" ]
}

# Binary name, image variable, and command prefix inside the image.
px_tool_info() {
  case "$1" in
    AWS)             PX_T_BIN=aws;             PX_T_IMAGE="${PXENV_AWS_IMAGE:-}";      PX_T_PREFIX="" ;;
    MC)              PX_T_BIN=mc;              PX_T_IMAGE="${PXENV_MC_IMAGE:-}";       PX_T_PREFIX="" ;;
    REDIS_CLI)       PX_T_BIN=redis-cli;       PX_T_IMAGE="${PXENV_REDIS_IMAGE:-}";    PX_T_PREFIX="redis-cli" ;;
    REDIS_BENCHMARK) PX_T_BIN=redis-benchmark; PX_T_IMAGE="${PXENV_REDIS_IMAGE:-}";    PX_T_PREFIX="redis-benchmark" ;;
    CURL)            PX_T_BIN=curl;            PX_T_IMAGE="${PXENV_CURL_IMAGE:-}";     PX_T_PREFIX="" ;;
    JQ)              PX_T_BIN=jq;              PX_T_IMAGE="${PXENV_JQ_IMAGE:-}";       PX_T_PREFIX="" ;;
    WEBSOCAT)        PX_T_BIN=websocat;        PX_T_IMAGE="${PXENV_WEBSOCAT_IMAGE:-}"; PX_T_PREFIX="" ;;
    RCLONE)          PX_T_BIN=rclone;          PX_T_IMAGE="${PXENV_RCLONE_IMAGE:-}";   PX_T_PREFIX="" ;;
    S3CMD)           PX_T_BIN=s3cmd;           PX_T_IMAGE="${PXENV_S3CMD_IMAGE:-}";    PX_T_PREFIX="" ;;
    *) echo "px_resolve: unknown tool $1" >&2; return 2 ;;
  esac
}

# px_resolve TOOL: sets PX_MODE_<TOOL> (local|docker|off), PX_PATH_<TOOL>, and
# PX_REASON when unavailable. Returns 0 when the tool can run.
px_resolve() {
  local tool="$1" override found
  px_tool_info "$tool" || return 2
  printf -v "PX_IMAGE_$tool" '%s' "$PX_T_IMAGE"
  printf -v "PX_PREFIX_$tool" '%s' "$PX_T_PREFIX"
  override="$(eval "printf '%s' \"\${PEPPERX_CLIENT_$tool:-}\"")"
  case "$override" in
    off|OFF|Off)
      printf -v "PX_MODE_$tool" '%s' off
      PX_REASON="$PX_T_BIN disabled by PEPPERX_CLIENT_$tool=off"
      return 1 ;;
    docker|DOCKER|Docker)
      if px_docker_ok && [ -n "$PX_T_IMAGE" ]; then
        printf -v "PX_MODE_$tool" '%s' docker
        return 0
      fi
      printf -v "PX_MODE_$tool" '%s' off
      PX_REASON="$PX_T_BIN: PEPPERX_CLIENT_$tool=docker but docker is not available"
      return 1 ;;
    '') ;;
    *)
      if [ -x "$override" ]; then
        printf -v "PX_MODE_$tool" '%s' local
        printf -v "PX_PATH_$tool" '%s' "$override"
        return 0
      fi
      printf -v "PX_MODE_$tool" '%s' off
      PX_REASON="$PX_T_BIN: PEPPERX_CLIENT_$tool=$override is not an executable"
      return 1 ;;
  esac
  found="$(command -v "$PX_T_BIN" 2>/dev/null || true)"
  if [ -n "$found" ]; then
    printf -v "PX_MODE_$tool" '%s' local
    printf -v "PX_PATH_$tool" '%s' "$found"
    return 0
  fi
  if [ -n "$PX_T_IMAGE" ] && px_docker_ok; then
    printf -v "PX_MODE_$tool" '%s' docker
    return 0
  fi
  printf -v "PX_MODE_$tool" '%s' off
  PX_REASON="$PX_T_BIN not found on the PATH and docker is not available for $PX_T_IMAGE"
  return 1
}

px_mode() { eval "printf '%s' \"\${PX_MODE_$1:-off}\""; }

# Describe how a tool runs, for the script banner (never includes secrets).
px_describe() {
  local tool="$1" mode
  mode="$(px_mode "$tool")"
  case "$mode" in
    local)  eval "printf '%s' \"\${PX_PATH_$tool}\"" ;;
    docker) eval "printf 'docker %s' \"\${PX_IMAGE_$tool}\"" ;;
    *)      printf 'unavailable' ;;
  esac
}

# Require a tool or exit 3 with the reason.
px_require() {
  if ! px_resolve "$1"; then
    echo "SKIP: $PX_REASON" >&2
    exit 3
  fi
}

# px_host TOOL HOST: the host a tool uses to reach a server on HOST.
px_host() {
  local tool="$1" host="$2"
  if [ "$(px_mode "$tool")" = "docker" ] && ! px_is_linux; then
    case "$host" in 127.0.0.1|localhost|::1|'[::1]') host=host.docker.internal ;; esac
  fi
  printf '%s' "$host"
}

# px_url TOOL URL: URL with its host rewritten for the tool.
px_url() {
  local tool="$1" url="$2" scheme rest host
  if [[ "$url" =~ ^([a-z]+://)([^/:]+)(.*)$ ]]; then
    scheme="${BASH_REMATCH[1]}"; host="${BASH_REMATCH[2]}"; rest="${BASH_REMATCH[3]}"
    printf '%s%s%s' "$scheme" "$(px_host "$tool" "$host")" "$rest"
  else
    printf '%s' "$url"
  fi
}

px_make_work() {
  PX_WORK="$(mktemp -d "${TMPDIR:-/tmp}/pxclients.XXXXXX")"
  PX_WORK="$(cd "$PX_WORK" && pwd -P)"
  trap 'px_cleanup_work' EXIT
}

px_cleanup_work() {
  [ -n "$PX_WORK" ] && [ -d "$PX_WORK" ] && rm -rf "$PX_WORK"
}

# px_exec TOOL ARGS...: run the tool in $PX_WORK with stdin inherited.
px_exec() {
  local tool="$1"; shift
  local mode image prefix name
  mode="$(px_mode "$tool")"
  if [ "$mode" = "local" ]; then
    local path
    path="$(eval "printf '%s' \"\${PX_PATH_$tool}\"")"
    ( cd "${PX_WORK:-.}" && "$path" "$@" )
    return $?
  fi
  if [ "$mode" != "docker" ]; then
    echo "px_exec: $tool is unavailable" >&2
    return 127
  fi
  image="$(eval "printf '%s' \"\${PX_IMAGE_$tool}\"")"
  prefix="$(eval "printf '%s' \"\${PX_PREFIX_$tool}\"")"
  local args=(run --rm -i)
  if px_is_linux; then
    args+=(--network host --user "$(id -u):$(id -g)" -e HOME=/tmp)
  else
    args+=(--add-host host.docker.internal:host-gateway)
  fi
  [ -n "$PX_WORK" ] && args+=(-v "$PX_WORK:/work" -w /work)
  local e
  for e in ${PX_DOCKER_ENV[@]+"${PX_DOCKER_ENV[@]}"}; do args+=(-e "$e"); done
  args+=("$image")
  [ -n "$prefix" ] && args+=("$prefix")
  docker "${args[@]}" "$@"
}

# px_run TOOL ARGS...: as px_exec with stdin from /dev/null.
px_run() { px_exec "$@" < /dev/null; }

# --- results ------------------------------------------------------------------
px_pass() { PX_PASS=$((PX_PASS + 1)); echo "[PASS] $1"; }

px_fail() {
  PX_FAIL=$((PX_FAIL + 1))
  echo "[FAIL] $1"
  [ -n "${2:-}" ] && echo "       $2"
  PX_FAILURES+=("$1${2:+ [$2]}")
}

# px_ok NAME STATUS: pass when STATUS (an exit code) is 0.
px_ok() { if [ "$2" = "0" ]; then px_pass "$1"; else px_fail "$1" "exit code $2"; fi; }

# px_eq NAME EXPECTED ACTUAL
px_eq() {
  if [ "$2" = "$3" ]; then px_pass "$1"; else px_fail "$1" "expected '$2', got '$3'"; fi
}

# px_has NAME NEEDLE HAYSTACK
px_has() {
  case "$3" in *"$2"*) px_pass "$1" ;; *) px_fail "$1" "missing '$2' in '$(printf '%s' "$3" | head -c 300)'" ;; esac
}

# px_hasnt NAME NEEDLE HAYSTACK
px_hasnt() {
  case "$3" in *"$2"*) px_fail "$1" "unexpected '$2'" ;; *) px_pass "$1" ;; esac
}

px_summary() {
  echo
  echo "============================================================"
  echo "  Passed: $PX_PASS    Failed: $PX_FAIL"
  if [ "$PX_FAIL" -gt 0 ]; then
    echo "  Failed tests:"
    local f
    for f in "${PX_FAILURES[@]}"; do echo "  - $f"; done
  fi
  echo "============================================================"
  [ "$PX_FAIL" -eq 0 ] && return 0 || return 1
}

# MD5 hex of a file (md5sum, md5, or openssl).
px_md5() {
  if command -v md5sum >/dev/null 2>&1; then md5sum "$1" | cut -d' ' -f1
  elif command -v md5 >/dev/null 2>&1; then md5 -q "$1"
  else openssl dgst -md5 -r "$1" | cut -d' ' -f1
  fi
}

# Random lowercase suffix.
px_rand() { printf '%s%s' "$(date +%s)" "$RANDOM" | tail -c 10; }

# Write N bytes of random data to a file.
px_fill() {
  local file="$1" bytes="$2"
  head -c "$bytes" /dev/urandom > "$file"
}

# --- shared fixtures (S3_IMPROVEMENTS_PLAN.md S26) ---------------------------------
# tests/s3-conformance/s3_conformance_matrix.py builds two fixtures once per target
# and passes them to every S3 script:
#   --large-object BUCKET/KEY --large-size BYTES --large-sha256 HEX
#       an object (3 GiB in the matrix) each client reads with one GetObject;
#   --bucket-fixture PREFIX --bucket-fixture-count N
#       N buckets named PREFIX0000, PREFIX0001, ... that each client lists.
# A script hands these options to px_fixture_opt and calls px_fixture_check after
# parsing; without them the fixture steps are left out.
PX_LARGE_OBJECT=""
PX_LARGE_SIZE=""
PX_LARGE_SHA256=""
PX_BUCKET_FIXTURE=""
PX_BUCKET_FIXTURE_COUNT=0

# px_fixture_opt NAME VALUE: store one fixture option.
px_fixture_opt() {
  case "$1" in
    --large-object)         PX_LARGE_OBJECT="$2" ;;
    --large-size)           PX_LARGE_SIZE="$2" ;;
    --large-sha256)         PX_LARGE_SHA256="$2" ;;
    --bucket-fixture)       PX_BUCKET_FIXTURE="$2" ;;
    --bucket-fixture-count) PX_BUCKET_FIXTURE_COUNT="$2" ;;
  esac
}

# Exit 2 when the fixture options are incomplete.
px_fixture_check() {
  if [ -n "$PX_LARGE_OBJECT" ]; then
    case "$PX_LARGE_OBJECT" in */*) ;; *) echo "--large-object must be BUCKET/KEY" >&2; exit 2 ;; esac
    if [[ ! "$PX_LARGE_SIZE" =~ ^[0-9]+$ ]] || [[ ! "$PX_LARGE_SHA256" =~ ^[0-9a-f]{64}$ ]]; then
      echo "--large-object needs --large-size BYTES and --large-sha256 HEX" >&2; exit 2
    fi
  fi
  if [ -n "$PX_BUCKET_FIXTURE" ] && [[ ! "$PX_BUCKET_FIXTURE_COUNT" =~ ^[1-9][0-9]*$ ]]; then
    echo "--bucket-fixture needs --bucket-fixture-count N" >&2; exit 2
  fi
}

# The large object's bucket and key.
px_large_bucket() { printf '%s' "${PX_LARGE_OBJECT%%/*}"; }
px_large_key() { printf '%s' "${PX_LARGE_OBJECT#*/}"; }
# Its size in GiB, one decimal, for step names.
px_large_gib() { awk -v b="$PX_LARGE_SIZE" 'BEGIN { printf "%.1f", b / 1073741824 }'; }

# SHA-256 hex of stdin (sha256sum, shasum, or openssl).
px_sha256() {
  if command -v sha256sum >/dev/null 2>&1; then sha256sum | cut -d' ' -f1
  elif command -v shasum >/dev/null 2>&1; then shasum -a 256 | cut -d' ' -f1
  else openssl dgst -sha256 -r | sed 's/ .*//'
  fi
}

# px_large_eq NAME HEX: the large object was read whole and intact (its SHA-256
# covers every byte, so a short or long read fails too).
px_large_eq() { px_eq "$1" "$PX_LARGE_SHA256" "$2"; }

# The fixture bucket names, one per line, in order.
px_fixture_names() {
  local i=0
  while [ "$i" -lt "$PX_BUCKET_FIXTURE_COUNT" ]; do printf '%s%04d\n' "$PX_BUCKET_FIXTURE" "$i"; i=$((i + 1)); done
}

# px_fixture_eq NAME LISTING: LISTING (bucket names, one per line, other names
# mixed in) holds every fixture bucket and no other name with the prefix.
px_fixture_eq() {
  local got expected
  got="$(printf '%s\n' "$2" | grep "^$PX_BUCKET_FIXTURE" | sort | tr '\n' ' ')"
  expected="$(px_fixture_names | tr '\n' ' ')"
  if [ "$got" = "$expected" ]; then px_pass "$1"
  else px_fail "$1" "expected $PX_BUCKET_FIXTURE_COUNT buckets named ${PX_BUCKET_FIXTURE}NNNN, got $(printf '%s' "$got" | wc -w | tr -d ' ')"
  fi
}
