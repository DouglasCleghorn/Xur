using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Xur.Util;

// Delivery always runs in detached jobs. A station can only answer "skip"
// for the exact window the root-owned job presented to it.
public sealed class UpdateNotices(UpdateSchedule schedule, Runtime runtime)
{
    sealed record Account(int Uid, string Name, string Home);
    async Task<string> Run(string[] args, CancellationToken token, int seconds = 10) =>
        Encoding.UTF8.GetString(await runtime.Run(args, seconds, token)).Trim();

    async Task<IEnumerable<Account>> Stations(CancellationToken token)
    {
        var units = await Run(["systemctl", "list-units", "--state=active", "--no-legend", "--plain", "xur-station-*.service"], token);
        var users = new Dictionary<int, Account>();
        foreach (var line in units.Split('\n'))
        {
            var unit = line.TrimStart().Split(' ')[0];
            if (!Regex.IsMatch(unit, @"\Axur-station-[a-zA-Z0-9_-]+\.service\z")) continue;
            var name = await Run(["systemctl", "show", unit, "--property=User", "--value"], token, 5);
            if (!Regex.IsMatch(name, @"\A[a-zA-Z0-9_][a-zA-Z0-9_-]*\z")) continue;
            var entry = (await Run(["getent", "passwd", name], token, 5)).Split(':');
            if (entry.Length == 7 && entry[0] == name && entry[5] == "/var/home/" + name &&
                int.TryParse(entry[2], out var uid) && uid is >=1000 and <65534)
                users[uid] = new(uid, name, entry[5]);
        }
        return users.Values;
    }

    static int Seconds(JsonObject window) => (int)(window["startsAt"]!.GetValue<double>() - DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d);

    public async Task Notify(JsonObject window, CancellationToken token)
    {
        try
        {
            var id = JsonValues.RequiredText(window["id"]);
            foreach (var user in await Stations(token))
            {
                if (window["notified"]?.AsArray().Any(n => JsonValues.Integer(n) == user.Uid) == true) continue;
                try
                {
                    await Run(["systemd-run", "--quiet", "--collect", $"--unit=xur-update-notice-{id}-{user.Uid}",
                        "--property=RuntimeMaxSec=" + Math.Max(1, Seconds(window) + 120),
                        "/var/lib/xur/app/current/host/xurutil", "os-update", "notify", id, user.Uid.ToString(CultureInfo.InvariantCulture)], token);
                }
                catch (IOException e) { Console.Error.WriteLine("Workstation update notice: " + e.Message); }
            }
        }
        catch (Exception e) when (!token.IsCancellationRequested &&
            e is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        { Console.Error.WriteLine("Workstation update notice: " + e.Message); }
    }

    public async Task Show(string id, int uid, CancellationToken token)
    {
        var window = await schedule.ActiveWindow(token);
        if (window == null || JsonValues.Text(window["id"]) != id) return;
        var user = (await Stations(token)).FirstOrDefault(u => u.Uid == uid);
        if (user == null) return;
        var directory = "/run/user/" + uid;
        var bus = "DBUS_SESSION_BUS_ADDRESS=unix:path=" + directory + "/bus";
        var environment = await Run(["runuser", "-u", user.Name, "--", "env", "XDG_RUNTIME_DIR=" + directory, bus,
            "systemctl", "--user", "show-environment"], token);
        var wayland = environment.Split('\n').FirstOrDefault(line => line.StartsWith("WAYLAND_DISPLAY=", StringComparison.Ordinal))?[16..];
        if (wayland == null || !Regex.IsMatch(wayland, @"\A[a-zA-Z0-9_-]+\z")) return;
        var seconds = Math.Max(1, Seconds(window));
        var when = DateTimeOffset.FromUnixTimeSeconds((long)window["startsAt"]!.GetValue<double>()).ToLocalTime();
        var message = $"OS update {JsonValues.RequiredText(window["version"])} will be staged at {when:HH:mm zzz}. Reboot remains manual.";
        var response = await Run(["systemd-run", "--quiet", "--wait", "--pipe", "--collect", $"--unit=xur-update-dialog-{id}-{uid}",
            "--property=User=" + user.Name, $"--property=Slice=user-{uid}.slice", "--property=NoNewPrivileges=true",
            "--property=RuntimeMaxSec=" + seconds, "--setenv=HOME=" + user.Home, "--setenv=XDG_RUNTIME_DIR=" + directory,
            "--setenv=" + bus, "--setenv=WAYLAND_DISPLAY=" + wayland, "/usr/bin/notify-send", "--app-name=Xur",
            "--urgency=normal", "--transient", "--wait", "--expire-time=" + seconds * 1000,
            "--action=skip=Skip this window", "Automatic update approaching", message], token, seconds + 10);
        if (response == "skip") await schedule.Configure("skip", null, id, token);
        else await schedule.MarkNotified(id, uid, token);
    }
}
