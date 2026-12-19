# PepperX storage node.
#
# Build from the repository root so the build context includes src/:
#   docker build -f docker/storage/Dockerfile -t pepperx-storage .
#
# The image ships no settings file. Mount one at /app/pepperx-storage.json, or set the PEPPERX_STORAGE_NODE_* variables; the cluster key has
# no default, because a storage node without one would serve every object to anybody on its network.

FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build

WORKDIR /build

# Project files first: restore is the slow step and only needs to rerun when dependencies change.
COPY src/Directory.Build.props ./src/
COPY src/PepperX.StorageNode.Core/PepperX.StorageNode.Core.csproj ./src/PepperX.StorageNode.Core/
COPY src/PepperX.StorageNode.Server/PepperX.StorageNode.Server.csproj ./src/PepperX.StorageNode.Server/

RUN dotnet restore src/PepperX.StorageNode.Server/PepperX.StorageNode.Server.csproj

COPY src/PepperX.StorageNode.Core/ ./src/PepperX.StorageNode.Core/
COPY src/PepperX.StorageNode.Server/ ./src/PepperX.StorageNode.Server/

RUN dotnet publish src/PepperX.StorageNode.Server/PepperX.StorageNode.Server.csproj \
    -c Release \
    --no-restore \
    -o /publish

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine AS runtime

LABEL org.opencontainers.image.title="PepperX storage node" \
      org.opencontainers.image.description="Stores replicated and erasure-coded shards for PepperX controllers" \
      org.opencontainers.image.licenses="MIT"

# curl is used by the healthcheck below.
RUN apk add --no-cache curl

WORKDIR /app
COPY --from=build /publish ./

# Shards live here. Mount one volume per disk. Without one, deleting the container destroys its copies.
ENV PEPPERX_STORAGE_NODE_VOLUMES=/data/volume1
RUN mkdir -p /data/volume1

# Run unprivileged.
RUN addgroup -S pepperx && adduser -S pepperx -G pepperx && chown -R pepperx:pepperx /app /data
USER pepperx

# For controllers only. Keep it on a private network.
EXPOSE 8010

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl --fail --silent http://127.0.0.1:8010/v1.0/api/health || exit 1

ENTRYPOINT ["dotnet", "PepperX.StorageNode.Server.dll"]
