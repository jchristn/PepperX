# PepperX server node.
#
# Build from the repository root so the build context includes src/:
#   docker build -f docker/server/Dockerfile -t pepperx-server .
#
# The image ships no settings file of its own. A node reads ./pepperx.json from its working
# directory, so mount one at /app/pepperx.json -- baking configuration into the image would mean
# rebuilding to change a port, and would put a database password in an image layer.

FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build

WORKDIR /build

# Project files first: restore is the slow step and only needs to rerun when dependencies change.
COPY src/Directory.Build.props ./src/
COPY src/PepperX.Core/PepperX.Core.csproj ./src/PepperX.Core/
COPY src/PepperX.StorageNode.Core/PepperX.StorageNode.Core.csproj ./src/PepperX.StorageNode.Core/
COPY src/PepperX.Server/PepperX.Server.csproj ./src/PepperX.Server/

RUN dotnet restore src/PepperX.Server/PepperX.Server.csproj

COPY src/PepperX.Core/ ./src/PepperX.Core/
COPY src/PepperX.StorageNode.Core/ ./src/PepperX.StorageNode.Core/
COPY src/PepperX.Server/ ./src/PepperX.Server/

RUN dotnet publish src/PepperX.Server/PepperX.Server.csproj \
    -c Release \
    --no-restore \
    -o /publish

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS runtime

LABEL org.opencontainers.image.title="PepperX" \
      org.opencontainers.image.description="High-performance key-value store with rich metadata, immutable extents, and dual persistence" \
      org.opencontainers.image.licenses="MIT"

# curl is used by the healthcheck below and is genuinely useful when debugging a node from inside
# its own container. krb5-libs is the GSSAPI library (libgssapi_krb5.so.2) Npgsql probes for at its
# first PostgreSQL connection; without it every start logs "Cannot load library libgssapi_krb5.so.2".
RUN apk add --no-cache curl icu-libs krb5-libs

# Globalization stays on: object keys, container names, and metadata are user data in any language,
# and invariant mode would change how they compare and sort.
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

WORKDIR /app
COPY --from=build /publish ./

# The in-process storage node keeps its shards here. Mount a volume: without one, deleting the container
# destroys the objects, and the metadata database would then describe extents that no longer exist. A
# controller whose storage nodes are separate containers (Storage.Distributed.Seeds) keeps nothing here.
RUN mkdir -p /app/data/storage

# Run unprivileged. Nothing the server does needs root; it writes only its settings file and the
# directory above.
RUN addgroup -S pepperx && adduser -S pepperx -G pepperx && chown -R pepperx:pepperx /app
USER pepperx

# REST, S3, WebSockets, MCP (HTTP), MCP (TCP), RESP; and, off by default, NFS (2049), its v3 services MOUNT
# (20048), NLM (32803), and rpcbind (111), and SMB (445). Docker lets an unprivileged user bind ports below 1024
# in a container (net.ipv4.ip_unprivileged_port_start is 0); elsewhere, move the ports or grant the right. Ports
# come from the mounted settings file; these are the defaults, and EXPOSE is documentation rather than enforcement.
EXPOSE 8000 8001 8002 8003 8004 6379 2049 20048 32803 111 445

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl --fail --silent http://127.0.0.1:8000/v1.0/api/health || exit 1

ENTRYPOINT ["dotnet", "PepperX.Server.dll"]
