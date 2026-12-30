FROM mcr.microsoft.com/dotnet/sdk:10.0 AS sdk
WORKDIR /work
COPY Directory.Build.props ./
COPY src/DeviceRepo.Core/*.csproj src/DeviceRepo.Core/
COPY src/DeviceRepo.Server/*.csproj src/DeviceRepo.Server/
COPY src/DeviceRepo.Updater/*.csproj src/DeviceRepo.Updater/
RUN dotnet restore src/DeviceRepo.Server && dotnet restore src/DeviceRepo.Updater
COPY src src
# Only for tests of the update. Normally the version is in Directory.Build.props.
ARG VERSION=
ARG RELEASE_KEY=
RUN if [ -n "$RELEASE_KEY" ]; then printf '%s\n' "$RELEASE_KEY" > src/DeviceRepo.Core/Updates/release-key.pem; fi
RUN mkdir /empty

FROM sdk AS build-server
RUN dotnet publish src/DeviceRepo.Server -c Release -o /app --no-restore ${VERSION:+-p:Version=$VERSION}

FROM sdk AS build-updater
RUN dotnet publish src/DeviceRepo.Updater -c Release -o /app --no-restore

# The optional update helper. It is built only for "docker compose --profile updater", and the Update button never replaces it.
FROM mcr.microsoft.com/dotnet/runtime:10.0 AS updater
WORKDIR /app
COPY --from=build-updater /app .
COPY LICENSE NOTICE packaging/licences/libraries.txt licences/
ENV DOTNET_EnableDiagnostics=0
ENTRYPOINT ["dotnet", "DeviceRepo.Updater.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS server
WORKDIR /app
COPY --from=build-server /app .
# .NET and the fonts of the web page bring their own.
COPY LICENSE NOTICE packaging/licences/libraries.txt licences/
# The server runs as the image's ordinary user, not as root.
COPY --from=sdk --chown=$APP_UID:$APP_UID /empty /data
COPY --from=sdk --chown=$APP_UID:$APP_UID /empty /downloads
COPY --from=sdk --chown=$APP_UID:$APP_UID /empty /snapshots
ENV DATA_DIR=/data DOWNLOADS_DIR=/downloads BACKUPS_DIR=/backups HTTP_PORTS=8080 HTTPS_PORTS=8443
VOLUME /data
EXPOSE 8080 8443
USER $APP_UID
# The server renews this file while it listens and can read its library. That works for any port and certificate.
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --start-interval=2s CMD ["bash", "-c", "test -n \"$(find /tmp/device-repo-ready -mmin -1)\""]
ENTRYPOINT ["dotnet", "DeviceRepo.Server.dll"]
