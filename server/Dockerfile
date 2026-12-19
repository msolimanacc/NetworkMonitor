# Multi-stage build for .NET 11 NetworkMonitor Server
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS build
WORKDIR /src

COPY NetworkMonitor.slnx ./
COPY server/NetworkMonitor.Core/NetworkMonitor.Core.csproj server/NetworkMonitor.Core/
COPY server/NetworkMonitor.Infrastructure/NetworkMonitor.Infrastructure.csproj server/NetworkMonitor.Infrastructure/
COPY server/NetworkMonitor.Web/NetworkMonitor.Web.csproj server/NetworkMonitor.Web/

RUN dotnet restore server/NetworkMonitor.Web/NetworkMonitor.Web.csproj

COPY server/NetworkMonitor.Core/ server/NetworkMonitor.Core/
COPY server/NetworkMonitor.Infrastructure/ server/NetworkMonitor.Infrastructure/
COPY server/NetworkMonitor.Web/ server/NetworkMonitor.Web/

RUN dotnet publish server/NetworkMonitor.Web/NetworkMonitor.Web.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app

COPY --from=build /app/publish .

ENV ASPNETCORE_URLS=http://127.0.0.1:8080
ENV DOTNET_EnableDiagnostics=0

EXPOSE 8080
EXPOSE 53/udp
EXPOSE 53/tcp

ENTRYPOINT ["dotnet", "NetworkMonitor.Web.dll"]
