# SMB clients through Warden (archive/FILE_PROTOCOLS_PLAN.md FP10): the .NET SDK (to build and run Warden and a node in process
# with the WardenSmbClients suite), smbclient, cifs-utils (mount.cifs), python3 (the lock check), and an MIT KDC with kinit. Runs privileged so
# it can mount. Build with tests/files/warden-smb as the context (run.sh does).
FROM mcr.microsoft.com/dotnet/sdk:10.0

RUN apt-get update \
 && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends smbclient cifs-utils util-linux python3 procps kmod krb5-kdc krb5-admin-server krb5-user \
 && rm -rf /var/lib/apt/lists/*

COPY krb5.conf /etc/krb5.conf
COPY kdc.conf /etc/krb5kdc/kdc.conf
COPY run-inside.sh entrypoint.sh start-kdc.sh /opt/pxwsmb/
RUN chmod 0755 /opt/pxwsmb/run-inside.sh /opt/pxwsmb/entrypoint.sh /opt/pxwsmb/start-kdc.sh
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
ENTRYPOINT ["/opt/pxwsmb/entrypoint.sh"]
