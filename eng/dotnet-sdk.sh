#!/usr/bin/env bash
# The SDK bootstrap must work before dotnet is available. Only print its path.
set -euo pipefail
cd "$(dirname "$0")/.."
channel=$(jq -er '.sdk.version | capture("^(?<channel>[0-9]+[.][0-9]+)[.][0-9]+$").channel' global.json)

if [[ -n "${XUR_DOTNET:-}" ]]; then
  sdk=$(command -v -- "$XUR_DOTNET") || { echo 'XUR_DOTNET must name an executable SDK.' >&2; exit 1; }
  version=$("$sdk" --version)
  [[ "${version%.*}" == "$channel" && "${version##*.}" =~ ^[0-9]+$ ]] ||
    { echo "Expected a stable .NET $channel SDK, found $version" >&2; exit 1; }
  realpath "$sdk"
  exit 0
fi

root="${XUR_BUILD_ROOT:-$HOME/.local/share/xur-build}/sdks"
mkdir -p "$root"
root=$(realpath "$root")
work=$(mktemp -d "$root/.install-XXXXXXXX")
trap 'rm -rf "$work"' EXIT
fetch() {
  [[ "$1" == https://* ]] || { echo 'Expected HTTPS for SDK downloads.' >&2; exit 1; }
  curl --disable --fail --silent --show-error --location --proto '=https' --proto-redir '=https' \
    --retry 2 --max-time 180 --output "$2" "$1"
}
fetch "https://builds.dotnet.microsoft.com/dotnet/release-metadata/$channel/releases.json" "$work/releases.json"
version=$(jq -er '."latest-sdk"' "$work/releases.json")
[[ "${version%.*}" == "$channel" && "${version##*.}" =~ ^[0-9]+$ ]] ||
  { echo "Invalid stable SDK version $version" >&2; exit 1; }
target="$root/$version"
if [[ ! -d "$target" ]]; then
  asset=$(jq -ec --arg version "$version" 'first(
    .releases[] | (.sdks // [.sdk])[] | select(.version == $version) |
    .files[] | select(.rid == "linux-x64" and (.url | endswith(".tar.gz")))
  )' "$work/releases.json")
  hash=$(jq -er '.hash | ascii_downcase | select(test("^[0-9a-f]{128}$"))' <<<"$asset")
  fetch "$(jq -er '.url' <<<"$asset")" "$work/sdk.tar.gz"
  actual=$(sha512sum < "$work/sdk.tar.gz")
  [[ "${actual%% *}" == "$hash" ]] || { echo 'SDK SHA-512 mismatch' >&2; exit 1; }
  mkdir "$work/sdk"
  tar --extract --gzip --file "$work/sdk.tar.gz" --directory "$work/sdk" --no-same-owner
  [[ "$("$work/sdk/dotnet" --version)" == "$version" ]] || { echo 'Unexpected SDK archive contents' >&2; exit 1; }
  # A concurrent build may have installed the same version while we downloaded.
  mv --no-clobber --no-target-directory "$work/sdk" "$target"
fi
[[ "$("$target/dotnet" --version)" == "$version" ]] || { echo "Unexpected SDK in $target" >&2; exit 1; }
echo "$target/dotnet"
