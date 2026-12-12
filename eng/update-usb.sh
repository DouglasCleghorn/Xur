#!/usr/bin/env bash
set -euo pipefail
script_dir="$(cd "$(dirname "$0")" && pwd)"
sdk="$(command -v "${XUR_DOTNET:-dotnet}" || true)"
[[ -x "$sdk" ]] || { echo 'Install .NET 11 or set XUR_DOTNET to its executable.' >&2; exit 1; }
if (( EUID != 0 )); then
    exec sudo -- env XUR_DOTNET="$sdk" "$0" "$@"
fi
cache="$script_dir/../.build/usb-update"
mkdir -p "$cache/tmp"
export TMPDIR="$cache/tmp" TMP="$cache/tmp" TEMP="$cache/tmp"
export DOTNET_CLI_HOME="$cache/dotnet-home" NUGET_PACKAGES="$cache/packages"
export NUGET_HTTP_CACHE_PATH="$cache/http-cache" NUGET_SCRATCH="$cache/nuget-scratch"
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1 DOTNET_GENERATE_ASPNET_CERTIFICATE=false
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=true
exec "$sdk" run --file "$script_dir/update-usb/app.cs" -- "$@"
