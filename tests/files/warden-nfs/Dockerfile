# Linux kernel NFS client through Warden (archive/FILE_PROTOCOLS_PLAN.md FP9.6): the .NET SDK (to build and run Warden and a
# node in process with the WardenNfsKernel suite), nfs-common and rpcbind (mount.nfs, statd for NFSv3 locks), iproute2
# (the relay's network namespace), python3 (tls_relay.py, the lock check), and an MIT KDC with kinit. Runs privileged so it can mount and create
# network namespaces. Build with tests/files/warden-nfs as the context (run.sh does).
FROM mcr.microsoft.com/dotnet/sdk:10.0

RUN apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends nfs-common rpcbind netbase iproute2 util-linux python3 procps kmod krb5-kdc krb5-admin-server krb5-user \
 && rm -rf /var/lib/apt/lists/*

COPY krb5.conf /etc/krb5.conf
COPY kdc.conf /etc/krb5kdc/kdc.conf
COPY run-inside.sh tls_relay.py entrypoint.sh start-kdc.sh /opt/pxwnfs/
RUN chmod 0755 /opt/pxwnfs/run-inside.sh /opt/pxwnfs/tls_relay.py /opt/pxwnfs/entrypoint.sh /opt/pxwnfs/start-kdc.sh
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
ENTRYPOINT ["/opt/pxwnfs/entrypoint.sh"]
