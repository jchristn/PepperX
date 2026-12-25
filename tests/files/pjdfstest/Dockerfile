# pjdfstest harness image: Debian with perl, python3, and openssl (the .t scripts use openssl md5 to make names), the
# classic pjdfstest sources at a pinned commit, and the PepperX REST shim installed as the pjdfstest helper.
FROM debian:bookworm-slim

ARG PJDFSTEST_COMMIT=85a8aea9e685999ef0540392fd80535f873d7ff7
ARG PJDFSTEST_SHA256=2005cdd83b76204177cf136792b1f2058a7418b4fc5b203f51274a698547d754

RUN apt-get update \
 && apt-get install -y --no-install-recommends perl python3 openssl ca-certificates curl procps \
 && rm -rf /var/lib/apt/lists/*

RUN curl -fsSL -o /tmp/pjdfstest.tgz "https://github.com/pjd/pjdfstest/archive/${PJDFSTEST_COMMIT}.tar.gz" \
 && echo "${PJDFSTEST_SHA256}  /tmp/pjdfstest.tgz" | sha256sum -c - \
 && mkdir -p /opt/pjdfstest \
 && tar -xzf /tmp/pjdfstest.tgz -C /opt/pjdfstest --strip-components=1 \
 && rm /tmp/pjdfstest.tgz

COPY pjdfstest-shim.py /opt/pjdfstest/pjdfstest
COPY run-inside.sh summarize.py /opt/pxshim/
RUN chmod 0755 /opt/pjdfstest/pjdfstest /opt/pxshim/run-inside.sh \
 && mkdir -p /opt/pxshim/bin \
 && for c in mkdir rm ln dd touch; do ln -s /opt/pjdfstest/pjdfstest /opt/pxshim/bin/$c; done

ENV PX_MOUNT=/mnt/px PX_SHIM_BIN=/opt/pxshim/bin
ENTRYPOINT ["/opt/pxshim/run-inside.sh"]
