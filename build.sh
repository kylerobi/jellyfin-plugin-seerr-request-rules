#!/usr/bin/env sh
# Builds the plugin with the official .NET SDK image, so nothing needs installing on the host.
# Output: ./dist/Jellyfin.Plugin.SeerrRequestRules.dll
set -e
cd "$(dirname "$0")"
docker run --rm -v "$PWD":/src -w /src mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet publish Jellyfin.Plugin.SeerrRequestRules/Jellyfin.Plugin.SeerrRequestRules.csproj -c Release -o /src/dist
sudo chown -R "$(id -u):$(id -g)" dist 2>/dev/null || true
echo "Built: dist/Jellyfin.Plugin.SeerrRequestRules.dll"
