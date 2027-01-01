using System.Text;
using System.Text.Json.Nodes;
using Xur.IO;

namespace Xur.Util;

/// <summary>Standalone OS operations, with durable progress and a separate power guard.</summary>
public sealed partial class OsUpdate(string state, string configuration, string installed, Runtime runtime, DurableFiles files,
    string runDirectory = "/run", string releaseFile = "/etc/os-release", Func<BootSpace?>? bootSpace = null)
{
    public UpdateSchedule Schedule { get; } = new(state, runtime, files);
    public static OsUpdate Installed() => new("/var/lib/xur/updates", "/etc/xur/upstream.json", "/var/lib/xur/installed",
        new Runtime(), new DurableFiles(), bootSpace: BootSpace.Read);
    public const string Channel = "ghcr.io/ublue-os/bazzite-nvidia-open:stable";
    string PathOf(string name) => Path.Combine(state, name);
    static JsonObject? Entry(JsonNode? value)
    {
        if (value?["image"] is null) return null;
        var image = value["image"] as JsonObject ?? throw new InvalidDataException("Invalid bootc image status.");
        var digest = JsonValues.Text(image["imageDigest"]);
        var reference = JsonValues.Text(image["image"]?["image"]);
        if (string.IsNullOrEmpty(digest) || string.IsNullOrEmpty(reference)) throw new InvalidDataException("Incomplete bootc image status.");
        return new() { ["version"] = JsonValues.Text(image["version"]) is { Length: >0 } version ? version : digest,
            ["digest"] = digest, ["image"] = reference,
            ["downloadOnly"] = JsonValues.Boolean(value["downloadOnly"]) };
    }
    public static JsonObject Snapshot(JsonObject raw, JsonObject? rpm = null)
    {
        var status = raw["status"] as JsonObject ?? throw new InvalidDataException("Invalid bootc status.");
        var result = new JsonObject { ["current"] = Entry(status["booted"]), ["pending"] = Entry(status["staged"]), ["previous"] = Entry(status["rollback"]),
            ["available"] = Entry(new JsonObject { ["image"] = status["booted"]?["cachedUpdate"]?.DeepClone() }),
            ["rollbackQueued"] = JsonValues.Text(raw["spec"]?["bootOrder"]) == "rollback" || JsonValues.Boolean(status["rollbackQueued"]) };
        OsDeployments.Resolve(result, status, rpm);
        return result;
    }
    async Task<JsonObject> Bootc(CancellationToken token) =>
        JsonNode.Parse(await runtime.Run(["bootc", "status", "--json"], 30, token))!.AsObject();
    async Task<JsonObject> RpmStatus(CancellationToken token) =>
        JsonNode.Parse(await runtime.Run(["rpm-ostree", "status", "--json"], 10, token)) as JsonObject
        ?? throw new IOException("Invalid rpm-ostree status.");
    async Task<JsonObject> BootStatus(CancellationToken token)
    {
        var raw = await Bootc(token);
        JsonObject? rpm = null;
        if (raw["status"] is JsonObject status && OsDeployments.NeedsRpm(status))
        {
            try { rpm = await RpmStatus(token); }
            catch (Exception e) when (!token.IsCancellationRequested && e is IOException or System.Text.Json.JsonException
                or OperationCanceledException or System.ComponentModel.Win32Exception) { /* Unverified images stay read-only. */ }
        }
        var result = Snapshot(raw, rpm);
        if (JsonValues.Boolean(result["layered"]) && result["problem"] == null &&
            result["pending"] == null && !JsonValues.Boolean(result["rollbackQueued"]) && result["available"] == null)
            result["available"] = OsDeployments.CachedImage(result, DurableFiles.ReadObject(PathOf("layered-update.json")));
        if (result["current"] == null)
        {
            // A release label can explain what is running, but can never authorize a change.
            try
            {
                var release = File.ReadLines(releaseFile).Select(line => line.Split('=', 2)).Where(p => p.Length == 2).ToArray();
                foreach (var key in new[] { "OSTREE_VERSION", "VERSION", "VERSION_ID" })
                    if (release.FirstOrDefault(p => p[0] == key)?[1].Trim().Trim('"', '\'') is { Length: > 0 } version)
                    { result["releaseVersion"] = version; break; }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return result;
    }
    bool Automatic() => !File.Exists(PathOf("settings.json")) || JsonValues.RequiredBoolean(DurableFiles.ReadObject(PathOf("settings.json"))["automatic"]);
    // systemd owns the runtime directory until the native writer has exited,
    // including when the client that started it is interrupted.
    bool Deploying => Directory.Exists(Path.Combine(runDirectory, "xur-os-deploy"));
    public bool PowerBlocked() => FileLease.Busy(PathOf("power.lock")) || Deploying;
    public async Task<JsonObject> Observe(CancellationToken token = default)
    {
        var busy = FileLease.Busy(PathOf("lock")) || Deploying;
        var result = busy ? DurableFiles.ReadJson(PathOf("deployment.json")) as JsonObject : null;
        result ??= await BootStatus(token);
        if (!busy && bootSpace?.Invoke() is { Low: true } space) result["bootSpaceWarning"] = space.Description;
        result["automatic"] = Automatic(); result["operation"] = DurableFiles.ReadJson(PathOf("operation.json"));
        var logs = Tail(PathOf("operation.log"));
        if (busy && JsonValues.Text(result["operation"]?["stage"]) == "Running" &&
            Guid.TryParseExact(JsonValues.Text(result["operation"]?["id"]), "N", out var id))
            logs += await ServiceLog(id, token);
        result["logs"] = Limit(logs); result["busy"] = busy;
        if (!busy && result["operation"] is JsonObject operation && JsonValues.Text(operation["stage"]) == "Running")
        { operation["stage"] = "Interrupted"; operation["message"] = "Operation interrupted. Current deployment status is shown above."; }
        if (!busy && result["pending"] == null && !JsonValues.Boolean(result["rollbackQueued"]) &&
            result["operation"] is JsonObject last && JsonValues.Text(last["message"]) == "Reboot to finish")
            last["message"] = "No deployment is currently queued.";
        return result;
    }
    static string Tail(string path)
    {
        if (!File.Exists(path)) return "";
        using var stream = File.OpenRead(path); stream.Position = Math.Max(0, stream.Length - 96000);
        using var reader = new StreamReader(stream, Encoding.UTF8); return reader.ReadToEnd();
    }
    static string Limit(string text) => text.Length > 24000 ? text[^24000..] : text;
    static string Unit(Guid id, string verb) => $"xur-os-native-{id:N}-{verb}.service";

    // SELinux can deny PID 1 access to the caller's pipes and state files.
    // Let the service log to journald. Read only this operation's units, both
    // for live progress and to retain the last log across a reboot.
    async Task<string> ServiceLog(Guid id, CancellationToken token)
    {
        try
        {
            var bytes = await runtime.Run(["journalctl", "--boot", "--quiet", "--no-pager", "--output=cat", "--lines=256",
                "--unit=" + Unit(id, "switch"), "--unit=" + Unit(id, "upgrade"), "--unit=" + Unit(id, "rollback"),
                "--unit=" + Unit(id, "refs"), "--unit=" + Unit(id, "cleanup")], 8, token);
            return Limit(Encoding.UTF8.GetString(bytes));
        }
        catch (Exception e) when (!token.IsCancellationRequested &&
            e is IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
        { return "Could not read the OS update service log.\n"; }
    }
    async Task RunNative(Guid id, Stream log, string tool, string[] arguments, int seconds, CancellationToken token)
    {
        // PID 1 must exec the install_exec_t binary directly to enter
        // install_t. A child of xurutil cannot write a newer policy's labels.
        var check = arguments is ["upgrade", "--check"];
        var unchanged = tool == "rpm-ostree" && check;
        string[] guard = check ? [] : ["--property=RuntimeDirectory=xur-os-deploy"];
        string[] success = unchanged ? ["--property=SuccessExitStatus=77"] : [];
        var exit = await runtime.RunLogged(["systemd-run", "--collect", "--wait", "--quiet", "--unit=" + Unit(id, arguments[0]),
            "--property=StandardOutput=journal", "--property=StandardError=journal", ..success,
            "--service-type=exec", $"--property=RuntimeMaxSec={seconds}", ..guard,
            "--", "/usr/bin/" + tool, ..arguments], log, seconds + 60, token);
        // rpm-ostree upgrade --check implies --unchanged-exit-77.
        if (exit != 0 && !(unchanged && exit == 77))
            throw new IOException(tool + " failed. Review the OS update log.");
    }
    public static void VerifyStage(JsonObject after, JsonObject? before = null)
    {
        if (JsonValues.Text(after["problem"]) is {} problem) throw new UserError(problem);
        if (after["pending"] is not null && JsonValues.Text(after["pending"]?["image"]) != Channel) throw new UserError("Unexpected staged image");
        if (JsonValues.Boolean(after["pending"]?["downloadOnly"])) throw new UserError("The image was downloaded but is not ready to boot.");
        bool Expected(JsonNode? candidate) => candidate != null && JsonValues.Text(candidate["digest"]) != JsonValues.Text(after["current"]?["digest"]);
        if (after["pending"] is null && (Expected(before?["available"]) || Expected(after["available"])))
            throw new UserError("An OS update is available but no deployment was staged. Review the update log and retry.");
    }
    public void RequireInstalled(uint? user = null)
    {
        if ((user ?? Linux.EffectiveUser()) != 0) throw new UserError("Root is required");
        if (!File.Exists(installed)) throw new UserError("Updates are available after installation");
        if (JsonValues.Text(DurableFiles.ReadObject(configuration)["channel"]) != Channel) throw new UserError("Unsupported upstream update source");
    }

    public async Task<JsonObject?> Execute(string action, CancellationToken token = default, uint? user = null,
        JsonObject? request = null, Func<JsonObject, Task>? notify = null)
    {
        // Recovery power checks must not depend on configuration, bootc or old operation records.
        if (action == "power-status")
        {
            if ((user ?? Linux.EffectiveUser()) != 0) throw new UserError("Root is required");
            return new() { ["blocked"] = PowerBlocked() };
        }
        RequireInstalled(user);
        if (action == "status") return await Schedule.Describe(await Observe(token), token);
        if (action == "initialize") { await Schedule.Initialize(token); return null; }
        if (action is "schedule" or "skip" or "enable" or "disable")
        {
            await Schedule.Configure(action, request?["schedule"] as JsonObject, JsonValues.Text(request?["windowId"]), token);
            if (action != "skip") await Schedule.Initialize(token);
            return null;
        }
        if (action == "auto")
        {
            await Schedule.Tick(operation => Execute(operation, token, user), notify ?? (_ => Task.CompletedTask), token);
            await MaintainBoot(token);
            return null;
        }
        if (action is not ("check" or "stage" or "rollback")) throw new UserError("Unknown update action");
        Directory.CreateDirectory(state, (UnixFileMode)0x1c0);
        using var lease = FileLease.TryAcquire(PathOf("lock")) ?? throw new UserError("An OS update operation is already running");
        if (Deploying) throw new UserError("An OS deployment is still running.");
        var before = await BootStatus(token); files.WriteJson(PathOf("deployment.json"), before);
        if (JsonValues.Text(before["problem"]) is {} problem) throw new UserError(problem);
        if (JsonValues.Text(before["current"]?["image"]) != Channel) throw new UserError("The booted deployment does not track the configured upstream channel");
        if (before["pending"] is not null || JsonValues.Boolean(before["rollbackQueued"]))
            throw new UserError("A deployment is already queued. Reboot before changing it");
        if (action == "rollback" && before["previous"] is null) throw new UserError("No previous deployment is available");
        var id = Guid.NewGuid();
        var operation = new JsonObject { ["id"] = id.ToString("N"), ["action"] = action, ["stage"] = "Running", ["updated"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d, ["message"] = "" };
        files.WriteJson(PathOf("operation.json"), operation);
        await using var log = new FileStream(PathOf("operation.log"), FileMode.Create, FileAccess.Write, FileShare.Read);
        var layered = JsonValues.Boolean(before["layered"]);
        Task Run(string[] arguments, int seconds) =>
            RunNative(id, log, layered ? "rpm-ostree" : "bootc", arguments, seconds, token);
        string? registryNote = null;
        try
        {
            if (action == "check")
            {
                // A failed refresh must not leave a previous registry result on display.
                File.Delete(PathOf("layered-update.json"));
                await Run(["upgrade", "--check"], 600);
            }
            if (action == "stage")
            {
                using var guard = await FileLease.Acquire(PathOf("power.lock"), token);
                if (bootSpace?.Invoke() is { Low: true } space)
                {
                    await ReclaimBoot(space, id, log, token);
                    var fresh = await BootStatus(token);
                    if (fresh["problem"] != null || fresh["pending"] != null || JsonValues.Boolean(fresh["rollbackQueued"]) ||
                        layered != JsonValues.Boolean(fresh["layered"]) || !JsonNode.DeepEquals(fresh["current"], before["current"]))
                        throw new UserError("The deployment changed while preparing /boot. Check the boot order.");
                    files.WriteJson(PathOf("deployment.json"), fresh);
                }
                // rpm-ostree follows the verified signed origin and preserves
                // local packages and initramfs settings. Never reset or rebase it.
                if (layered) await Run(["upgrade"], 7200);
                else
                {
                    await Run(["switch", "--enforce-container-sigpolicy", Channel], 7200);
                    var switched = await BootStatus(token);
                    if (JsonValues.Text(switched["problem"]) is {} issue) throw new UserError(issue);
                    if (JsonValues.Boolean(switched["rollbackQueued"]) || JsonValues.Boolean(switched["layered"]))
                        throw new UserError("The deployment changed during the update. Check the boot order.");
                    if (switched["pending"] == null) await Run(["upgrade"], 7200);
                }
            }
            if (action == "rollback")
            { using var guard = await FileLease.Acquire(PathOf("power.lock"), token); await Run(["rollback"], 300); }
            var after = await BootStatus(token);
            if (JsonValues.Text(after["problem"]) is {} error) throw new UserError(error);
            if (layered && action == "check" && JsonValues.Boolean(after["layered"]) &&
                after["pending"] == null && !JsonValues.Boolean(after["rollbackQueued"]) && after["available"] == null)
            {
                // rpm-ostree may return 77 when it tries to read manifest
                // metadata from the layered commit instead of the base.
                var info = await runtime.Run(["skopeo", "inspect", "--no-tags", "docker://" + Channel], 90, token);
                var candidate = OsDeployments.RegistryImage(after, JsonNode.Parse(info)!.AsObject());
                if (candidate != null) files.WriteJson(PathOf("layered-update.json"), candidate);
                registryNote = candidate == null ? "The stable image digest matches the running image." :
                    "The stable channel has a new base image: " + JsonValues.Text(candidate["version"]);
            }
            if (action == "rollback" && !JsonValues.Boolean(after["rollbackQueued"])) throw new UserError("Boot order did not change");
            if (after["pending"] is not null && JsonValues.Text(after["pending"]?["image"]) != Channel) throw new UserError("Unexpected staged image");
            if (action == "stage") VerifyStage(after, before);
            operation["stage"] = "Complete";
            operation["message"] = after["pending"] is not null || JsonValues.Boolean(after["rollbackQueued"]) ? "Reboot to finish" : action == "stage" ? "Already up to date" : "Check complete";
        }
        catch (Exception error) { operation["stage"] = "Failed"; operation["message"] = error.Message; throw; }
        finally
        {
            operation["updated"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000d;
            files.WriteJson(PathOf("operation.json"), operation);
            var journal = await ServiceLog(id, CancellationToken.None);
            if (registryNote != null) journal += "\n" + registryNote + "\n";
            await log.WriteAsync(Encoding.UTF8.GetBytes(journal));
        }
        return null;
    }
}
