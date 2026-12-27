# The load generator of bench/scripts.sh: Test.Performance, built from the repository root.
# Not a product image: bench/scripts.sh builds it under a name of its own and removes it.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /build
COPY src/Directory.Build.props ./src/
COPY src/PepperX.Core/PepperX.Core.csproj ./src/PepperX.Core/
COPY src/PepperX.StorageNode.Core/PepperX.StorageNode.Core.csproj ./src/PepperX.StorageNode.Core/
COPY src/PepperX.Server/PepperX.Server.csproj ./src/PepperX.Server/
COPY src/Test.Performance/Test.Performance.csproj ./src/Test.Performance/
RUN dotnet restore src/Test.Performance/Test.Performance.csproj
COPY src/PepperX.Core/ ./src/PepperX.Core/
COPY src/PepperX.StorageNode.Core/ ./src/PepperX.StorageNode.Core/
COPY src/PepperX.Server/ ./src/PepperX.Server/
COPY src/Test.Shared/S3RawSigner.cs ./src/Test.Shared/
COPY src/Test.Performance/ ./src/Test.Performance/
RUN dotnet publish src/Test.Performance/Test.Performance.csproj -c Release --no-restore -o /publish

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS runtime
WORKDIR /app
COPY --from=build /publish ./
ENV HOME=/tmp
ENTRYPOINT ["dotnet", "Test.Performance.dll"]
