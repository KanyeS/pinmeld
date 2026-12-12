# syntax=docker/dockerfile:1
# Build context: repository root.  docker build -f deploy/Dockerfile -t pinmeld-server .

# Web viewer: static files that end up in the server's wwwroot. Also mermaid's parser as one script
# (DiagramCheck/diagram-check.js), which the server runs in its embedded V8 engine to check docs' diagrams. And the site
# map crawler (/app/crawler): one script for Node, axe-core's script, and Playwright (plain JavaScript, copied from the
# workspace's own install, so it's the lockfile's version).
FROM --platform=$BUILDPLATFORM node:26-alpine AS client
WORKDIR /src/client
COPY client/ ./
RUN npm install -g --no-audit --no-fund "pnpm@$(node -p 'require("./package.json").engines.pnpm')" \
 && pnpm install --frozen-lockfile \
 && pnpm --filter @pinmeld/viewer build \
 && pnpm --filter @pinmeld/diagrams build \
 && pnpm --filter @pinmeld/crawler build \
 && mkdir -p /out/crawler/node_modules \
 && cp apps/crawler/dist/*.mjs apps/crawler/dist/axe.js /out/crawler/ \
 && cp -rL apps/crawler/node_modules/playwright-core /out/crawler/node_modules/ \
 && printf '{"type":"module"}' > /out/crawler/package.json

# Node for the crawler: the same major version as the build, a glibc build to suit the final image.
FROM node:26-bookworm-slim AS node

# The SDK stage runs on the build machine's own architecture and cross-compiles for the
# target (amd64/arm64). Multi-arch images build fast, with no QEMU emulation.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0-dev
ARG TARGETARCH
WORKDIR /src

# Restore first so the layer is cached when only source code changes.
COPY server/global.json server/Directory.Build.props server/Directory.Packages.props server/Pinmeld.slnx server/
COPY server/src/Pinmeld.Domain/Pinmeld.Domain.csproj server/src/Pinmeld.Domain/
COPY server/src/Pinmeld.Infrastructure/Pinmeld.Infrastructure.csproj server/src/Pinmeld.Infrastructure/
COPY server/src/Pinmeld.Api/Pinmeld.Api.csproj server/src/Pinmeld.Api/
RUN dotnet restore server/src/Pinmeld.Api/Pinmeld.Api.csproj -a $TARGETARCH

# Analyzer settings live in the repository root's .editorconfig.
COPY .editorconfig ./
COPY server/src/ server/src/
COPY --from=client /src/server/src/Pinmeld.Api/wwwroot server/src/Pinmeld.Api/wwwroot
COPY --from=client /src/server/src/Pinmeld.Api/DiagramCheck server/src/Pinmeld.Api/DiagramCheck
RUN dotnet publish server/src/Pinmeld.Api/Pinmeld.Api.csproj \
      -c Release --no-restore -a $TARGETARCH --no-self-contained -o /app \
      -p:Version=${VERSION} -p:InformationalVersion=${VERSION}
# The data directory is prepared here, to be copied in owned by the server's user.
RUN mkdir -p /data-root/data /data-root/crawler-key /data-root/updater-key

# Ubuntu 24.04 with the ASP.NET runtime. Not the chiseled image, because the site map crawler needs Chromium and its system
# libraries. The server runs as a non-root user (uid 1654, "app"). One image, two containers: the server (the default
# entrypoint) and the crawler (`node /app/crawler/crawler.mjs`, docker compose service "crawler", with no access to /data).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble AS final
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=client /out/crawler /app/crawler
# Chromium's headless shell (Playwright's build, matching its version) and the libraries and fonts it needs; time zone
# data for site maps' schedules; libatomic for Node.
ENV PLAYWRIGHT_BROWSERS_PATH=/ms-playwright
RUN apt-get update \
 && apt-get install -y --no-install-recommends tzdata libatomic1 \
 && node /app/crawler/node_modules/playwright-core/cli.js install-deps chromium-headless-shell \
 && node /app/crawler/node_modules/playwright-core/cli.js install chromium-headless-shell \
 && rm -rf /var/lib/apt/lists/* /tmp/* /ms-playwright/ffmpeg-* \
 && chmod -R a+rX /ms-playwright
WORKDIR /app
COPY --from=build /app .
# /data holds the SQLite database and stored snapshots. Mount a volume here.
# A fresh named volume inherits this ownership, so the non-root user can write to it.
COPY --from=build --chown=1654:1654 /data-root/data /data
# /crawler-key holds the key the crawler container signs in with: the server writes it, readable by its group only.
COPY --from=build --chown=1654:1654 --chmod=750 /data-root/crawler-key /crawler-key
# /updater-key likewise, for the updater (an opt-in container, docker compose --profile updates), which reads it as root.
COPY --from=build --chown=1654:1654 --chmod=750 /data-root/updater-key /updater-key
# Workstation GC + conserve-memory keep the footprint small (the server targets 512 MB hosts).
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ConnectionStrings__Database="Data Source=/data/pinmeld.db" \
    DOTNET_gcServer=0 \
    DOTNET_GCConserveMemory=5 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
EXPOSE 8080
VOLUME ["/data"]
USER 1654
ENTRYPOINT ["dotnet", "Pinmeld.Api.dll"]
