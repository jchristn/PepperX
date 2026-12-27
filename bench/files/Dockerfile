# The client of bench/files.sh: the kernel's NFS and SMB clients, fio, git, and Python. The same image is the knfsd reference.
# Not a product image: files.sh builds it under a name of its own and removes it. It adds tests/files/warden-nfs/tls_relay.py
# to the context, because no kernel of Docker Desktop can do RPC-with-TLS itself.
FROM debian:bookworm-slim

RUN apt-get update \
 && apt-get install -y --no-install-recommends nfs-common nfs-kernel-server cifs-utils netbase fio git util-linux python3 openssl procps \
 && rm -rf /var/lib/apt/lists/*

COPY knfsd.sh pxbench.py arms.py report.py tls_relay.py /bench/
RUN chmod 0755 /bench/knfsd.sh
