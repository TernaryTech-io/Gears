# The Gears server, with the Studio in its wwwroot.
#
#   docker build -t ternary-gears .
#
# The runtime image is the .NET SDK, not just ASP.NET: Gears builds, packs and runs the projects
# it generates (dotnet, git). It also carries a NuGet feed (/app/packages) with the Gears.*
# packages those projects restore: their nuget.config takes Gears.* from that feed only.
#
# The sources are git submodules: git submodule update --init --recursive before building.

ARG DOTNET_VERSION=10.0
ARG NODE_VERSION=22

# ---- The Studio (Vue, Vite) -------------------------------------------------------------------
FROM node:${NODE_VERSION}-alpine AS studio
WORKDIR /src/src/Studio
COPY src/Studio/package.json src/Studio/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY src/Studio/ ./
# Builds into ../Server/wwwroot (vite.config.ts). Node's own heap limit depends on the machine's
# memory, and is too small for this build on one with 12 GB.
RUN NODE_OPTIONS=--max-old-space-size=4096 npm run build

# ---- The server, and the package feed for generated projects -----------------------------------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
# THIRD-PARTY-NOTICES.md is published with the server (the SMB connector's LGPL notice among them).
COPY Directory.Build.props Directory.Packages.props nuget.config THIRD-PARTY-NOTICES.md ./
COPY build/package-feed.txt build/check-feed.cs build/
COPY src/ src/
RUN dotnet publish src/Server/Gears.Server.csproj -c Release -o /app --nologo

# The feed generated projects restore every Gears.* package from (build/package-feed.txt, shared
# with build/pack-local.ps1), all packed here at the version this Gears is (GearsDataVersion:
# VersionPrefix in Directory.Build.props, stamped into the server too). build/check-feed.cs then
# fails the build if a listed package, or a Gears.* dependency of one, is missing, as a generated
# project's restore would.
RUN set -eu; \
    version=$(dotnet msbuild src/Core -getProperty:GearsDataVersion -nologo | tr -d '[:space:]'); \
    test -n "$version"; \
    echo "Gears $version"; \
    for id in $(awk '$1 == "pack" { print $2 }' build/package-feed.txt); do \
        project=$(find src -name "$id.csproj"); \
        test -n "$project" || { echo "$id has no project under src (are the submodules checked out?)" >&2; exit 1; }; \
        dotnet pack "$project" -c Release -o /feed -p:Version=$version --nologo -v quiet; \
    done; \
    ls /feed; \
    mkdir -p /tmp/check && cp build/check-feed.cs /tmp/check/ && cd /tmp/check; \
    dotnet run check-feed.cs -- /feed /src/build/package-feed.txt "$version"

# ---- Runtime ---------------------------------------------------------------------------------------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends git \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /app ./
COPY --from=build /feed ./packages
COPY --from=studio /src/src/Server/wwwroot ./wwwroot
COPY --chmod=755 build/docker/entrypoint.sh /usr/local/bin/gears-entrypoint

# Everything Gears keeps (Data Protection keys, project repositories, environments, hosts) is
# under /app/data: mount a volume or a host folder there. The entrypoint runs Gears as the
# folder's owner (the image's app user for a volume), never as root.
RUN mkdir -p /app/data && chown -R app:app /app/data

ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_NOLOGO=1 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    Gears__DataPath=/app/data \
    Gears__Workspaces__PackageFeed=/app/packages

EXPOSE 8080
VOLUME ["/app/data"]
ENTRYPOINT ["gears-entrypoint", "dotnet", "Gears.Server.dll"]
