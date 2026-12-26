#!/bin/sh
# Runs inside the pynfs container. For each minor version it creates a PepperX container and an export through REST, runs
# the suite against it, and compares the results with nfs4<minor>-expected-failures.txt.
#
# Environment: PX_HOST, PX_REST_PORT, PX_NFS_PORT, PX_MODE (Durable or Memory), MINORS ("0 1 2"), CODES (test codes or flags;
# default all), KEEP (1 leaves the container and export).
# Exit status: 0 as expected, 1 an unlisted failure or a listed test that passes, 3 when the server cannot be used.
set -u
REST="http://${PX_HOST}:${PX_REST_PORT}"
rc=0

rest() {
  # $1 method, $2 path, $3 file for the answer, $4 body; prints the status
  if [ $# -gt 3 ]; then
    curl -s -m 600 -o "$3" -w '%{http_code}' -X "$1" "${REST}$2" -H 'Content-Type: application/json' -d "$4"
  else
    curl -s -m 600 -o "$3" -w '%{http_code}' -X "$1" "${REST}$2"
  fi
}

for minor in ${MINORS}; do
  name="pynfs4${minor}-$(date +%s)"
  out="/results/nfs4${minor}"
  mkdir -p "${out}"
  rm -f "${out}/results.json"
  code=$(rest PUT /v1.0/containers "${out}/container.json" "{\"Name\":\"${name}\"}")
  case "${code}" in 200|201) ;; *) echo "cannot create container ${name} at ${REST} (HTTP ${code})"; exit 3 ;; esac
  # Squash None: pynfs acts as uid 0 to build its tree, and as other users in the permission tests.
  code=$(rest POST /v1.0/admin/nfs/exports "${out}/export.json" "{\"Name\":\"${name}\",\"ContainerName\":\"${name}\",\"ClientNetworks\":[\"0.0.0.0/0\"],\"Squash\":\"None\"}")
  [ "${code}" = "201" ] || { echo "cannot create export ${name} (HTTP ${code})"; cat "${out}/export.json"; exit 3; }

  # COMP6 grows a COMPOUND until the server answers NFS4ERR_RESOURCE. OpenNFS never does, so the test would not end.
  codes="${CODES:-all}"
  [ "${minor}" = "0" ] && [ "${codes}" = "all" ] && codes="all noCOMP6"
  echo "== pynfs NFSv4.${minor} against ${PX_HOST}:/${name} (${PX_MODE}): ${codes}"
  start=$(date +%s)
  server="nfs://${PX_HOST}:${PX_NFS_PORT}/${name}"
  if [ "${minor}" = "0" ]; then dir=/opt/pynfs/nfs4.0; else dir=/opt/pynfs/nfs4.1; fi
  # shellcheck disable=SC2086
  (cd "${dir}" && python3 -u ./testserver.py "${server}" --maketree --minorversion="${minor}" --security=sys --showomit --outfile="${out}/raw.out" --jsonout="${out}/results.json" ${codes}) > "${out}/output.log" 2>&1
  echo "finished in $(( $(date +%s) - start )) s"
  if [ ! -s "${out}/results.json" ]; then echo "pynfs wrote no results:"; tail -20 "${out}/output.log"; rc=1
  else python3 /opt/pxpynfs/compare.py "${out}" "/opt/pxpynfs/nfs4${minor}-expected-failures.txt" "${PX_MODE}" "${codes}" || rc=1
  fi
  if [ "${KEEP:-0}" != "1" ]; then
    id=$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["Id"])' "${out}/export.json")
    rest DELETE "/v1.0/admin/nfs/exports/${id}" /dev/null >/dev/null
    code=$(rest DELETE "/v1.0/containers/${name}?force=true" /dev/null)
    case "${code}" in 2??|404) ;; *) echo "WARNING: container ${name} was not removed (HTTP ${code})" ;; esac
  fi
done
exit ${rc}
