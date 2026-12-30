# The relay's image, from the released program: updater.sh puts verdict-relay and appsettings.json, both checked
# against the release's SHA256SUMS, next to this file and builds it.
FROM mcr.microsoft.com/dotnet/runtime-deps:10.0
WORKDIR /app
COPY verdict-relay appsettings.json ./
ENV Relay__DataFolder=/data \
    Relay__BackupFolder=/data/backups
# As root: the data folder belongs to the app user, so a fresh volume (which copies this folder) is writable.
RUN mkdir -p /data && chown $APP_UID:$APP_UID /data
VOLUME ["/data"]
USER $APP_UID
HEALTHCHECK --interval=60s --timeout=5s --retries=3 CMD ["./verdict-relay", "--health-check"]
ENTRYPOINT ["./verdict-relay"]
