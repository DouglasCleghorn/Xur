using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Xur.IO;

namespace Xur.Util;

/// <summary>Durable schedule shared by the agent and independent timer jobs.</summary>
public sealed class UpdateSchedule(string directory, Runtime runtime, DurableFiles files, TimeProvider? clock = null,
    string timerOverride = "/etc/systemd/system/xur-os-update.timer.d/schedule.conf")
{
    readonly TimeProvider time = clock ?? TimeProvider.System;
    double Now => time.GetUtcNow().ToUnixTimeMilliseconds() / 1000d;
    string At(string name) => Path.Combine(directory, name);
    string Settings => At("settings.json");
    string Window => At("window.json");
    Task<FileLease> Guard(CancellationToken token)
    {
        Directory.CreateDirectory(directory, (UnixFileMode)0x1c0);
        return FileLease.Acquire(At("settings.lock"), token);
    }

    public static JsonObject Validate(string? at, int[]? days, int warningMinutes)
    {
        if (!TimeOnly.TryParseExact(at, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new UserError("Choose a time in HH:mm format");
        if (days is not { Length: >0 } || days.Any(d => d is <0 or >6))
            throw new UserError("Choose at least one day (Monday=0 through Sunday=6)");
        if (warningMinutes is <5 or >120) throw new UserError("Advance notice must be between 5 and 120 minutes");
        var selected = new JsonArray();
        foreach (var day in days.Distinct().Order()) selected.Add((JsonNode)day);
        return new() { ["time"] = at, ["days"] = selected, ["warningMinutes"] = warningMinutes };
    }

    static JsonObject Validate(JsonObject value)
    {
        static int Number(JsonNode? node) => JsonValues.Integer(node) is long n and >=0 and <=120 ? (int)n : -1;
        var days = (value["days"] as JsonArray)?.Select(Number).ToArray();
        return Validate(JsonValues.Text(value["time"]), days, value.ContainsKey("warningMinutes") ? Number(value["warningMinutes"]) : 15);
    }

    JsonObject ReadSettings()
    {
        var settings = File.Exists(Settings)
            ? DurableFiles.ReadJson(Settings) as JsonObject ?? throw new UserError("Invalid OS update settings")
            : new JsonObject { ["automatic"] = true };
        _ = JsonValues.RequiredBoolean(settings["automatic"]);
        settings["schedule"] = settings["schedule"] switch
        {
            null => Validate("03:00", [6], 15),
            JsonObject schedule => Validate(schedule),
            _ => throw new UserError("Invalid OS update schedule")
        };
        return settings;
    }

    // Use local wall-clock dates. Skip DST gaps and take the earlier instant
    // in a repeated hour, giving a single stable window ID across restarts.
    IEnumerable<long> Occurrences(JsonObject schedule)
    {
        var zone = time.LocalTimeZone;
        var today = time.GetLocalNow().Date;
        var at = TimeOnly.ParseExact(JsonValues.Text(schedule["time"])!, "HH:mm", CultureInfo.InvariantCulture);
        for (var i = -1; i <= 8; i++)
        {
            var local = today.AddDays(i).Add(at.ToTimeSpan());
            var day = ((int)local.DayOfWeek + 6) % 7;
            if (!schedule["days"]!.AsArray().Any(d => JsonValues.Integer(d) == day) || zone.IsInvalidTime(local)) continue;
            var offset = zone.IsAmbiguousTime(local) ? zone.GetAmbiguousTimeOffsets(local).Max() : zone.GetUtcOffset(local);
            yield return new DateTimeOffset(local, offset).ToUnixTimeSeconds();
        }
    }

    static string Id(long stamp) => stamp.ToString(CultureInfo.InvariantCulture);
    static bool Waiting(JsonObject settings, JsonObject? window, double now) =>
        JsonValues.Boolean(settings["automatic"]) && JsonValues.Text(window?["state"]) == "Waiting" &&
        now <= window!["startsAt"]!.GetValue<double>() + 120;

    public async Task<JsonObject> Describe(JsonObject deployment, CancellationToken token = default)
    {
        using var guard = await Guard(token);
        var config = ReadSettings();
        var schedule = config["schedule"]!.AsObject();
        var now = Now;
        var window = DurableFiles.ReadJson(Window) as JsonObject;
        var active = Waiting(config, window, now);
        if (active && (deployment["pending"] != null || JsonValues.Boolean(deployment["rollbackQueued"])))
        {
            window!["state"] = "Cancelled";
            files.WriteJson(Window, window);
            active = false;
        }
        var automatic = JsonValues.Boolean(config["automatic"]);
        deployment["automatic"] = automatic;
        deployment["schedule"] = schedule.DeepClone();
        deployment["window"] = active ? window : null;
        var next = Occurrences(schedule).FirstOrDefault(t => t > now && Id(t) != JsonValues.Text(window?["id"]));
        deployment["nextWindow"] = automatic && next != 0 ? next : null;
        deployment["timezone"] = $"{time.LocalTimeZone.Id} ({time.GetLocalNow():zzz})";
        return deployment;
    }

    public async Task Configure(string action, JsonObject? schedule, string? windowId, CancellationToken token = default)
    {
        // Never wait for a deployment to skip a window. Waiting -> Running
        // takes this same lock so a stale skip cannot change the next window.
        using var guard = await Guard(token);
        var config = ReadSettings();
        var window = DurableFiles.ReadJson(Window) as JsonObject;
        if (action == "skip")
        {
            if (windowId is not { Length: >0 and <=20 } || !windowId.All(char.IsAsciiDigit) ||
                !Waiting(config, window, Now) || JsonValues.Text(window?["id"]) != windowId)
                throw new UserError("This update window has ended or changed. Refresh status");
            window!["state"] = "Skipped";
            files.WriteJson(Window, window);
            return;
        }
        if (action == "schedule" && schedule != null) config["schedule"] = Validate(schedule);
        else if (action is "enable" or "disable") config["automatic"] = action == "enable";
        else throw new UserError("Invalid update schedule");
        files.WriteJson(Settings, config);
        if (JsonValues.Text(window?["state"]) is "Checking" or "Waiting")
        {
            window!["state"] = "Cancelled";
            files.WriteJson(Window, window);
        }
    }

    public async Task<JsonObject?> ActiveWindow(CancellationToken token)
    {
        using var guard = await Guard(token);
        var window = DurableFiles.ReadJson(Window) as JsonObject;
        return Waiting(ReadSettings(), window, Now) ? window : null;
    }

    public async Task MarkNotified(string id, int uid, CancellationToken token)
    {
        using var guard = await Guard(token);
        var window = DurableFiles.ReadObject(Window);
        if (JsonValues.Text(window["id"]) != id || JsonValues.Text(window["state"]) != "Waiting") return;
        var notified = (window["notified"] ??= new JsonArray()).AsArray();
        if (!notified.Any(n => JsonValues.Integer(n) == uid)) notified.Add((JsonNode)uid);
        files.WriteJson(Window, window);
    }

    public async Task Initialize(CancellationToken token = default)
    {
        const string value = "[Timer]\nOnBootSec=\nOnBootSec=1min\nOnUnitActiveSec=\nOnUnitInactiveSec=\nOnUnitInactiveSec=1min\nRandomizedDelaySec=0\nAccuracySec=1s\n";
        Directory.CreateDirectory(directory, (UnixFileMode)0x1c0);
        using var timer = await FileLease.Acquire(At("timer.lock"), token);
        if (File.Exists(timerOverride) && File.ReadAllText(timerOverride) == value) return;
        files.Write(timerOverride, Encoding.UTF8.GetBytes(value), 0x1a4);
        try
        {
            await runtime.Run(["systemctl", "daemon-reload"], 15, token);
            await runtime.Run(["systemctl", "restart", "xur-os-update.timer"], 15, token);
        }
        catch { File.Delete(timerOverride); throw; }
    }

    public async Task Tick(Func<string, Task<JsonObject?>> execute, Func<JsonObject, Task> notify, CancellationToken token = default)
    {
        Directory.CreateDirectory(directory, (UnixFileMode)0x1c0);
        using var tick = FileLease.TryAcquire(At("schedule-operation.lock"));
        if (tick == null || FileLease.Busy(At("lock"))) return;
        JsonObject window, config;
        using (await Guard(token))
        {
            config = ReadSettings();
            if (!JsonValues.Boolean(config["automatic"])) return;
            var schedule = config["schedule"]!.AsObject();
            window = DurableFiles.ReadObject(Window);
            var now = Now;
            if (JsonValues.Text(window["state"]) == "Waiting")
            {
                var start = window["startsAt"]!.GetValue<double>();
                if (now > start + 120)
                {
                    window["state"] = "Missed";
                    files.WriteJson(Window, window);
                    return;
                }
                if (now >= start) { window["state"] = "Running"; files.WriteJson(Window, window); }
            }
            else
            {
                var warning = schedule["warningMinutes"]!.GetValue<int>() * 60;
                var scheduled = Occurrences(schedule).FirstOrDefault(t =>
                    now >= t - warning && now <= t + 60 && Id(t) != JsonValues.Text(window["id"]));
                if (scheduled == 0) return;
                window = new() { ["id"] = Id(scheduled), ["scheduledAt"] = scheduled, ["state"] = "Checking" };
                files.WriteJson(Window, window);
            }
        }
        var phase = JsonValues.Text(window["state"]);
        if (phase == "Waiting") { await notify(window); return; }
        bool SameWindow(JsonObject current) => JsonValues.Text(current["id"]) == JsonValues.Text(window["id"]) &&
            JsonValues.Text(current["state"]) == phase;
        try
        {
            var before = (await execute("status"))!;
            if (JsonValues.Text(before["problem"]) is {} problem) throw new UserError(problem);
            if (JsonValues.Text(before["current"]?["image"]) != OsUpdate.Channel)
                throw new UserError("The booted deployment does not track the configured upstream channel");
            var queued = before["pending"] != null || JsonValues.Boolean(before["rollbackQueued"]);
            if (!queued) await execute(phase == "Running" ? "stage" : "check");
            var after = !queued && phase == "Checking" ? (await execute("status"))! : null;
            using var guard = await Guard(token);
            if (!SameWindow(DurableFiles.ReadObject(Window))) return;
            if (queued) window["state"] = "Cancelled";
            else if (phase == "Running") window["state"] = "Complete";
            else if (!JsonNode.DeepEquals(config, ReadSettings())) return;
            else if (JsonValues.Text(after?["problem"]) is {} issue) throw new UserError(issue);
            else if (after!["pending"] != null || JsonValues.Boolean(after["rollbackQueued"]) || after["available"] == null ||
                JsonValues.Text(after["available"]?["digest"]) == JsonValues.Text(after["current"]?["digest"]))
                window["state"] = "UpToDate";
            else
            {
                var warning = config["schedule"]!["warningMinutes"]!.GetValue<int>() * 60;
                window["state"] = "Waiting";
                window["startsAt"] = Math.Max(JsonValues.Integer(window["scheduledAt"])!.Value, Now + warning);
                window["version"] = JsonValues.Text(after["available"]?["version"]);
                window["notified"] = new JsonArray();
            }
            files.WriteJson(Window, window);
        }
        catch (Exception error)
        {
            // A cancelled check or deployment still needs a terminal receipt.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using var guard = await Guard(cleanup.Token);
            var current = DurableFiles.ReadObject(Window);
            if (SameWindow(current))
            {
                current["state"] = "Failed";
                current["message"] = error.Message;
                files.WriteJson(Window, current);
            }
            throw;
        }
        if (JsonValues.Text(window["state"]) == "Waiting") await notify(window);
    }
}
