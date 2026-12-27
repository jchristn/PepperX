# Snapshots over NFS and SMB with real clients (archive/FILE_PROTOCOLS_PLAN.md FP25): nfs-common (mount.nfs), cifs-utils
# (mount.cifs), and smbclient. Runs privileged so it can mount. Build with tests/files/snapshots as the context (run.sh
# does).
FROM debian:bookworm-slim

RUN apt-get update \
 && apt-get install -y --no-install-recommends nfs-common netbase cifs-utils smbclient util-linux python3 curl ca-certificates procps \
 && rm -rf /var/lib/apt/lists/*

COPY run-inside.sh versions.py /opt/pxsnap/
RUN chmod 0755 /opt/pxsnap/run-inside.sh /opt/pxsnap/versions.py
ENTRYPOINT ["/opt/pxsnap/run-inside.sh"]
