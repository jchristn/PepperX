#!/bin/bash
# smbclient part: Samba's smbclient against the share with the default dialect, -m SMB2 (2.1), -m SMB3 (3.1.1), and
# 2.0.2: ls, put, get, mkdir, rename (also case-only), rm, rmdir, and checksums of what comes back. Then guest access
# to a share with GuestAccess ReadOnly when the server allows guests (listing and reading work, writing is refused).
# Credentials come from an authentication file (-A).
#
# Environment: OUT, SMB_HOST, SMB_PORT, SMB_SHARE, SMB_AUTHFILE, SMB_GUEST_SHARE (empty skips the guest checks),
# SMB_GUEST_FILE (a file the guest share holds), SMBCLIENT_PROTOCOLS.
set -u
. /opt/pxsmb/common.sh
RESULTS_FILE="${OUT}/smbclient-results.tsv"
: > "${RESULTS_FILE}"
SMBCLIENT_PROTOCOLS="${SMBCLIENT_PROTOCOLS:-default SMB2_02 SMB2 SMB3}"

# sc PROTOCOL SHARE AUTH COMMANDS  runs smbclient; fails when smbclient fails or prints an NT_STATUS error.
sc() {
  local proto="$1" share="$2" auth="$3" cmds="$4" out rc
  local args=("//${SMB_HOST}/${share}" -p "${SMB_PORT}")
  # Guest is the NTLM user "guest" with no password; anonymous (-N, an empty user) is refused by the server.
  case "${auth}" in
    guest) args+=(-U 'guest%') ;;
    anonymous) args+=(-N) ;;
    *) args+=(-A "${SMB_AUTHFILE}") ;;
  esac
  case "${proto}" in
    default) ;;
    SMB2_02) args+=(-m SMB2_02 --option='client min protocol=SMB2_02') ;;
    *) args+=(-m "${proto}") ;;
  esac
  out="$(cd /tmp/px-sc && smbclient "${args[@]}" -c "${cmds}" 2>&1)"; rc=$?
  printf '%s\n' "${out}" > /tmp/px-sc/last.out
  if [ ${rc} -ne 0 ] || printf '%s' "${out}" | grep -q 'NT_STATUS_'; then
    printf '%s\n' "${out}" | grep -m1 'NT_STATUS_' || printf '%s\n' "${out}" | tail -n 1
    return 1
  fi
  return 0
}

listed() { grep -q "^  $1 " /tmp/px-sc/last.out; }

# ls_has PROTOCOL SHARE AUTH DIR NAME...  lists DIR; succeeds when every NAME is listed (a NAME starting with ! must not be).
ls_has() {
  local proto="$1" share="$2" auth="$3" dir="$4"; shift 4
  sc "${proto}" "${share}" "${auth}" "cd ${dir}; ls" || return 1
  local n
  for n in "$@"; do
    case "${n}" in
      !*) if listed "${n#!}"; then echo "${n#!} is still listed"; return 1; fi ;;
      *) listed "${n}" || { echo "${n} is not listed"; return 1; } ;;
    esac
  done
}

mkdir -p /tmp/px-sc
for proto in ${SMBCLIENT_PROTOCOLS}; do
  P="smbclient.${proto}"
  D="sc-${proto}-$$"
  echo "smbclient: ${proto}"
  rm -rf /tmp/px-sc/*; mkdir -p /tmp/px-sc
  head -c 3000000 /dev/urandom > /tmp/px-sc/up.bin
  printf 'small file\n' > /tmp/px-sc/small.txt
  check "${P}.mkdir" sc "${proto}" "${SMB_SHARE}" user "mkdir ${D}"
  check "${P}.ls" ls_has "${proto}" "${SMB_SHARE}" user . "${D}"
  check "${P}.put" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; put up.bin; put small.txt"
  check "${P}.ls-shows-files" ls_has "${proto}" "${SMB_SHARE}" user "${D}" up.bin small.txt
  check "${P}.get" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; get up.bin down.bin"
  check "${P}.get-matches" test "$(sha_of /tmp/px-sc/up.bin)" = "$(sha_of /tmp/px-sc/down.bin)"
  check "${P}.rename" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; rename up.bin renamed.bin"
  check "${P}.rename-case-only" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; rename small.txt SMALL.txt"
  check "${P}.ls-after-rename" ls_has "${proto}" "${SMB_SHARE}" user "${D}" renamed.bin SMALL.txt '!up.bin' '!small.txt'
  check "${P}.mkdir-nested-rename-folder" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; mkdir inner; rename inner inner2; cd inner2; put small.txt"
  check "${P}.get-renamed" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; get renamed.bin again.bin"
  check "${P}.get-renamed-matches" test "$(sha_of /tmp/px-sc/up.bin)" = "$(sha_of /tmp/px-sc/again.bin)"
  expect_fail "${P}.rmdir-not-empty" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; rmdir inner2"
  expect_fail "${P}.named-stream-refused" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; put small.txt SMALL.txt:stream1"
  check "${P}.rm" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; rm renamed.bin; rm SMALL.txt; rm inner2/small.txt"
  check "${P}.rmdir" sc "${proto}" "${SMB_SHARE}" user "cd ${D}; rmdir inner2; cd ..; rmdir ${D}"
  expect_fail "${P}.gone" sc "${proto}" "${SMB_SHARE}" user "cd ${D}"
done

if [ -n "${SMB_GUEST_SHARE:-}" ]; then
  P="smbclient.guest"
  echo "smbclient: guest"
  rm -rf /tmp/px-sc/*; mkdir -p /tmp/px-sc
  printf 'guest upload\n' > /tmp/px-sc/g.txt
  for proto in SMB2 SMB3; do
    check "${P}.${proto}.ls" ls_has "${proto}" "${SMB_GUEST_SHARE}" guest . "${SMB_GUEST_FILE}"
    check "${P}.${proto}.get" sc "${proto}" "${SMB_GUEST_SHARE}" guest "get ${SMB_GUEST_FILE} guest-${proto}.txt"
    expect_fail "${P}.${proto}.put-refused" sc "${proto}" "${SMB_GUEST_SHARE}" guest "put g.txt g-${proto}.txt"
    expect_fail "${P}.${proto}.mkdir-refused" sc "${proto}" "${SMB_GUEST_SHARE}" guest "mkdir gd-${proto}"
    expect_fail "${P}.${proto}.rm-refused" sc "${proto}" "${SMB_GUEST_SHARE}" guest "rm ${SMB_GUEST_FILE}"
  done
  expect_fail "${P}.user-share-refused" sc SMB3 "${SMB_SHARE}" guest "ls"
  expect_fail "${P}.anonymous-refused" sc SMB3 "${SMB_GUEST_SHARE}" anonymous "ls"
fi
exit 0
