# Linux kernel NFS client through Warden (FILE_PROTOCOLS_PLAN.md FP9.6): the .NET SDK (to build and run Warden and a
# node in process with the WardenNfsKernel suite), nfs-common and rpcbind (mount.nfs, statd for NFSv3 locks), iproute2
# (the relay's network namespace), and python3 (tls_relay.py, the lock check). Runs privileged so it can mount and create
# network namespaces. Build with tests/files/warden-nfs as the context (run.sh does).
FROM mcr.microsoft.com/dotnet/sdk:10.0

RUN apt-get update \
 && apt-get install -y --no-install-recommends nfs-common rpcbind netbase iproute2 util-linux python3 procps kmod \
 && rm -rf /var/lib/apt/lists/*

COPY run-inside.sh tls_relay.py entrypoint.sh /opt/pxwnfs/
RUN chmod 0755 /opt/pxwnfs/run-inside.sh /opt/pxwnfs/tls_relay.py /opt/pxwnfs/entrypoint.sh
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
ENTRYPOINT ["/opt/pxwnfs/entrypoint.sh"]
