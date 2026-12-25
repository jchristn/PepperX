#!/bin/bash
# Shared helpers for the part scripts. Each part appends rows to ${OUT}/<part>-results.tsv:
#   <test name> TAB <success|failure|skip> TAB <detail>
# Sourced, not run.

# record NAME OUTCOME DETAIL
record() {
  local detail="${3:-}"
  detail="$(printf '%s' "${detail}" | tr '\t\n' '  ' | cut -c1-300)"
  printf '%s\t%s\t%s\n' "$1" "$2" "${detail}" >> "${RESULTS_FILE}"
  printf '  %-60s %s %s\n' "$1" "$2" "${detail}"
}

# check NAME COMMAND...  runs the command; success when it exits 0, failure with its last output line otherwise.
check() {
  local name="$1"; shift
  local out rc
  out="$("$@" 2>&1)"; rc=$?
  if [ ${rc} -eq 0 ]; then
    record "${name}" success ""
  else
    record "${name}" failure "exit ${rc}: $(printf '%s' "${out}" | tail -n 3 | tr '\n' ' ')"
  fi
  return ${rc}
}

# expect_fail NAME COMMAND...  success when the command fails (a refusal the test expects).
expect_fail() {
  local name="$1"; shift
  local out rc
  out="$("$@" 2>&1)"; rc=$?
  if [ ${rc} -ne 0 ]; then
    record "${name}" success "refused as expected: $(printf '%s' "${out}" | tail -n 1)"
    return 0
  fi
  record "${name}" failure "the command succeeded; a refusal was expected"
  return 1
}

# rest METHOD PATH [CURL ARGS...]  prints the body; the HTTP status goes to ${OUT}/.last-status.
rest() {
  local method="$1" path="$2"; shift 2
  curl -s -o "${OUT}/.last-body" -w '%{http_code}' -X "${method}" "${PX_URL}${path}" "$@" > "${OUT}/.last-status"
  cat "${OUT}/.last-body"
}

last_status() { cat "${OUT}/.last-status"; }

sha_of() { sha256sum "$1" | cut -d' ' -f1; }
