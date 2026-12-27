# A Linux client of the failover harness: the kernel's NFS and SMB clients, rpcbind and statd for NFSv3 locks, and the lock
# holder and competitor programs. Runs privileged so it can mount.
FROM debian:bookworm-slim

RUN apt-get update \
 && apt-get install -y --no-install-recommends nfs-common rpcbind netbase cifs-utils python3 curl procps util-linux \
 && rm -rf /var/lib/apt/lists/*

COPY client.sh locker.py /opt/pxfailover/
RUN chmod 0755 /opt/pxfailover/client.sh
ENTRYPOINT ["/opt/pxfailover/client.sh"]
