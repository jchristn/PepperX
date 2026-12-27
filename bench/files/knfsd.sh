#!/bin/sh
# Exports /export, a volume on ext4, with the kernel's NFS server, as a distribution would: sync, eight threads. NFSv4 only,
# so that nothing registers with rpcbind: a server that outlives its rpcbind holds a lock of the whole kernel for a minute.
set -eu
[ "$(findmnt -n -o FSTYPE -T /export)" = ext4 ] || { echo "/export is not on ext4 but on $(findmnt -n -o FSTYPE -T /export)"; exit 1; }
stop() { rpc.nfsd 0; exportfs -ua; umount /proc/fs/nfsd; exit 0; }
trap stop INT TERM
mount -t nfsd nfsd /proc/fs/nfsd
mkdir -p /run/rpc_pipefs
mount -t rpc_pipefs rpc_pipefs /run/rpc_pipefs
echo '/export *(rw,sync,no_root_squash,no_subtree_check,insecure,fsid=0)' > /etc/exports
# A new server has no client that could reclaim, and the default grace period would stop every open for 90 s.
echo 10 > /proc/fs/nfsd/nfsv4leasetime
echo 10 > /proc/fs/nfsd/nfsv4gracetime
nfsdcld
exportfs -ra
rpc.mountd -N 3
rpc.nfsd -N 3 8
for _ in 1 2 3 4 5 6 7 8 9 10 11; do sleep 1; done
touch /run/knfsd-ready
while :; do sleep 1; done
