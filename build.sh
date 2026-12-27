#!/usr/bin/env bash
# Builds the plugin with Microsoft's .NET image; nothing is installed on this computer.
set -euo pipefail
cd "$(dirname "$0")"
mkdir -p "$HOME/.cache/discover-nuget"
docker run --rm -u "$(id -u):$(id -g)" -e HOME=/tmp -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e NUGET_PACKAGES=/nuget \
  -v "$HOME/.cache/discover-nuget:/nuget" -v "$PWD:/src" -w /src mcr.microsoft.com/dotnet/sdk:10.0 \
  dotnet build -c Release -o dist --nologo -v q
ls -la dist/*.dll
