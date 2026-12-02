FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source
COPY src/Aria2Fast.Web/Aria2Fast.Web.csproj src/Aria2Fast.Web/
RUN dotnet restore src/Aria2Fast.Web/Aria2Fast.Web.csproj
COPY src/Aria2Fast.Web/ src/Aria2Fast.Web/
# Release images pass the tag (--build-arg APP_VERSION=v1.2.3), shown in the app and compared with new releases.
# Without it the image reports a development build, which never offers updates.
ARG APP_VERSION=
RUN dotnet publish src/Aria2Fast.Web/Aria2Fast.Web.csproj -c Release --no-restore -o /out /p:UseAppHost=false ${APP_VERSION:+-p:InformationalVersion=$APP_VERSION}

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# --build-arg WITH_FFMPEG=true adds the distribution's ffmpeg for remuxing / transcoding in the media library, plus VAAPI
# drivers for hardware encoding with /dev/dri passed through (Mesa for AMD; Intel's iHD driver exists for amd64 only).
# NVENC needs no package here: the NVIDIA Container Toolkit mounts the driver libraries at run time.
ARG WITH_FFMPEG=false
USER root
RUN apt-get update && apt-get install -y --no-install-recommends aria2 ca-certificates curl tini \
    && if [ "$WITH_FFMPEG" = "true" ]; then \
         apt-get install -y --no-install-recommends ffmpeg mesa-va-drivers \
         && if [ "$(dpkg --print-architecture)" = "amd64" ]; then apt-get install -y --no-install-recommends intel-media-va-driver; fi; \
       fi \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /data /downloads && chown -R app:app /data /downloads
WORKDIR /app
COPY --from=build /out/ ./
COPY LICENSE.txt THIRD-PARTY-NOTICES.md ./
ENV ASPNETCORE_URLS=http://0.0.0.0:8080 \
    ARIA2FAST_DESKTOP=false \
    ARIA2FAST_DATA_DIR=/data \
    ARIA2FAST_DOWNLOAD_DIR=/downloads \
    DOTNET_EnableDiagnostics=0
USER app
EXPOSE 8080 16888/tcp 16888/udp
VOLUME ["/data", "/downloads"]
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 CMD curl --fail --silent http://127.0.0.1:8080/healthz || exit 1
ENTRYPOINT ["/usr/bin/tini", "--", "dotnet", "Aria2Fast.Web.dll"]
