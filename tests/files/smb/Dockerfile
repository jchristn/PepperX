# SMB interoperability harness image: Debian with smbtorture (samba-testsuite), smbclient, mount.cifs (cifs-utils),
# and the classic pjdfstest built from a pinned commit (the same commit as tests/files/pjdfstest).
FROM debian:bookworm-slim

ARG PJDFSTEST_COMMIT=85a8aea9e685999ef0540392fd80535f873d7ff7
ARG PJDFSTEST_SHA256=2005cdd83b76204177cf136792b1f2058a7418b4fc5b203f51274a698547d754

RUN apt-get update \
 && apt-get install -y --no-install-recommends samba-testsuite smbclient cifs-utils keyutils procps util-linux coreutils \
      perl python3 python3-venv openssl ca-certificates curl gcc make autoconf automake libc6-dev \
 && rm -rf /var/lib/apt/lists/*

RUN curl -fsSL -o /tmp/pjdfstest.tgz "https://github.com/pjd/pjdfstest/archive/${PJDFSTEST_COMMIT}.tar.gz" \
 && echo "${PJDFSTEST_SHA256}  /tmp/pjdfstest.tgz" | sha256sum -c - \
 && mkdir -p /opt/pjdfstest \
 && tar -xzf /tmp/pjdfstest.tgz -C /opt/pjdfstest --strip-components=1 \
 && rm /tmp/pjdfstest.tgz \
 && cd /opt/pjdfstest && autoreconf -ifs && ./configure && make pjdfstest

# smbprotocol, a client written in Python that shares no code with Samba or the kernel. Pinned.
RUN python3 -m venv /opt/py && /opt/py/bin/pip install -q --no-cache-dir smbprotocol==1.18.0

COPY inside/ /opt/pxsmb/
COPY expected-failures.txt /opt/pxsmb/expected-failures.txt
RUN chmod 0755 /opt/pxsmb/*.sh /opt/pxsmb/*.py
WORKDIR /opt/pxsmb
ENTRYPOINT ["/opt/pxsmb/run-inside.sh"]
