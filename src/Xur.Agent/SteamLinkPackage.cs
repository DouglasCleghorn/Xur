namespace Xur.Agent;

// Valve ships its Linux client through Flathub. Keep both the signed Flatpak
// installation and Steam Link's pairing data in the private workload home.
internal static class SteamLinkPackage
{
    const string App = "com.valvesoftware.SteamLink";
    const string Stable = App + "//stable";
    // Qt must see the card configuration inside the Flatpak sandbox.
    public const string Directory = "/.var/app/" + App + "/config";

    public const string Prepare = $$"""
        set -euo pipefail
        umask 077
        command -v flatpak >/dev/null || { echo 'Steam Link requires Flatpak on the host.' >&2; exit 1; }
        app={{Stable}}
        if ! flatpak --user info "$app" >/dev/null 2>&1; then
            flatpak --user remote-add --if-not-exists flathub https://dl.flathub.org/repo/flathub.flatpakrepo
            flatpak --user install --noninteractive --assumeyes flathub "$app"
        fi
        mkdir -p "$1"
        printf '%s\n' "$2" > "$1/eglfs.json"
        """;

    // A local PAM seat can grant CAP_WAKE_ALARM. Drop inherited capabilities
    // after login so Flatpak's unprivileged bubblewrap can start.
    // Qt's evdev discovery needs the udev input classifications inside the
    // sandbox. The seat's device policy still controls which nodes can open.
    public static string[] Arguments(bool autoConnect) =>
        ["/usr/bin/setpriv", "--ambient-caps=-all", "--inh-caps=-all", "--",
         "/usr/bin/flatpak", "--user", "run", "--no-documents-portal", "--filesystem=/run/udev/data:ro",
         "--nosocket=wayland", "--nosocket=x11", "--nosocket=fallback-x11", Stable, "--fullscreen",
         ..(autoConnect ? new[] { "--autoconnect" } : [])];
}
