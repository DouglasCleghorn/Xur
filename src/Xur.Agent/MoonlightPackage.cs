namespace Xur.Agent;

// Runs as the workload account. DNF resolves against the booted Fedora image.
// Never run package scripts or change the host's RPM database.
internal static class MoonlightPackage
{
    public const string Directory = "/.local/share/xur/moonlight";
    public const string Prepare = """
        set -euo pipefail
        umask 077
        base=$1
        mkdir -p "$base"
        cd "$base"
        release=$(rpm -E '%{fedora}')
        arch=$(rpm -E '%{_arch}')
        [[ $release =~ ^[0-9]+$ && $arch == x86_64 ]] || { echo 'Moonlight needs a Fedora x86_64 host.' >&2; exit 1; }
        marker="fedora-$release-$arch"
        if [[ ! -x current/usr/bin/moonlight || ! -f current/$marker || -e update ]]; then
            key="RPM-GPG-KEY-$marker"
            trust=/usr/share/pki/rpm-gpg/$key
            if [[ ! -r $trust ]]; then trust=/etc/pki/rpm-gpg/$key; fi
            [[ -r $trust ]] || { echo 'The Fedora package signing key is missing.' >&2; exit 1; }
            stage=$(mktemp -d "$base/runtime.XXXXXXXX")
            trap 'rm -rf -- "$stage"' EXIT
            mkdir "$stage/rpms" "$stage/keys"
            dnf5 --refresh --repo=fedora --repo=updates --setopt=install_weak_deps=False download \
                --resolve --destdir="$stage/rpms" "moonlight-qt.$arch"
            rpmkeys --dbpath "$stage/keys" --import "$trust"
            rpmkeys --dbpath "$stage/keys" --define '_pkgverify_level all' --checksig "$stage"/rpms/*.rpm
            for package in "$stage"/rpms/*.rpm; do
                rpm2archive -n - < "$package" | tar -C "$stage" --no-same-owner -xf -
            done
            rm -rf -- "$stage/rpms" "$stage/keys"
            test -x "$stage/usr/bin/moonlight"
            for plugin in platforms/libqeglfs.so egldeviceintegrations/libqeglfs-kms-integration.so; do
                [[ -f $stage/usr/lib64/qt6/plugins/$plugin || -f /usr/lib64/qt6/plugins/$plugin ]] ||
                    { echo "Missing Qt display plugin $plugin" >&2; exit 1; }
            done
            libraries=$(LC_ALL=C LD_LIBRARY_PATH="$stage/usr/lib64:$stage/usr/lib64/libproxy" ldd "$stage/usr/bin/moonlight")
            if grep -F 'not found' <<< "$libraries" >&2; then exit 1; fi
            touch "$stage/$marker"
            old=$(readlink current || true)
            ln -s "$(basename "$stage")" "$stage/current"
            mv -Tf "$stage/current" current
            trap - EXIT
            rm -f update
            if [[ $old =~ ^runtime\.[a-zA-Z0-9]{8}$ ]]; then rm -rf -- "$old"; fi
        fi
        # Retain pairings from the previous per-user installation on first use.
        settings='Moonlight Game Streaming Project/Moonlight.conf'
        old="$HOME/.var/app/com.moonlight_stream.Moonlight/config/$settings"
        if [[ -f $old && ! -e $HOME/.config/$settings ]]; then
            mkdir -p "$HOME/.config/Moonlight Game Streaming Project"
            cp -- "$old" "$HOME/.config/$settings"
        fi
        printf '%s\n' "$2" > eglfs.json
        """;
}
