# Multi-stage build for .NET 11 NetworkMonitor Server
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:11.0 AS build
ARG TARGETARCH
WORKDIR /src

COPY NetworkMonitor.slnx ./
COPY server/NetworkMonitor.Core/NetworkMonitor.Core.csproj server/NetworkMonitor.Core/
COPY server/NetworkMonitor.Infrastructure/NetworkMonitor.Infrastructure.csproj server/NetworkMonitor.Infrastructure/
COPY server/NetworkMonitor.Web/NetworkMonitor.Web.csproj server/NetworkMonitor.Web/

RUN if [ -n "$TARGETARCH" ]; then \
      dotnet restore server/NetworkMonitor.Web/NetworkMonitor.Web.csproj -a "$TARGETARCH"; \
    else \
      dotnet restore server/NetworkMonitor.Web/NetworkMonitor.Web.csproj; \
    fi

COPY server/NetworkMonitor.Core/ server/NetworkMonitor.Core/
COPY server/NetworkMonitor.Infrastructure/ server/NetworkMonitor.Infrastructure/
COPY server/NetworkMonitor.Web/ server/NetworkMonitor.Web/

RUN if [ -n "$TARGETARCH" ]; then \
      dotnet publish server/NetworkMonitor.Web/NetworkMonitor.Web.csproj -c Release -a "$TARGETARCH" -o /app/publish --no-restore; \
    else \
      dotnet publish server/NetworkMonitor.Web/NetworkMonitor.Web.csproj -c Release -o /app/publish --no-restore; \
    fi

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
LABEL org.opencontainers.image.source="https://github.com/msolimanacc/NetworkMonitor"
LABEL org.opencontainers.image.description="NetworkMonitor Default-Deny DNS Gatekeeper & Admin Server"
WORKDIR /app

# Install curl for container healthcheck, util-linux for setpriv (drops root -> 'app' with ambient CAP_NET_BIND_SERVICE),
# and pre-create writable DataProtection key dir for non-root user 'app'.
RUN apt-get update && apt-get install -y --no-install-recommends curl util-linux \
    && mkdir -p /app/dataprotection-keys \
    && chown -R app:app /app/dataprotection-keys \
    && chmod 0700 /app/dataprotection-keys \
    && rm -rf /var/lib/apt/lists/*

COPY --from=build --chown=app:app /app/publish .

ENV ASPNETCORE_URLS=http://127.0.0.1:8080
ENV DOTNET_EnableDiagnostics=0

EXPOSE 8080
EXPOSE 53/udp
EXPOSE 53/tcp

# Drop from root to non-root 'app' at exec time, keeping only ambient CAP_NET_BIND_SERVICE for port 53
# (compatible with network_mode: host + no-new-privileges:true, where file caps and net.* sysctls do not apply).
ENTRYPOINT ["setpriv", "--reuid=app", "--regid=app", "--clear-groups", "--inh-caps=+net_bind_service", "--ambient-caps=+net_bind_service", "--no-new-privs", "dotnet", "NetworkMonitor.Web.dll"]
