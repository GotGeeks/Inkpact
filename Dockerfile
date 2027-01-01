# syntax=docker/dockerfile:1
# Inkpact: the server, the web bundle and the Yjs sidecar in one image. Runs as a non-root user and works with a
# read-only root filesystem: only /data (Data Protection keys, pre-migration backups, attachments) and /tmp need to
# be writable.
#   docker build -t inkpact .
# Tags are pinned with their digest; Dependabot's docker ecosystem moves them. Node's tag names its full version: Dependabot
# never proposes a tag again after its pull request was closed, and a tag such as 26-bookworm-slim stays the same with
# every release (closing one in October kept Node on 26.13.0, past two security releases).

# The web bundle.
FROM node:26.15.1-bookworm-slim@sha256:91800df00693b328158b9ed5ed77eb28d63afdba500fed37789eed57dc17e214 AS web
WORKDIR /src
# Node 25 and later no longer ship Corepack: pnpm comes from npm, at the version packageManager names.
COPY package.json pnpm-lock.yaml pnpm-workspace.yaml ./
RUN npm install --global "pnpm@$(node -p "require('./package.json').packageManager.split('@')[1]")"
# Manifests first, so the dependency layer is only rebuilt when they change.
COPY web/package.json web/
COPY server/sidecar/package.json server/sidecar/
RUN --mount=type=cache,id=pnpm,target=/root/.local/share/pnpm/store \
    pnpm install --frozen-lockfile --filter web...
COPY web web
# The build type-checks the tests too, and the import's contract test uses the sidecar's builder.
COPY server/sidecar/src server/sidecar/src
RUN pnpm --filter web build

# The sidecar with its production dependencies. `pnpm deploy` puts the store inside the folder, so the sidecar's
# permission model needs no path outside it.
FROM node:26.15.1-bookworm-slim@sha256:91800df00693b328158b9ed5ed77eb28d63afdba500fed37789eed57dc17e214 AS sidecar
WORKDIR /src
COPY package.json pnpm-lock.yaml pnpm-workspace.yaml ./
RUN npm install --global "pnpm@$(node -p "require('./package.json').packageManager.split('@')[1]")"
COPY web/package.json web/
COPY server/sidecar server/sidecar
RUN --mount=type=cache,id=pnpm,target=/root/.local/share/pnpm/store \
    pnpm install --frozen-lockfile --filter sidecar... \
 && pnpm --filter sidecar deploy --prod /out

# The server. The SDK tag is the one in global.json (rollForward is disabled there).
FROM mcr.microsoft.com/dotnet/sdk:11.0.101@sha256:d50f6bd1a60bcc7a16eb0ea542e5663a7ddba5308a35f106c53e5c4465873831 AS server
WORKDIR /src
COPY global.json ./
COPY server/Directory.Build.props server/Directory.Packages.props server/
COPY server/src/Inkpact.Api/Inkpact.Api.csproj server/src/Inkpact.Api/
COPY server/src/Inkpact.Data/Inkpact.Data.csproj server/src/Inkpact.Data/
RUN dotnet restore server/src/Inkpact.Api/Inkpact.Api.csproj
COPY server/src server/src
# The import's allow-list and the words of the export's README are the client's, built into the server.
COPY web/src/editor/allowList.json web/src/editor/
COPY web/src/locales/en.json web/src/locales/nl.json web/src/locales/
# The version the app says it is (run B.8): a release's (0.1.0) or a build of main's (0.1.0+edge.abc1234). The assembly
# version takes only the numbers; the whole text is the informational version, which the app reads. Without it, a
# developer's build: 0.0.0-dev.
ARG INKPACT_VERSION=0.0.0-dev
RUN case "$INKPACT_VERSION" in *[!0-9A-Za-z.+-]*|'') echo "INKPACT_VERSION is not a version: $INKPACT_VERSION" >&2; exit 1;; esac \
 && dotnet publish server/src/Inkpact.Api/Inkpact.Api.csproj -c Release -o /out --no-restore \
      "-p:Version=${INKPACT_VERSION%%[-+]*}" "-p:InformationalVersion=$INKPACT_VERSION"

FROM mcr.microsoft.com/dotnet/aspnet:11.0-resolute@sha256:7307feb1b08419ff3d001b9f0280fbc090f5ec31f8de3caddac5b460e9e284a9 AS final

# pg_dump 19: a migration backs the database up first and refuses to run without it. pg_dump refuses a server that is newer
# than itself and takes older ones, so this is the newest major, also while the compose file has Postgres 18: the tools of 18
# restore its dumps. Not from the distribution, which has an older one. curl is for the health check, libatomic1 for the Node binary.
# The upgrade takes Ubuntu's security fixes that the base image does not have yet (Microsoft rebuilds it later).
# APT_REFRESH (the day, from image.yml) makes the layer cache run it again: with the same base digest a cached layer
# would otherwise keep the packages of the first build for good.
ARG APT_REFRESH=none
RUN echo "Packages as of ${APT_REFRESH}" \
 && apt-get update \
 && apt-get upgrade -y --no-install-recommends \
 && apt-get install -y --no-install-recommends ca-certificates curl gnupg libatomic1 \
 && install -d /usr/share/postgresql-common/pgdg \
 && curl -fsSL -o /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc https://www.postgresql.org/media/keys/ACCC4CF8.asc  && gpg --show-keys --with-colons /usr/share/postgresql-common/pgdg/apt.postgresql.org.asc | grep -q '^fpr:::::::::B97B0AFCAA1A47F044F244A07FCC7D46ACCC4CF8:$' \
 && . /etc/os-release \
 && echo "deb [signed-by=/usr/share/postgresql-common/pgdg/apt.postgresql.org.asc] https://apt.postgresql.org/pub/repos/apt ${VERSION_CODENAME}-pgdg main" > /etc/apt/sources.list.d/pgdg.list \
 && apt-get update \
 && apt-get install -y --no-install-recommends postgresql-client-19 \
 && apt-get purge -y gnupg \
 && apt-get autoremove -y \
 && rm -rf /var/lib/apt/lists/*

# Ubuntu 26.04's base layer ships Pebble, Canonical's service manager, as a Go binary outside any package, so the
# upgrade above never patches its Go runtime (Trivy flagged CVE-2026-97054). Nothing here runs it: the entrypoint is
# dotnet. Removed, not ignored.
RUN rm -rf /usr/bin/pebble /var/lib/pebble

# Node, for the sidecar: one binary from the official image.
COPY --from=web /usr/local/bin/node /usr/local/bin/node

WORKDIR /app
COPY --from=server /out ./
COPY --from=sidecar /out ./sidecar
COPY --from=web /src/web/dist ./wwwroot
# What fills a demo (deploy/docker-compose.demo.yml). The app itself never runs it.
COPY web/demo/seed.ts web/demo/sample.ts web/demo/tar.ts web/demo/fjord.png ./demo/
RUN install -d -o app -g app /data

# Kestrel listens on 8080 (the base image sets ASPNETCORE_HTTP_PORTS; a non-root user cannot bind 80). Keys,
# backups and attachments go on the /data volume.
ENV ASPNETCORE_URLS=http://+:8080 \
    ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_EnableDiagnostics=0 \
    DataProtection__KeysDirectory=/data/keys \
    Database__BackupDirectory=/data/backups \
    Attachments__Directory=/data/attachments \
    Import__Directory=/data/imports
VOLUME /data
EXPOSE 8080
USER app

# Ready, not only running: unhealthy when the database does not answer (Docker does not restart it; `docker ps` and
# Unraid's Docker tab show it). The start period covers the dump before a migration of a large library.
HEALTHCHECK --interval=30s --timeout=5s --start-period=5m --retries=3 \
    CMD curl -fsS http://127.0.0.1:8080/api/health/ready || exit 1

LABEL org.opencontainers.image.title="Inkpact" \
      org.opencontainers.image.description="Self-hosted, multi-user notes with real-time collaborative editing" \
      org.opencontainers.image.source="https://github.com/GotGeeks/Inkpact" \
      org.opencontainers.image.licenses="AGPL-3.0-only"

ENTRYPOINT ["dotnet", "Inkpact.Api.dll"]
