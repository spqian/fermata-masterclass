FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props ./
COPY src/ src/
RUN find src -type d \( -name bin -o -name obj \) -prune -exec rm -rf {} + \
    && dotnet publish src/Fermata.Web/Fermata.Web.csproj -c Release -o /publish

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
RUN apt-get update \
    && apt-get install -y --no-install-recommends \
        ca-certificates curl ffmpeg poppler-utils python3 python3-venv libgomp1 \
    && rm -rf /var/lib/apt/lists/* \
    && python3 -m venv /opt/homr \
    && /opt/homr/bin/pip install --no-cache-dir --upgrade pip \
    && /opt/homr/bin/pip install --no-cache-dir "homr[cpu]" \
    && /opt/homr/bin/homr --init --no-title \
    && chmod -R a+rX /opt/homr \
    && mkdir -p /app/models /app/local_adls \
    && chown "$APP_UID" /app /app/models /app/local_adls
COPY --from=build /publish/ ./
ENV PATH=/opt/homr/bin:$PATH \
    HOMR_PATH=/opt/homr/bin/homr \
    FERMATA_MODELS_DIR=/app/models \
    MASTERCLASS_STORAGE_BACKEND=adls \
    ASPNETCORE_HTTP_PORTS=8770
USER $APP_UID
RUN ffmpeg -version && pdftoppm -v && homr --help
VOLUME ["/app/models"]
EXPOSE 8770
ENTRYPOINT ["dotnet", "Fermata.Web.dll"]
