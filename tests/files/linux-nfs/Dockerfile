# Linux kernel NFS client harness (archive/FILE_PROTOCOLS_PLAN.md FP7): Debian with nfs-common (mount.nfs, rpcbind client,
# rpc.statd for NFSv3 locks), the classic pjdfstest built from source at the commit the REST harness uses, a C toolchain
# for the build test, python3 and curl for the cross-protocol checks, and perl and openssl for the pjdfstest scripts.
# Runs privileged so it can mount. Build with tests/files as the context (run.sh does).
FROM debian:bookworm-slim

ARG PJDFSTEST_COMMIT=85a8aea9e685999ef0540392fd80535f873d7ff7
ARG PJDFSTEST_SHA256=2005cdd83b76204177cf136792b1f2058a7418b4fc5b203f51274a698547d754

RUN apt-get update \
 && apt-get install -y --no-install-recommends nfs-common rpcbind netbase fio git util-linux perl python3 openssl ca-certificates curl procps \
      build-essential autoconf automake libtool make xz-utils \
 && rm -rf /var/lib/apt/lists/*

RUN curl -fsSL -o /tmp/pjdfstest.tgz "https://github.com/pjd/pjdfstest/archive/${PJDFSTEST_COMMIT}.tar.gz" \
 && echo "${PJDFSTEST_SHA256}  /tmp/pjdfstest.tgz" | sha256sum -c - \
 && mkdir -p /opt/pjdfstest \
 && tar -xzf /tmp/pjdfstest.tgz -C /opt/pjdfstest --strip-components=1 \
 && rm /tmp/pjdfstest.tgz \
 && cd /opt/pjdfstest && autoreconf -ifs && ./configure && make pjdfstest

ARG LUA_SHA256=7d5ea1b9cb6aa0b59ca3dde1c6adcb57ef83a1ba8e5432c0ecd06bf439b3ad88
RUN curl -fsSL -o /opt/lua.tgz https://www.lua.org/ftp/lua-5.4.6.tar.gz \
 && echo "${LUA_SHA256}  /opt/lua.tgz" | sha256sum -c -

# The real project the git check clones, builds, and tests: zlib 1.3.1 with its history. A commit ID names the content.
ARG ZLIB_COMMIT=51b7f2abdade71cd9bb0e7a373ef2610ec6f9daf
RUN git clone -q --bare https://github.com/madler/zlib.git /opt/zlib.git \
 && git -C /opt/zlib.git update-ref refs/heads/pinned "${ZLIB_COMMIT}"

COPY linux-nfs/run-inside.sh linux-nfs/cross_protocol.py linux-nfs/hold_release.py pjdfstest/summarize.py warden-nfs/tls_relay.py /opt/pxnfs/
RUN chmod 0755 /opt/pxnfs/run-inside.sh
ENTRYPOINT ["/opt/pxnfs/run-inside.sh"]
