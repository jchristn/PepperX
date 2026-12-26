# PepperX.Warden: authentication, RBAC, and multitenancy in front of PepperX.
#
# Build from the repository root so the build context includes src/:
#   docker build -f docker/warden/server/Dockerfile -t pepperx-warden .
#
# The image ships no settings file of its own. Warden reads ./warden.json from its working directory (or
# the file named by PEPPERX_WARDEN_SETTINGS_FILE), so mount one at /app/warden.json. When the file is
# missing, Warden writes one with defaults and fresh random keys: fine for one container, wrong for
# replicas, which must share the token and secret keys.

FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build

WORKDIR /build

# Project files first: restore is the slow step and only needs to rerun when dependencies change.
COPY src/Directory.Build.props ./src/
COPY src/PepperX.Core/PepperX.Core.csproj ./src/PepperX.Core/
COPY src/PepperX.StorageNode.Core/PepperX.StorageNode.Core.csproj ./src/PepperX.StorageNode.Core/
COPY src/PepperX.Warden.Core/PepperX.Warden.Core.csproj ./src/PepperX.Warden.Core/
COPY src/PepperX.Warden.Server/PepperX.Warden.Server.csproj ./src/PepperX.Warden.Server/

RUN dotnet restore src/PepperX.Warden.Server/PepperX.Warden.Server.csproj

COPY src/PepperX.Core/ ./src/PepperX.Core/
COPY src/PepperX.StorageNode.Core/ ./src/PepperX.StorageNode.Core/
COPY src/PepperX.Warden.Core/ ./src/PepperX.Warden.Core/
COPY src/PepperX.Warden.Server/ ./src/PepperX.Warden.Server/

RUN dotnet publish src/PepperX.Warden.Server/PepperX.Warden.Server.csproj \
    -c Release \
    --no-restore \
    -o /publish

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS runtime

LABEL org.opencontainers.image.title="PepperX.Warden" \
      org.opencontainers.image.description="Authentication, RBAC, and multitenancy in front of PepperX, with high availability through an embedded Switchboard" \
      org.opencontainers.image.licenses="MIT"

# curl is used by the healthchecks (this one and compose's). icu-libs keeps globalization on: tenant,
# user, and container names are user data in any language. krb5-libs is the GSSAPI library the
# PostgreSQL driver probes for at its first connection; without it the probe prints an error.
RUN apk add --no-cache curl icu-libs krb5-libs

ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

WORKDIR /app
COPY --from=build /publish ./

# data/ holds the SQLite database when Database.Type is sqlite; logs/ holds the log file when
# Logging.FileLogging is on. Mount a volume on data/ for a SQLite deployment. The compose stack uses
# PostgreSQL and console logging, so it needs neither.
RUN mkdir -p /app/data /app/logs

# Run unprivileged. Nothing Warden does needs root. The ports below 1024 (SMB's 445 and rpcbind's 111, both off
# by default) can be bound in a container because Docker sets net.ipv4.ip_unprivileged_port_start to 0; elsewhere,
# move the ports or grant the right.
RUN addgroup -S warden && adduser -S warden -G warden && chown -R warden:warden /app
USER warden

# Management API (9000); data planes: REST (8000), S3 (8001), WebSockets (8002), MCP over HTTP (8003),
# MCP over TCP (8004), RESP (6379); and, off by default, NFS (2049), its v3 services MOUNT (20048), NLM (32803),
# and rpcbind (111), and SMB (445). Ports come from the settings file; these are the defaults, and EXPOSE is
# documentation rather than enforcement.
EXPOSE 9000 8000 8001 8002 8003 8004 6379 2049 20048 32803 111 445

# Liveness: the process is up and its database is reachable. Compose checks readiness instead.
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl --fail --silent http://127.0.0.1:9000/v1.0/api/health || exit 1

ENTRYPOINT ["dotnet", "PepperX.Warden.dll"]
