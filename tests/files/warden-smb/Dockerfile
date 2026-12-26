# SMB clients through Warden (FILE_PROTOCOLS_PLAN.md FP10): the .NET SDK (to build and run Warden and a node in process
# with the WardenSmbClients suite), smbclient, cifs-utils (mount.cifs), and python3 (the lock check). Runs privileged so
# it can mount. Build with tests/files/warden-smb as the context (run.sh does).
FROM mcr.microsoft.com/dotnet/sdk:10.0

RUN apt-get update \
 && apt-get install -y --no-install-recommends smbclient cifs-utils util-linux python3 procps kmod \
 && rm -rf /var/lib/apt/lists/*

COPY run-inside.sh entrypoint.sh /opt/pxwsmb/
RUN chmod 0755 /opt/pxwsmb/run-inside.sh /opt/pxwsmb/entrypoint.sh
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
ENTRYPOINT ["/opt/pxwsmb/entrypoint.sh"]
