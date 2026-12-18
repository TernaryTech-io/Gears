# The Gears server, with the Studio in its wwwroot.
#
#   docker build -t ternary-gears .
#
# The runtime image is the .NET SDK, not just ASP.NET: Gears builds, packs and runs the projects
# it generates (dotnet, git). It also carries a NuGet feed (/app/packages) with the Ternary.*
# packages those projects restore: their nuget.config takes Ternary.* from that feed only.

ARG DOTNET_VERSION=10.0
ARG NODE_VERSION=22

# ---- The Studio (Vue, Vite) -------------------------------------------------------------------
FROM node:${NODE_VERSION}-alpine AS studio
WORKDIR /src/web/studio
COPY web/studio/package.json web/studio/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/studio/ ./
# Builds into ../../src/Ternary.Gears.Server/wwwroot (vite.config.ts).
RUN npm run build

# ---- The server, and the package feed for generated projects -----------------------------------
FROM mcr.microsoft.com/dotnet/sdk:${DOTNET_VERSION} AS build
WORKDIR /src
# THIRD-PARTY-NOTICES.md is published with the server (the SMB connector's LGPL notice among them).
COPY Directory.Build.props Directory.Packages.props nuget.config THIRD-PARTY-NOTICES.md ./
COPY build/package-feed.txt build/check-feed.cs build/
COPY src/ src/
RUN dotnet publish src/Ternary.Gears.Server/Ternary.Gears.Server.csproj -c Release -o /app --nologo

# The feed generated projects restore every Ternary.* package from (build/package-feed.txt, shared
# with build/pack-local.ps1), all at the version this Gears builds with (TernaryDataVersion in
# Directory.Packages.props, stamped into the server too): Gears' own packages packed here, the
# Ternary.Data packages from nuget.org. build/check-feed.cs then fails the build if a listed
# package, or a Ternary.* dependency of one, is missing, as a generated project's restore would.
RUN set -eu; \
    version=$(dotnet msbuild src/Ternary.Gears.Core -getProperty:TernaryDataVersion -nologo | tr -d '[:space:]'); \
    test -n "$version"; \
    echo "Ternary.Data $version"; \
    for project in $(awk '$1 == "pack" { print $2 }' build/package-feed.txt); do \
        dotnet pack src/$project -c Release -o /feed -p:Version=$version --nologo -v quiet; \
    done; \
    mkdir -p /tmp/download; \
    { echo '<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'; \
      echo '<ManagePackageVersionsCentrally>false</ManagePackageVersionsCentrally></PropertyGroup><ItemGroup>'; \
      for id in $(awk '$1 == "download" { print $2 }' build/package-feed.txt); do \
          echo "<PackageDownload Include=\"$id\" Version=\"[$version]\" />"; \
      done; \
      echo '</ItemGroup></Project>'; } > /tmp/download/download.csproj; \
    dotnet restore /tmp/download/download.csproj --packages /tmp/download/packages --configfile nuget.config; \
    find /tmp/download/packages -name '*.nupkg' -exec cp {} /feed/ \; ; \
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
COPY --from=studio /src/src/Ternary.Gears.Server/wwwroot ./wwwroot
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
ENTRYPOINT ["gears-entrypoint", "dotnet", "Ternary.Gears.Server.dll"]
