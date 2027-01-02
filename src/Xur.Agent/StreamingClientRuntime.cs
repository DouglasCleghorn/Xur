using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

// A standalone receiver owns one display seat. Keep the installation, logind
// session, service lifetime and console handoff identical for both clients.
internal sealed partial class StreamingClientRuntime(Func<string, string[], int, Task<ProcessResult>>? runner = null,
    Func<HttpClient>? control = null, string? runDirectory = null, string sysRoot = "/sys")
{
    static string Prefix(Workload w) => w.Recipe.Kind switch
    {
        "Moonlight" => "xur-moonlight-",
        "SteamLink" => "xur-steam-link-",
        _ => throw new InvalidOperationException("Select a streaming client.")
    };
    public static string Unit(Workload w) => Prefix(w) + "client-" + w.Id + ".service";
    static string PrepareUnit(Workload w) => Prefix(w) + "prepare-" + w.Id + ".service";
    static string[] Units(Workload w) => w.Recipe.Kind=="Moonlight"
        ? [PairUnit(w.Id),Unit(w),PrepareUnit(w)] : [Unit(w),PrepareUnit(w)];

    Task<ProcessResult> Run(string command, string[] args, int timeout = 15) =>
        runner != null ? runner(command, args, timeout) : Processes.Run(command, args, timeout);

    public static string DisplayCard(GpuDevice gpu) =>
        gpu.Cards?.FirstOrDefault(card =>
            System.Text.RegularExpressions.Regex.IsMatch(card, @"\A/dev/dri/card[0-9]+\z") &&
            gpu.Displays?.Any(d => d.StartsWith(Path.GetFileName(card)+"-", StringComparison.Ordinal)) == true)
        ?? throw new InvalidOperationException("Connect a display to the selected GPU, then resume.");

    static string[] Account(Workload w, StationAccount user)
    {
        ProfilePolicy.ValidateClient(w);
        if (!w.Recipe.IsStreamingClient || !ProfilePolicy.EntityIdentifier(w.Id) || user.Username!=StationAccounts.Username(w)
            || user.Uid is <1000 or >=65534 || user.Home!="/var/home/"+user.Username)
            throw new InvalidOperationException("The streaming client account is unavailable.");
        return ["--quiet", "--collect", "--service-type=exec", "--expand-environment=no",
            "--property=User=" + user.Username, $"--property=Slice=user-{user.Uid}.slice",
            "--property=TimeoutStopSec=10", "--property=UMask=0077", "--setenv=HOME=" + user.Home,
            "--setenv=LANG=C.UTF-8", "--setenv=" + TimezoneSettings.StationEnvironment];
    }

    // Qt owns the card for the picker and PIN dialog. SDL must open the same
    // card for the stream, even when card0 belongs to a different seat.
    static string[] Session(Workload w, GpuDevice gpu, StationAccount user, string[] account, string card, string configDirectory)
    {
        return [..account, "--property=PAMName=login",
            "--property=UnsetEnvironment=DISPLAY WAYLAND_DISPLAY WAYLAND_SOCKET XAUTHORITY",
            "--setenv=XDG_SESSION_CLASS=user", "--setenv=XDG_SESSION_TYPE=tty", "--setenv=XDG_SEAT="+StationSeats.Seat(w.Id),
            $"--setenv=XDG_RUNTIME_DIR=/run/user/{user.Uid}", $"--setenv=DBUS_SESSION_BUS_ADDRESS=unix:path=/run/user/{user.Uid}/bus",
            "--setenv=QT_QPA_PLATFORM=eglfs", "--setenv=QT_QPA_EGLFS_INTEGRATION=eglfs_kms",
            "--setenv=QT_QPA_EGLFS_KMS_CONFIG="+configDirectory+"/eglfs.json", "--setenv=QT_QPA_EGLFS_ALWAYS_SET_MODE=1",
            // Qt's libinput handler opens seat0. Use evdev inside our device-restricted slice.
            "--setenv=QT_QPA_EGLFS_NO_LIBINPUT=1", "--setenv=SDL_VIDEODRIVER=kmsdrm", "--setenv=SDL_VIDEO_DRIVER=kmsdrm",
            "--setenv=SDL_KMSDRM_DEVICE_INDEX="+card["/dev/dri/card".Length..],
            ..StationGraphics.LaunchEnvironment(gpu).Select(e => "--setenv=" + e)];
    }

    internal async Task StopUnits(Workload w)
    {
        var units = new StationUnits(runner);
        foreach (var unit in Units(w))
            await units.Retire(unit, stopActive:true);
    }

    public async Task<string> Logs(Workload w) => (await Run("journalctl",
        ["--no-pager","-n","200",..Units(w).SelectMany(unit => new[] {"-u",unit})])).Output;

    public Task<RuntimeInstance?> Inspect(Workload w) => SeatSession.Inspect(w,Unit(w),runner);

    public async Task<bool> Closed(Workload w)
    {
        var unit=Unit(w);
        var state=await SystemServices.State(unit,runner);
        if(state.Length>0)return state is "inactive" or "failed";
        // A failed observation alone cannot authorize session teardown.
        return (await SystemServices.Inspect(unit,false,runner))?.GetValueOrDefault("LoadState")=="not-found";
    }

    public async Task<RuntimeInstance> Start(Workload w, GpuDevice gpu, Func<Task>? handoff = null)
    {
        await StopUnits(w);
        var user = await SeatSession.PrepareAccount(w);
        try
        {
            if ((await Run("restorecon",[user.Home],120)).ExitCode!=0)
                throw new InvalidOperationException("Could not prepare the streaming client home directory.");
            // Console launches keep the display and controls through a long
            // first install. Only the final native process needs its seat.
            if (handoff == null) await SeatSession.Acquire(w,gpu,user);
            await Launch(w,gpu,user,handoff == null ? null : async () =>
            {
                await handoff();
                await SeatSession.Acquire(w,gpu,user);
            });
            return await Inspect(w) is {State:"running"} client ? client :
                throw new InvalidOperationException("The streaming client exited during startup. Check the client logs.");
        }
        catch
        {
            await Stop(w);
            throw;
        }
    }

    public async Task Stop(Workload w)
    {
        await StopUnits(w);
        await SeatSession.Release(w);
    }

    internal async Task Launch(Workload w, GpuDevice gpu, StationAccount user, Func<Task>? handoff = null)
    {
        var card = DisplayCard(gpu);
        var account = Account(w,user);
        var steamLink = w.Recipe.Kind=="SteamLink";
        var root = user.Home + (steamLink ? SteamLinkPackage.Directory : MoonlightPackage.Directory);
        var prepare = steamLink ? SteamLinkPackage.Prepare : MoonlightPackage.Prepare;
        var prepared = await Run("systemd-run", [..account, "--unit="+PrepareUnit(w),
            ..(handoff == null ? Array.Empty<string>() : ["--property=DevicePolicy=closed"]),
            "--description=Prepare Xur "+w.Recipe.Name, "--wait", "--property=RuntimeMaxSec=1200", "/bin/bash", "-c", prepare,
            "xur", root, JsonSerializer.Serialize(new { device = card })], 1210);
        if (prepared.ExitCode != 0)
            throw new InvalidOperationException(steamLink
                ? "Could not prepare Steam Link. Check Flatpak, Flathub access and free space, then try again."
                : "Could not prepare Moonlight. Check Fedora repository access and free space, then try again.");

        if (handoff != null) await handoff();
        var session = Session(w,gpu,user,account,card,root);
        if (steamLink)
            await StartClient(w,session,SteamLinkPackage.Arguments(w.SteamLinkAutoConnect));
        else
            await LaunchMoonlight(w,session,card,root,DisplayConsoles.PreferredModes(card,gpu.Displays!,sysRoot));
    }

    async Task StartClient(Workload w, string[] session, string[] launch)
    {
        var started = await Run("systemd-run", [..session, "--unit=" + Unit(w), "--description=Xur "+w.Recipe.Name, ..launch]);
        if (started.ExitCode != 0)
            throw new InvalidOperationException($"Could not start {w.Recipe.Name} on the assigned DRM card. Check the client logs.");
        await Task.Delay(800);
        if (!await SystemServices.Active(Unit(w),runner))
            throw new InvalidOperationException($"{w.Recipe.Name} closed during KMSDRM startup. Check the display, GPU driver and client logs, then try again.");
    }
}
