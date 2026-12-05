FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/ src/
RUN find src -type d \( -name bin -o -name obj \) -prune -exec rm -rf {} + \
    && dotnet publish src/Fermata.Web/Fermata.Web.csproj -c Release -o /publish

FROM eclipse-temurin:21-jdk AS jdk

FROM mcr.microsoft.com/dotnet/aspnet:10.0
ARG AUDIVERIS_URL=https://github.com/Audiveris/audiveris/releases/download/5.6.2/Audiveris-5.6.2-ubuntu22.04-x86_64.deb
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        ca-certificates curl ffmpeg poppler-utils tesseract-ocr-eng \
        libfreetype6 libfontconfig1 libxext6 libxrender1 libxtst6 libxi6 \
    && rm -rf /var/lib/apt/lists/* \
    && curl --fail --location --retry 3 "$AUDIVERIS_URL" -o audiveris.deb \
    && dpkg-deb -x audiveris.deb / \
    && rm audiveris.deb \
    && jar_dir="$(dirname "$(find /opt -name audiveris.jar -type f -print -quit)")" \
    && test -f "$jar_dir/audiveris.jar" \
    && ln -s "$jar_dir" /opt/fermata-audiveris \
    && mkdir -p /app/models /app/local_adls \
    && chown "$APP_UID" /app /app/models /app/local_adls
COPY --from=jdk /opt/java/openjdk /opt/java/openjdk
COPY --from=build /publish/ ./
ENV JAVA_HOME=/opt/java/openjdk \
    PATH=/opt/java/openjdk/bin:$PATH \
    AUDIVERIS_HOME=/opt/fermata-audiveris \
    FERMATA_MODELS_DIR=/app/models \
    ASPNETCORE_HTTP_PORTS=8770
USER $APP_UID
VOLUME ["/app/models"]
EXPOSE 8770
ENTRYPOINT ["dotnet", "Fermata.Web.dll"]
