#!/usr/bin/env bash
# Builds the plugin with Microsoft's .NET image; nothing is installed on this computer.
# dist/ holds everything Jellyfin needs: copy all its .dll files into the plugin folder.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p "$HOME/.cache/discover-nuget"
rm -rf dist
docker run --rm -u "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e NUGET_PACKAGES=/nuget \
  -v "$HOME/.cache/discover-nuget:/nuget" -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet build -c Release -o dist --nologo -v q
# Keep only the plugin and the torrent engine it ships with; Jellyfin provides everything else.
find dist -type f ! -name 'Jellyfin.Plugin.Discover.dll' ! -name 'MonoTorrent*.dll' ! -name 'ReusableTasks.dll' ! -name 'Mono.Nat.dll' -delete
ls -la dist/*.dll
