#!/usr/bin/env bash
set -eu
cd "$(dirname "$0")/.."
mkdir -p .build
# The lock stays in flock's parent process. Compiler servers must not inherit
# its descriptor and block later publications after this script exits.
if [ "${XUR_PUBLISH_LOCKED:-0}" != 1 ]; then
  exec flock --exclusive --close .build/context.lock env XUR_PUBLISH_LOCKED=1 bash eng/publish.sh "$@"
fi
sdk="$(bash eng/dotnet-sdk.sh)"
export XUR_DOTNET="$sdk"
export RestoreLockedMode=true
export DOTNET_CLI_TELEMETRY_OPTOUT=1
for tool in clang jq gpg gpgv dpkg-deb; do
  command -v "$tool" >/dev/null || { echo "Missing build tool $tool. See docs/development/build.md." >&2; exit 1; }
done
tailscale_hash="$(jq -er '.tailscale.sha256' eng/toolchain-lock.json)"
sha256sum --check --quiet <<<"$tailscale_hash  .build/downloads/tailscale.tgz"
rm -rf -- .build/context
"$sdk" publish src/Xur.Control -c Release -r linux-x64 --self-contained true -o .build/context/publish/control
"$sdk" run eng/prepare-msquic/app.cs -- .build/context/publish/control
"$sdk" publish src/Xur.Agent -c Release -r linux-x64 --self-contained true -o .build/context/publish/agent
"$sdk" publish src/Xur.Gateway -c Release -r linux-x64 --self-contained true -o .build/context/publish/gateway
"$sdk" publish tools/Xur.Util -c Release -r linux-x64 -o .build/context/publish/util
cp -a os catalog .build/context/
mkdir -p .build/context/tailscale
tar -xzf .build/downloads/tailscale.tgz --strip-components=1 -C .build/context/tailscale
python3 eng/build-console.py
python3 eng/build-virtual-display.py
python3 eng/build-profile-switcher.py
python3 eng/prepare-streaming.py
python3 eng/prepare-metrics.py
python3 eng/prepare-rootfs.py
python3 eng/context-receipt.py create .build/context
