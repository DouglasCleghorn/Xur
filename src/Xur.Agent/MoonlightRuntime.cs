using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

public sealed class MoonlightRuntime(string stateRoot, Func<string, string[], int, Task<ProcessResult>>? runner = null, ClusterTransport? transport = null)
{
    public static string Unit(string id) => "xur-moonlight-client-" + id + ".service";
    static string PrepareUnit(string id) => "xur-moonlight-prepare-" + id + ".service";
    static string PairUnit(string id) => "xur-moonlight-pair-" + id + ".service";
    Task<ProcessResult> Run(string command, string[] args, int timeout = 15) =>
        runner != null ? runner(command, args, timeout) : Processes.Run(command, args, timeout);

    public static string DisplayCard(GpuDevice gpu) =>
        gpu.Cards?.FirstOrDefault(card =>
            System.Text.RegularExpressions.Regex.IsMatch(card, @"\A/dev/dri/card[0-9]+\z") &&
            gpu.Displays?.Any(d => d.StartsWith(Path.GetFileName(card)+"-", StringComparison.Ordinal)) == true)
        ?? throw new InvalidOperationException("Connect a display to the Moonlight GPU, then resume.");

    static string[] Account(Workload w, StationAccount user)
    {
        MoonlightSettings.Validate(w);
        if (w.Recipe.Kind!="Moonlight" || !ProfilePolicy.EntityIdentifier(w.Id) || user.Username!=StationAccounts.Username(w)
            || user.Uid is <1000 or >=65534 || user.Home!="/var/home/"+user.Username)
            throw new InvalidOperationException("The Moonlight account is unavailable.");
        return ["--quiet", "--collect", "--service-type=exec", "--expand-environment=no",
            "--property=User=" + user.Username, $"--property=Slice=user-{user.Uid}.slice",
            "--property=TimeoutStopSec=10", "--property=UMask=0077", "--setenv=HOME=" + user.Home,
            "--setenv=LANG=C.UTF-8", "--setenv=" + TimezoneSettings.StationEnvironment];
    }

    // Qt owns the card for the picker and PIN dialog. SDL must open the same
    // card for the stream, even when card0 belongs to a different seat.
    static string[] Session(Workload w, GpuDevice gpu, StationAccount user, string[] account, string card, string root)
    {
        var lib = root + "/current/usr/lib64";
        return [..account, "--property=PAMName=login",
            "--property=UnsetEnvironment=DISPLAY WAYLAND_DISPLAY WAYLAND_SOCKET XAUTHORITY",
            "--setenv=XDG_SESSION_CLASS=user", "--setenv=XDG_SESSION_TYPE=tty", "--setenv=XDG_SEAT="+StationSeats.Seat(w.Id),
            $"--setenv=XDG_RUNTIME_DIR=/run/user/{user.Uid}", $"--setenv=DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/{user.Uid}/bus",
            $"--setenv=LD_LIBRARY_PATH={lib}:{lib}/libproxy", "--setenv=QT_PLUGIN_PATH="+lib+"/qt6/plugins", "--setenv=QML_IMPORT_PATH="+lib+"/qt6/qml",
            "--setenv=QT_QPA_PLATFORM=eglfs", "--setenv=QT_QPA_EGLFS_INTEGRATION=eglfs_kms",
            "--setenv=QT_QPA_EGLFS_KMS_CONFIG="+root+"/eglfs.json", "--setenv=QT_QPA_EGLFS_ALWAYS_SET_MODE=1",
            // Qt's libinput handler opens seat0. Use evdev inside our device-restricted slice.
            "--setenv=QT_QPA_EGLFS_NO_LIBINPUT=1", "--setenv=SDL_VIDEODRIVER=kmsdrm", "--setenv=SDL_VIDEO_DRIVER=kmsdrm",
            "--setenv=SDL_KMSDRM_DEVICE_INDEX="+card["/dev/dri/card".Length..],
            ..StationGraphics.LaunchEnvironment(gpu).Select(e => "--setenv=" + e)];
    }

    internal async Task StopUnits(string id)
    {
        var units = new StationUnits(runner);
        foreach (var unit in new[] {PairUnit(id),Unit(id),PrepareUnit(id)})
            await units.Retire(unit, stopActive:true);
    }

    public async Task<string> Logs(string id) => (await Run("journalctl",
        ["--no-pager","-n","200","-u",PrepareUnit(id),"-u",Unit(id),"-u",PairUnit(id)])).Output;

    public Task<RuntimeInstance?> Inspect(Workload w) => SeatSession.Inspect(w,Unit(w.Id),runner);

    public async Task<bool> Closed(string id)
    {
        var unit=Unit(id);
        var state=await SystemServices.State(unit,runner);
        if(state.Length>0)return state is "inactive" or "failed";
        // A failed observation alone cannot authorize session teardown.
        return (await SystemServices.Inspect(unit,false,runner))?.GetValueOrDefault("LoadState")=="not-found";
    }

    public async Task<RuntimeInstance> Start(Workload w, GpuDevice gpu)
    {
        await StopUnits(w.Id);
        var user = await SeatSession.PrepareAccount(w);
        try
        {
            await SeatSession.Acquire(w,gpu,user);
            if ((await Run("restorecon",[user.Home],120)).ExitCode!=0)
                throw new InvalidOperationException("Could not prepare the Moonlight home directory.");
            await Launch(w,gpu,user);
            return await Inspect(w) is {State:"running"} client ? client :
                throw new InvalidOperationException("Moonlight exited during startup. Check the client logs.");
        }
        catch
        {
            await Stop(w);
            throw;
        }
    }

    public async Task Stop(Workload w)
    {
        await StopUnits(w.Id);
        await SeatSession.Release(w);
    }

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

    internal async Task Launch(Workload w, GpuDevice gpu, StationAccount user)
    {
        var card = DisplayCard(gpu);
        var root = user.Home + MoonlightPackage.Directory;
        var client = root + "/current/usr/bin/moonlight";
        var account = Account(w,user);
        var settings = w.Moonlight!;
        var prepared = await Run("systemd-run", [..account, "--unit="+PrepareUnit(w.Id),
            "--description=Prepare Xur Moonlight client", "--wait", "--property=RuntimeMaxSec=1200", "/bin/bash", "-c", MoonlightPackage.Prepare,
            "xur", root, JsonSerializer.Serialize(new { device = card })], 1210);
        if (prepared.ExitCode != 0)
            throw new InvalidOperationException("Could not prepare the native Moonlight client. Check the client logs, Fedora repositories and free space, then resume.");

        try
        {
            var session = Session(w,gpu,user,account,card,root);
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
            var started = await Run("systemd-run", [..session, "--unit=" + Unit(w.Id), "--description=Xur Moonlight client", ..launch]);
            if (started.ExitCode != 0) throw new InvalidOperationException("Could not start Moonlight on the assigned DRM card. Check the client logs.");
            await Task.Delay(800);
            if ((await Run("systemctl", ["is-active", Unit(w.Id)])).ExitCode != 0)
                throw new InvalidOperationException("Moonlight closed during KMSDRM startup. Check the display, GPU driver and client logs, then resume.");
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
