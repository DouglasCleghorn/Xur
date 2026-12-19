using System.Text.Json;
using Tmds.DBus.Protocol;
using Xur.Domain;

namespace Xur.Agent;

internal static class SystemServices
{
    const string Bus = "org.freedesktop.systemd1", Root = "/org/freedesktop/systemd1";
    const string Manager = Bus + ".Manager", Unit = Bus + ".Unit", Service = Bus + ".Service";
    static readonly DisplaySnapshot<ServiceState[]> snapshot = new(TimeSpan.FromSeconds(3));
    static readonly SemaphoreSlim watchGate = new(1, 1);
    static IDisposable? subscription;

    // Bound staleness independently of signal delivery. Service start/stop,
    // release checks and display handoffs always query systemd directly.
    public static Task<ServiceState[]> ForDisplay() => snapshot.Read(async () =>
    {
        try
        {
            await Watch();
            return await List();
        }
        catch (Exception e) when (SystemBus.Unavailable(e))
        {
            var units = await Processes.Run("systemctl", ["list-units","--all","--type=service","--output=json","--no-pager"], 10);
            if (units.ExitCode != 0) throw new IOException("Service observation failed");
            using var doc = JsonDocument.Parse(units.StandardOutput);
            return doc.RootElement.EnumerateArray().Select(u => new ServiceState(u.GetProperty("unit").GetString()!,
                u.GetProperty("description").GetString() ?? "", u.GetProperty("active").GetString() ?? "unknown",
                SystemMonitor.Managed(u.GetProperty("unit").GetString()!))).OrderBy(s => s.Name).ToArray();
        }
    });

    static async Task Watch()
    {
        await watchGate.WaitAsync();
        try
        {
            if (subscription != null) return;
            var match = new MatchRule { Type = MessageType.Signal, Sender = Bus, PathNamespace = Root };
            var observer = await DBusConnection.System.AddMatchAsync(match, (Notification n) =>
            {
                snapshot.Invalidate();
                if (n.IsCompletion) Interlocked.Exchange(ref subscription, null);
            }, emitOnCapturedContext: false);
            try
            {
                await SystemBus.Call(Bus, Root, Manager, "Subscribe", static (_, _) => true);
                subscription = observer;
            }
            catch { observer.Dispose(); throw; }
        }
        catch (Exception e) when (SystemBus.Unavailable(e)) { /* TTL still applies on a restricted bus. */ }
        finally { watchGate.Release(); }
    }

    internal static Task<ServiceState[]> List(string pattern = "*.service") => SystemBus.ListUnits(Bus, Root, Manager, pattern, static (message, _) =>
    {
        var reader = message.GetBodyReader();
        var array = reader.ReadArrayStart(DBusType.Struct);
        var services = new List<ServiceState>();
        while (reader.HasNext(array))
        {
            reader.AlignStruct();
            string name = reader.ReadString(), description = reader.ReadString();
            reader.ReadString(); // Load state
            var active = reader.ReadString();
            reader.ReadString(); reader.ReadString(); reader.ReadObjectPath(); // Substate, following, unit path
            reader.ReadUInt32(); reader.ReadString(); reader.ReadObjectPath(); // Job
            if (name.EndsWith(".service", StringComparison.Ordinal))
                services.Add(new(name, description, active, SystemMonitor.Managed(name)));
        }
        return services.OrderBy(s => s.Name).ToArray();
    });

    static async Task<string?> Find(string unit)
    {
        try
        {
            return await SystemBus.Call(Bus, Root, Manager, "GetUnit",
                static (m, _) => m.GetBodyReader().ReadObjectPathAsString(), unit);
        }
        catch (DBusErrorReplyException e) when (e.ErrorName == Bus + ".NoSuchUnit") { return null; }
    }

    public static async Task<string> State(string name, Func<string,string[],int,Task<ProcessResult>>? runner = null)
    {
        if (runner == null)
        {
            try
            {
                var path = await Find(name);
                return path == null ? "inactive" : (await SystemBus.Get(Bus, path, Unit, "ActiveState")).GetString();
            }
            catch (Exception e) when (SystemBus.Unavailable(e)) { }
        }
        string[] args = ["show", name, "--property=ActiveState", "--value"];
        var result = runner != null ? await runner("systemctl", args, 5) : await Processes.Run("systemctl", args, 5);
        return result.ExitCode == 0 ? result.StandardOutput.Trim() : "";
    }

    public static async Task<bool> Active(string name, Func<string,string[],int,Task<ProcessResult>>? runner = null)
    {
        if (runner != null) return (await runner("systemctl", ["is-active", name], 5)).ExitCode == 0;
        return await State(name) is "active" or "reloading" or "refreshing";
    }

    public static async Task<bool> Enabled(string name, Func<string,string[],int,Task<ProcessResult>>? runner = null)
    {
        if (runner == null)
        {
            try
            {
                var state = await SystemBus.Call(Bus, Root, Manager, "GetUnitFileState", static (m, _) => m.GetBodyReader().ReadString(), name);
                return state is "enabled" or "enabled-runtime" or "static" or "indirect" or "generated" or "transient" or "alias";
            }
            catch (Exception e) when (SystemBus.Unavailable(e)) { }
        }
        string[] args = ["is-enabled", name];
        return (runner == null ? await Processes.Run("systemctl", args, 5) : await runner("systemctl", args, 5)).ExitCode == 0;
    }

    public static async Task<string> EnvironmentOf(string name, Func<string,string[],int,Task<ProcessResult>>? runner)
    {
        if (runner == null)
        {
            try
            {
                var path = await Find(name);
                return path == null ? "" : string.Join(' ', (await SystemBus.Get(Bus, path, Service, "Environment")).GetArray<string>()) + " ";
            }
            catch (Exception e) when (SystemBus.Unavailable(e)) { }
        }
        string[] args = ["show", name, "--property=Environment", "--value"];
        return (runner == null ? await Processes.Run("systemctl", args, 5) : await runner("systemctl", args, 5)).StandardOutput;
    }

    public static async Task<string[]> Consoles(Func<string,string[],int,Task<ProcessResult>>? runner)
    {
        if (runner == null)
        {
            try { return (await List("xur-console-*.service")).Select(s => s.Name).ToArray(); }
            catch (Exception e) when (SystemBus.Unavailable(e)) { }
        }
        string[] args = ["list-units","--all","--plain","--no-legend","xur-console-*.service"];
        var units = runner == null ? await Processes.Run("systemctl", args, 5) : await runner("systemctl", args, 5);
        return units.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0]).ToArray();
    }

    public static async Task<(string Invocation, string Result)> ServiceResult(string name)
    {
        try
        {
            var path = await Find(name);
            if (path == null) return ("", "");
            var id = (await SystemBus.Get(Bus, path, Unit, "InvocationID")).GetArray<byte>();
            var result = (await SystemBus.Get(Bus, path, Service, "Result")).GetString();
            var after = (await SystemBus.Get(Bus, path, Unit, "InvocationID")).GetArray<byte>();
            if (id.SequenceEqual(after))
                return (Convert.ToHexStringLower(id), result);
        }
        catch (Exception e) when (SystemBus.Unavailable(e)) { }
        var unit = await Processes.Run("systemctl", ["show", name, "--property=InvocationID,Result"], 5);
        var fields = unit.StandardOutput.Split('\n').Where(l => l.Contains('=')).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        return (fields.GetValueOrDefault("InvocationID", ""), fields.GetValueOrDefault("Result", ""));
    }

    public static async Task<Dictionary<string,string>?> Inspect(string name, bool description,
        Func<string,string[],int,Task<ProcessResult>>? runner = null)
    {
        if (runner == null)
        {
            try
            {
                var path = await Find(name);
                if (path == null) return new() { ["LoadState"] = "not-found" };
                // Bind the PID to the same invocation, even if systemd restarts
                // a process between property reads.
                var before = (await SystemBus.Get(Bus, path, Unit, "InvocationID")).GetArray<byte>();
                var pid = (await SystemBus.Get(Bus, path, Service, "MainPID")).GetUInt32();
                var unit = await SystemBus.GetAll(Bus, path, Unit);
                var id = unit["InvocationID"].GetArray<byte>();
                if (before.SequenceEqual(id) && id.Length == 16)
                    return new() { ["LoadState"] = unit["LoadState"].GetString(), ["ActiveState"] = unit["ActiveState"].GetString(),
                        ["InvocationID"] = id.All(b => b == 0) ? "" : Convert.ToHexStringLower(id),
                        ["Description"] = unit["Description"].GetString(), ["MainPID"] = pid.ToString() };
            }
            catch (Exception e) when (SystemBus.Unavailable(e)) { }
        }
        string[] args = ["show", name, "--property=LoadState,ActiveState,MainPID,InvocationID" + (description ? ",Description" : "")];
        var result = runner == null ? await Processes.Run("systemctl", args, 10) : await runner("systemctl", args, 10);
        var fields = result.StandardOutput.Split('\n').Where(l => l.Contains('=')).Select(l => l.Split('=', 2)).ToDictionary(p => p[0], p => p[1]);
        return result.ExitCode == 0 || fields.GetValueOrDefault("LoadState") == "not-found" ? fields : null;
    }
}
