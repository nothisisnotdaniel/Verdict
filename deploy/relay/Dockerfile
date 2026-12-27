# The Verdict relay as a container (docs/relay.md, "Install"). Build from the repo root:
#   docker build -f deploy/relay/Dockerfile -t verdict-relay .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY . .
RUN dotnet publish src/Verdict.Relay -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
# Inside the container the relay listens on all interfaces; compose.yaml publishes it on the host's loopback only.
# The unprefixed Urls variable wins over appsettings.json's loopback Urls; the ASPNETCORE_ prefixed host variable
# loses to it.
ENV Urls=http://0.0.0.0:5480 \
    Relay__DataFolder=/data \
    Relay__BackupFolder=/data/backups
# As root: the data folder belongs to the app user, so a fresh volume (which copies this folder) is writable.
RUN mkdir -p /data && chown $APP_UID:$APP_UID /data
VOLUME ["/data"]
EXPOSE 5480
USER $APP_UID
HEALTHCHECK --interval=60s --timeout=5s --retries=3 CMD ["dotnet", "verdict-relay.dll", "--health-check"]
ENTRYPOINT ["dotnet", "verdict-relay.dll"]
