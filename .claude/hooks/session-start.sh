#!/bin/bash
# Installs the .NET SDK and restores NuGet packages in Claude Code cloud
# sessions. The cloud network policy blocks the dotnet-install script's
# download host, so the SDK comes from the Ubuntu package feed instead.
#
# Cloud sessions run on Linux: `dotnet build` and `dotnet format` work there
# (Directory.Build.props sets EnableWindowsTargeting), but the tests need the
# Windows desktop runtime, packaging the .esriAddinX needs Visual Studio's
# MSBuild, and running the add-in needs ArcGIS Pro.
set -euo pipefail

if [ "${CLAUDE_CODE_REMOTE:-}" != "true" ]; then
  exit 0
fi

if ! command -v dotnet >/dev/null 2>&1 || ! dotnet --list-sdks | grep -q '^10\.'; then
  export DEBIAN_FRONTEND=noninteractive
  apt-get update -qq
  apt-get install -y -qq dotnet-sdk-10.0
fi

cd "$CLAUDE_PROJECT_DIR"

# While tools/s100-server.json lists `packages`, the EncDotNet.S100 packages
# are packed from its commit before the first restore (nuget.config reads
# artifacts/s100-packages). tools/build-server.ps1 does that, and skips the
# work when the packages are already at the pinned commit.
#
# PowerShell comes as a .NET tool, pinned: the latest PowerShell tool package
# doesn't install with `dotnet tool install` ("DotnetToolSettings.xml was not
# found"). 7.5 targets .NET 9 and only the .NET 10 runtime is installed, so
# pwsh runs with DOTNET_ROLL_FORWARD=Major.
PWSH_VERSION=7.5.4
export PATH="$PATH:$HOME/.dotnet/tools"
if grep -q '"packages"' tools/s100-server.json; then
  installed="$(dotnet tool list --global | awk 'tolower($1) == "powershell" { print $2 }')"
  if [ "$installed" != "$PWSH_VERSION" ]; then
    if [ -n "$installed" ]; then
      dotnet tool uninstall --global PowerShell >/dev/null
    fi
    dotnet tool install --global PowerShell --version "$PWSH_VERSION" >/dev/null
  fi
  DOTNET_ROLL_FORWARD=Major "$HOME/.dotnet/tools/pwsh" -NoProfile -File tools/build-server.ps1 -PackagesOnly
fi

dotnet restore EncDotNet.ArcGIS.slnx --verbosity quiet
