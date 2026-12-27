#!/bin/sh
# Makes two realms and starts one MIT KDC for both: A.PX.TEST for tenant A with the users alice (mapped to its editor) and mallory
# (mapped to nobody), and B.PX.TEST for tenant B with bob. warden-a.px.test and warden-b.px.test are this container; the realm also
# has cifs/other-a.px.test, whose key is in no keytab. Writes a.keytab, b.keytab, and the users' password to the directory $1.
set -eu
umask 077
mkdir -p "$1" /var/lib/krb5kdc
cat /proc/sys/kernel/random/uuid > "$1/password"
password="$(cat "$1/password")"
echo "127.0.0.1 warden-a.px.test other-a.px.test warden-b.px.test" >> /etc/hosts
realm() {
  r="$1"; keytab="$2"; service="$3"; shift 3
  kdb5_util create -s -r "${r}" -P "$(cat /proc/sys/kernel/random/uuid)" > /dev/null 2>&1
  for user in "$@"; do kadmin.local -r "${r}" -q "addprinc -pw ${password} ${user}@${r}" > /dev/null 2>&1; done
  kadmin.local -r "${r}" -q "addprinc -randkey ${service}@${r}" > /dev/null 2>&1
  kadmin.local -r "${r}" -q "ktadd -k ${keytab} ${service}@${r}" > /dev/null 2>&1
}
realm A.PX.TEST "$1/a.keytab" cifs/warden-a.px.test alice mallory
kadmin.local -r A.PX.TEST -q "addprinc -randkey cifs/other-a.px.test@A.PX.TEST" > /dev/null 2>&1
realm B.PX.TEST "$1/b.keytab" cifs/warden-b.px.test bob
[ -s "$1/a.keytab" ] && [ -s "$1/b.keytab" ]
krb5kdc -r A.PX.TEST -r B.PX.TEST
