# pynfs, the NFSv4 server conformance suite, at a pinned commit (the one OpenNFS runs its library tests with).
FROM debian:bookworm-slim

ARG PYNFS_REPOSITORY=https://github.com/kofemann/pynfs.git
ARG PYNFS_COMMIT=cd4701827a8261fedbfb4c6e39029fb9671321a6

RUN apt-get update \
 && apt-get install -y --no-install-recommends ca-certificates curl git python3 python3-ply python3-setuptools \
      python3-gssapi krb5-config libkrb5-dev gcc python3-dev \
 && rm -rf /var/lib/apt/lists/*

# A commit ID names the content, so checking it out verifies what was downloaded.
RUN git clone -q "${PYNFS_REPOSITORY}" /opt/pynfs \
 && cd /opt/pynfs \
 && git checkout -q --detach "${PYNFS_COMMIT}" \
 && python3 setup.py build >/dev/null

COPY run-inside.sh compare.py /opt/pxpynfs/
COPY *-expected-failures.txt /opt/pxpynfs/
RUN chmod 0755 /opt/pxpynfs/run-inside.sh
ENTRYPOINT ["/opt/pxpynfs/run-inside.sh"]
