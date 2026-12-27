#!/bin/bash
# Runs inside the harness container (privileged for the mount parts). Creates its own PepperX containers, SMB account,
# and shares through the REST API, runs the selected parts, removes what it created, and compares the results with
# expected-failures.txt. Exit status: 0 when every failure is expected, 1 on an unexpected failure, 3 when the server
# cannot be used (REST unreachable, SMB off, setup refused).
#
# Environment (run.sh sets these): PX_URL, SMB_HOST, SMB_PORT, PARTS, LABEL, TORTURE_SUITES, TORTURE_OPTIONS,
# TORTURE_TIMEOUT, MOUNT_VERSIONS, MOUNT_OPTIONS, SMBCLIENT_PROTOCOLS, PJD_DIRS, PJD_JOBS, PJD_TIMEOUT, KEEP.
set -u
export OUT=/results
mkdir -p "${OUT}"
rm -f "${OUT}"/*-results.tsv "${OUT}"/summary.txt "${OUT}"/results.tsv "${OUT}"/unexpected.tsv
. /opt/pxsmb/common.sh
RESULTS_FILE="${OUT}/setup-results.tsv"
: > "${RESULTS_FILE}"

export PX_URL="${PX_URL%/}"
export SMB_HOST="${SMB_HOST:-host.docker.internal}"
export SMB_PORT="${SMB_PORT:-445}"
PARTS="${PARTS:-torture,mount,smbclient,python,pjdfstest,cross}"
LABEL="${LABEL:-run}"

has_part() { case ",${PARTS}," in *",$1,"*) return 0 ;; *) return 1 ;; esac; }

# Unique names for everything this run creates.
ID="$(date +%s | tail -c 7)$(head -c 3 /dev/urandom | od -An -tx1 | tr -d ' \n')"
CI="smbi-${ID}"
CS="smbs-${ID}"
GS="smbg-${ID}"
ACCOUNT="pxsmb${ID}"
PASSWORD="$(head -c 18 /dev/urandom | base64 | tr -d '/+=' | cut -c1-20)Aa1!"
export PX_CONTAINER="${CI}" SMB_SHARE="${CI}" SMB_SHARE_SENSITIVE="${CS}"

# Credentials files: one for mount.cifs (credentials=), one for smbclient and smbtorture (-A). Never on a command line.
export SMB_CREDFILE=/tmp/px-smb.cred SMB_AUTHFILE=/tmp/px-smb.auth
umask 077
printf 'username=%s\npassword=%s\ndomain=WORKGROUP\n' "${ACCOUNT}" "${PASSWORD}" > "${SMB_CREDFILE}"
printf 'username = %s\npassword = %s\ndomain = WORKGROUP\n' "${ACCOUNT}" "${PASSWORD}" > "${SMB_AUTHFILE}"
umask 022

CREATED_SHARES=""
CREATED_CONTAINERS=""
ACCOUNT_CREATED=0

cleanup() {
  cd /
  umount -a -f -t cifs 2>/dev/null; umount -a -l -t cifs 2>/dev/null
  [ "${KEEP:-0}" = "1" ] && { echo "keeping ${CREATED_CONTAINERS} and account ${ACCOUNT} (--keep)"; return; }
  local id c
  for id in ${CREATED_SHARES}; do rest DELETE "/v1.0/admin/smb/shares/${id}" >/dev/null; done
  [ ${ACCOUNT_CREATED} -eq 1 ] && rest DELETE "/v1.0/admin/smb/accounts/${ACCOUNT}" >/dev/null
  # A forced container delete removes every object first, which can take minutes on a Durable controller.
  local left=""
  for c in ${CREATED_CONTAINERS}; do
    rest DELETE "/v1.0/containers/${c}?force=true" >/dev/null
    case "$(last_status)" in 2??|404) ;; *) left="${left} ${c} (HTTP $(last_status))" ;; esac
  done
  echo "removed shares, account ${ACCOUNT}, and containers ${CREATED_CONTAINERS}"
  [ -n "${left}" ] && echo "WARNING: not removed, delete by hand:${left}"
}
trap cleanup EXIT
trap 'exit 130' INT TERM      # docker stop, Ctrl-C: unmount before the node goes

fatal() { echo "setup: $*"; record "setup" failure "$*"; exit 3; }

code="$(curl -s -o /dev/null -w '%{http_code}' "${PX_URL}/")"
[ "${code}" = "000" ] && fatal "cannot reach ${PX_URL}"

make_container() {
  local body="{\"Name\":\"$1\"$2}"
  rest PUT /v1.0/containers -H 'Content-Type: application/json' -d "${body}" >/dev/null
  case "$(last_status)" in 200|201) CREATED_CONTAINERS="${CREATED_CONTAINERS} $1" ;; *) fatal "container $1: HTTP $(last_status) $(cat "${OUT}/.last-body")" ;; esac
}
make_share() {
  local body="$1" id
  rest POST /v1.0/admin/smb/shares -H 'Content-Type: application/json' -d "${body}" > "${OUT}/.share.json"
  [ "$(last_status)" = "201" ] || fatal "share: HTTP $(last_status) $(cat "${OUT}/.share.json")"
  id="$(python3 -c 'import json,sys; print(json.load(open(sys.argv[1]))["Id"])' "${OUT}/.share.json")"
  CREATED_SHARES="${CREATED_SHARES} ${id}"
}

make_container "${CI}" ',"NameCase":"Insensitive"'
make_container "${CS}" ''
rest POST /v1.0/admin/smb/accounts -H 'Content-Type: application/json' \
  -d "{\"Name\":\"${ACCOUNT}\",\"Uid\":1000,\"Gid\":1000,\"Password\":\"${PASSWORD}\"}" >/dev/null
case "$(last_status)" in 200|201) ACCOUNT_CREATED=1 ;; *) fatal "account: HTTP $(last_status) $(cat "${OUT}/.last-body")" ;; esac
make_share "{\"Name\":\"${CI}\",\"ContainerName\":\"${CI}\",\"ClientNetworks\":[\"0.0.0.0/0\"],\"Accounts\":[\"${ACCOUNT}\"]}"
if grep -q 'Smb.Enabled is false' "${OUT}/.share.json"; then fatal "SMB is off on the server (Smb.Enabled is false)"; fi
make_share "{\"Name\":\"${CS}\",\"ContainerName\":\"${CS}\",\"ClientNetworks\":[\"0.0.0.0/0\"],\"Accounts\":[\"${ACCOUNT}\"]}"

export SMB_GUEST_SHARE="" SMB_GUEST_FILE=readme.txt
if has_part smbclient; then
  make_container "${GS}" ',"NameCase":"Insensitive"'
  rest PUT "/v1.0/containers/${GS}/object?key=readme.txt" --data-binary 'readable by guests' >/dev/null
  make_share "{\"Name\":\"${GS}\",\"ContainerName\":\"${GS}\",\"ClientNetworks\":[\"0.0.0.0/0\"],\"GuestAccess\":\"ReadOnly\"}"
  if grep -q 'Smb.AllowGuest is false' "${OUT}/.share.json"; then
    echo "setup: the server does not allow guests (Smb.AllowGuest false); the guest checks are skipped"
    record "smbclient.guest" skip "Smb.AllowGuest is false on the server"
  else
    SMB_GUEST_SHARE="${GS}"
  fi
fi
record "setup" success "containers${CREATED_CONTAINERS}, account ${ACCOUNT}"
echo "setup: containers${CREATED_CONTAINERS}; account ${ACCOUNT}; SMB at ${SMB_HOST}:${SMB_PORT}; parts ${PARTS}; label ${LABEL}"

sleep 3  # a new share grants no oplock, lease, or durable handle for its first two seconds
if has_part torture; then
  echo "== torture"
  # shellcheck disable=SC2086
  python3 /opt/pxsmb/torture.py "${OUT}" ${TORTURE_SUITES}
fi
if has_part mount; then
  echo "== mount"
  bash /opt/pxsmb/mount.sh
fi
if has_part smbclient; then
  echo "== smbclient"
  bash /opt/pxsmb/smbclient.sh
fi
if has_part python; then
  echo "== python"
  /opt/py/bin/python /opt/pxsmb/pyclient.py "${OUT}/python-results.tsv"
fi
if has_part cross; then
  echo "== cross"
  bash /opt/pxsmb/cross.sh
fi
if has_part pjdfstest; then
  echo "== pjdfstest"
  SMB_SHARE="${CS}" bash /opt/pxsmb/pjdfstest.sh
fi

echo "== summary"
python3 /opt/pxsmb/summarize.py "${OUT}" /opt/pxsmb/expected-failures.txt "${LABEL}"
exit $?
