# syntax=docker/dockerfile:1
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props ./
COPY src/TrueNasAdminMcp/TrueNasAdminMcp.csproj src/TrueNasAdminMcp/packages.lock.json src/TrueNasAdminMcp/
RUN dotnet restore src/TrueNasAdminMcp/TrueNasAdminMcp.csproj --locked-mode

COPY src/TrueNasAdminMcp/ src/TrueNasAdminMcp/
RUN dotnet publish src/TrueNasAdminMcp/TrueNasAdminMcp.csproj \
    --configuration Release \
    --no-restore \
    --output /app/publish \
    -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
LABEL org.opencontainers.image.title="TrueNAS Admin MCP" \
      org.opencontainers.image.description="Authenticated Streamable HTTP MCP server for TrueNAS administration" \
      org.opencontainers.image.source="https://github.com/gitdonohue/TrueNasAdminMcpApp" \
      org.opencontainers.image.url="https://github.com/gitdonohue/TrueNasAdminMcpApp" \
      org.opencontainers.image.licenses="MIT"

WORKDIR /app
COPY --from=build --chown=1000:1000 /app/publish .
COPY LICENSE /licenses/LICENSE
RUN mkdir -p /data && chown 1000:1000 /data

ENV ASPNETCORE_URLS=http://+:8081 \
    Mcp__DataDirectory=/data \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_CLI_HOME=/tmp \
    HOME=/tmp

USER 1000:1000
EXPOSE 8081 8082 8083 8443

HEALTHCHECK --interval=30s --timeout=10s --start-period=10s --retries=3 \
    CMD ["dotnet", "TrueNasAdminMcp.dll", "--health-check"]

ENTRYPOINT ["dotnet", "TrueNasAdminMcp.dll"]
