using System.Security.Cryptography;
using System.Text.Json;
using Xur.Domain;
using Xur.Util;

namespace Xur.Agent;

internal sealed partial class StreamingClientRuntime
{
    static string PairUnit(string id) => "xur-moonlight-pair-" + id + ".service";
    string RuntimeDirectory => runDirectory ?? Environment.GetEnvironmentVariable("XUR_RUN") ?? "/run/xur";

    // Fedora can refuse the agent's pipe descriptors at the D-Bus broker.
    // Let systemd open each stream before dropping privileges. The workload
    // never gets directory access or a path in its user-writable home.
    TemporaryDirectory Exchange()
    {
        var directory = new TemporaryDirectory(RuntimeDirectory, "moonlight-");
        File.SetUnixFileMode(directory.Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return directory;
    }

    // Limit only the two private captures. A process-wide LimitFSIZE also
    // hits Mesa's shader cache index during EGL startup, killing even "list".
    // FD 3 routes stdout to the outer pipe. Wait for both readers and keep
    // Moonlight's exit status. One extra byte makes truncation detectable.
    internal const int ListLimit = 1024 * 1024;
    internal static readonly string ListApps = $$"""
        set -o pipefail
        { "$@" 2>&1 >&3 | /usr/bin/head -c {{ListLimit + 1}} >&2; } 3>&1 | /usr/bin/head -c {{ListLimit + 1}}
        """;

    // A first-time external pairing is interactive. Closing the PIN dialog
    // only proceeds if Moonlight itself can retrieve the paired app list.
    public const string ExternalPair = """
        set -eu
        client=$1
        shift
        "$client" pair "$2"
        "$client" list "$2" >/dev/null
        exec "$client" "$@"
        """;

    // Exec keeps the native dialog as the unit's main process so it can be
    // stopped before the next command takes DRM master.
    internal const string PairDialog = """
        set -eu
        read -r pin
        exec "$1" pair "$2" --pin "$pin"
        """;

    // Qt on EGLFS uses 96 DPI as 1x. Scale menus and the pairing dialog in
    // quarter steps, keeping at least 1280x720 logical pixels on larger TVs.
    // Use the smallest attached output, independently of SDL video settings.
    internal static int MoonlightDpi(IEnumerable<string> modes) => DisplayConsoles.ModeSizes(modes).Select(size =>
    {
        var quarters = Math.Min(size.Width / (1280 / 4), size.Height / (720 / 4));
        return 96 * Math.Clamp(quarters, 4, 24) / 4;
    }).DefaultIfEmpty(96).Min();

    async Task LaunchMoonlight(Workload w, string[] session, string card, string root, IEnumerable<string> modes)
    {
        var client = root + "/current/usr/bin/moonlight";
        var settings = w.Moonlight!;
        var lib = root + "/current/usr/lib64";
        session = [..session, $"--setenv=QT_FONT_DPI={MoonlightDpi(modes)}",
            // A reconnected controller can appear before the seat grants access.
            // SDL's inotify path retries on the subsequent ACL change.
            "--setenv=SDL_JOYSTICK_DISABLE_UDEV=1",
            $"--setenv=LD_LIBRARY_PATH={lib}:{lib}/libproxy",
            "--setenv=QT_PLUGIN_PATH="+lib+"/qt6/plugins", "--setenv=QML_IMPORT_PATH="+lib+"/qt6/qml"];
        try
        {
            using var links = settings.NodeId == null ? null : control?.Invoke() ??
                LocalClient.Create(Path.Combine(RuntimeDirectory, "control.sock"));
            var link = links == null ? null : new LinkTarget(settings.NodeId!, settings.StationId!);
            // Fedora denies systemd (init_t) direct execution of data_home_t.
            // Start a host executable as the client user. Like the pairing
            // scripts, env replaces itself with Moonlight and keeps the unit PID.
            string[] native = ["/usr/bin/env", client];
            var launch = native;
            if (!settings.Picker)
            {
                var target = settings;
                if (links != null)
                {
                    using var response = await links.PostAsJsonAsync("/local/links/resolve", link);
                    if (!response.IsSuccessStatusCode)
                        throw new InvalidOperationException("The linked desktop is unavailable. Check Links, Moonlight sharing and the remote workstation.");
                    var destination = await response.Content.ReadFromJsonAsync<LinkDestination>();
                    if (!LinkPeer.PrivateAddress(destination?.Host)) throw new JsonException();
                    target = settings with {Host=destination!.Host, Port=destination.Port, NodeId=null, StationId=null};
                    target.Validate();
                }
                async Task<ProcessResult> List()
                {
                    // Even "list" constructs a QGuiApplication before contacting the server.
                    using var files = Exchange();
                    var output = Path.Combine(files.Path, "apps");
                    var error = Path.Combine(files.Path, "errors");
                    var result = await Run("systemd-run", [..session, "--wait",
                        "--property=StandardOutput=file:"+output, "--property=StandardError=file:"+error,
                        "--property=RuntimeMaxSec=40", "--setenv=LC_ALL=C.UTF-8", "--setenv=LANGUAGE=en",
                        "/bin/bash", "-c", ListApps, "xur", ..native, "list", target.Address], 50);
                    if (new FileInfo(output) is { Exists: true, Length: > ListLimit } ||
                        new FileInfo(error) is { Exists: true, Length: > ListLimit })
                        throw new InvalidOperationException("Moonlight's app list or diagnostic output exceeded 1 MiB.");
                    var stdout = File.Exists(output) ? await File.ReadAllTextAsync(output) : "";
                    var stderr = File.Exists(error) ? await File.ReadAllTextAsync(error) : "";
                    var messages = stdout + stderr;
                    if (result.ExitCode != 0 && (messages.Contains("Could not open DRM device", StringComparison.OrdinalIgnoreCase)
                        || messages.Contains("Qt Fatal:", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException($"Moonlight could not initialize KMSDRM on {card}. Check the display and GPU driver, then try again.");
                    return new(result.ExitCode, messages) { StandardOutput = stdout, StandardError = stderr };
                }
                var apps = await List();
                if (apps.ExitCode != 0 && !apps.Output.Contains("has not been paired", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Moonlight could not list apps. Check the server address, port and streaming service, then try again.");
                if (apps.ExitCode != 0 && links != null)
                {
                    await Pair(w, session, client, links, link!, target.Address);
                    apps = await List();
                    if (apps.ExitCode != 0) throw new InvalidOperationException("Moonlight could not verify the pairing. Check the remote workstation and try again.");
                }
                if (apps.ExitCode == 0 && !apps.StandardOutput.Split('\n', StringSplitOptions.TrimEntries).Contains(target.App, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The selected app was not found. Check the app name on the streaming server.");
                launch = apps.ExitCode == 0 ? [..native, ..target.StreamArguments()] :
                    ["/bin/bash", "-c", ExternalPair, "xur", client, ..target.StreamArguments()];
            }
            await StartClient(w,session,launch);
            if (links != null)
            {
                // A failed launch, discovery or PIN approval never extends a link.
                using var started = await links.PostAsJsonAsync("/local/links/started", link);
                started.EnsureSuccessStatusCode();
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or OperationCanceledException)
        { throw new InvalidOperationException("Could not start Moonlight. Check the network, Links and the remote workstation, then try again.", e); }
    }

    async Task Pair(Workload w, string[] session, string client, HttpClient links, LinkTarget link, string address)
    {
        var pin = RandomNumberGenerator.GetInt32(10000).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        var unit = PairUnit(w.Id);
        // Keep the one-time PIN out of the systemd command, journal and receipt.
        // Moonlight's pair command opens a completion dialog even on success.
        using var files = Exchange();
        var input = Path.Combine(files.Path, "input");
        await File.WriteAllTextAsync(input, pin + "\n");
        string[] args = [..session, "--unit=" + unit, "--description=Xur Moonlight pairing", "--wait",
            "--property=StandardInput=file:"+input, "--property=StandardOutput=null", "--property=StandardError=null",
            "--property=RuntimeMaxSec=60", "/bin/bash", "-c", PairDialog, "xur", client, address ];
        var dialog = Run("systemd-run", args, 70);
        try
        {
            using var stop = new CancellationTokenSource();
            async Task<bool> Approve()
            {
                using var response = await links.PostAsJsonAsync("/local/links/pair", link with {Pin=pin}, stop.Token);
                return response.IsSuccessStatusCode;
            }
            var approved = Approve();
            if (await Task.WhenAny(approved, dialog) == dialog && !approved.IsCompleted)
            {
                await stop.CancelAsync();
                await ((Task)approved).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                throw new InvalidOperationException("Moonlight pairing closed early. Check the remote workstation and retry.");
            }
            if (!await approved) throw new InvalidOperationException("The linked server could not pair this desktop. Check Moonlight sharing and retry.");
            await Task.Delay(1200); // Let Moonlight flush its pinned host certificate.
        }
        finally
        {
            await Run("systemctl", ["stop", unit]);
            await dialog;
        }
    }
}
