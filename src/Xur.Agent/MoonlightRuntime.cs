using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

internal sealed partial class StreamingClientRuntime
{
    static string PairUnit(string id) => "xur-moonlight-pair-" + id + ".service";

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

    async Task LaunchMoonlight(Workload w, string[] session, string card, string root)
    {
        var client = root + "/current/usr/bin/moonlight";
        var settings = w.Moonlight!;
        var lib = root + "/current/usr/lib64";
        session = [..session, $"--setenv=LD_LIBRARY_PATH={lib}:{lib}/libproxy",
            "--setenv=QT_PLUGIN_PATH="+lib+"/qt6/plugins", "--setenv=QML_IMPORT_PATH="+lib+"/qt6/qml"];
        try
        {
            string[] launch = [client];
            if (!settings.Picker)
            {
                var cluster = settings.NodeId == null ? null : ClusterMembership.Read(stateRoot)
                    ?? throw new InvalidOperationException("Join this Xur server to the cluster first.");
                var target = cluster == null ? settings : await cluster.Resolve(settings, transport:transport);
                async Task<ProcessResult> List()
                {
                    // Even "list" constructs a QGuiApplication before contacting the server.
                    var result = await Run("systemd-run", [..session, "--wait", "--pipe",
                        "--property=RuntimeMaxSec=40", "--setenv=LC_ALL=C.UTF-8", "--setenv=LANGUAGE=en", client, "list", target.Address], 50);
                    if (result.ExitCode != 0 && (result.Output.Contains("Could not open DRM device", StringComparison.OrdinalIgnoreCase)
                        || result.Output.Contains("Qt Fatal:", StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException($"Moonlight could not initialize KMSDRM on {card}. Check the display and GPU driver, then resume.");
                    return result;
                }
                var apps = await List();
                if (apps.ExitCode != 0 && !apps.Output.Contains("has not been paired", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Moonlight could not list apps. Check the server address, port and streaming service, then resume.");
                if (apps.ExitCode != 0 && cluster != null)
                {
                    await Pair(w, session, client, cluster, target.Address);
                    apps = await List();
                    if (apps.ExitCode != 0) throw new InvalidOperationException("Moonlight could not verify the cluster pairing. Resume to retry.");
                }
                if (apps.ExitCode == 0 && !apps.StandardOutput.Split('\n', StringSplitOptions.TrimEntries).Contains(target.App, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The selected app was not found. Check the app name on the streaming server.");
                launch = apps.ExitCode == 0 ? [..launch, ..target.StreamArguments()] :
                    ["/bin/bash", "-c", ExternalPair, "xur", client, ..target.StreamArguments()];
            }
            await StartClient(w,session,launch);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or OperationCanceledException)
        { throw new InvalidOperationException("Could not start Moonlight. Check the cluster, network and remote workstation, then resume.", e); }
    }

    async Task Pair(Workload w, string[] session, string client, ClusterMembership cluster, string address)
    {
        var pin = RandomNumberGenerator.GetInt32(10000).ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
        var unit = PairUnit(w.Id);
        // Keep the one-time PIN out of the systemd command, journal and receipt.
        // Moonlight's pair command opens a completion dialog even on success.
        string[] args = [..session, "--unit=" + unit, "--description=Xur Moonlight pairing", "--wait", "--pipe",
            "--property=RuntimeMaxSec=60", "/bin/bash", "-c", PairDialog, "xur", client, address ];
        async Task<int> Dialog() => runner != null ? (await Run("systemd-run", args, 70)).ExitCode :
            (await Xur.IO.CommandRunner.Run("systemd-run", args, 70, input:Encoding.ASCII.GetBytes(pin + "\n"))).ExitCode;
        var dialog = Dialog();
        try
        {
            using var stop = new CancellationTokenSource();
            var approved = cluster.Request<bool>(new("pair", w.Moonlight!.NodeId, w.Moonlight.StationId, pin), stop.Token, transport);
            if (await Task.WhenAny(approved, dialog) == dialog && !approved.IsCompleted)
            {
                await stop.CancelAsync();
                await ((Task)approved).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                throw new InvalidOperationException("Moonlight pairing closed early. Check the remote workstation and retry.");
            }
            if (!await approved) throw new InvalidOperationException("The cluster could not pair this desktop.");
            await Task.Delay(1200); // Let Moonlight flush its pinned host certificate.
        }
        finally
        {
            await Run("systemctl", ["stop", unit]);
            await dialog;
        }
    }
}
