using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

public sealed partial class WorkloadRuntime
{
    readonly DisplaySnapshot<RuntimeObservation> display = new(TimeSpan.FromSeconds(1));

    public Task<RuntimeObservation> ObserveForDisplay(GpuDevice[] devices) =>
        display.Read(() => ObserveUnlocked(profilesOnly: true, displayInventory: devices), identity: devices);

    static RuntimeInstance Pending(Workload w) => new(w.Id, w.Fingerprint, "pending:" + w.Fingerprint, 0,
        File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(), "", "pending", w.Gpus);

    public async Task<RuntimeInstance?> ObserveInstance(string id)
    {
        // Observe the saved receipt, which can differ from the desired service
        // during replacement. Startup and stop still verify the live resources.
        if (!ProfilePolicy.EntityIdentifier(id)) throw new InvalidOperationException("Invalid service workload ID.");
        Workload? saved;
        try { saved = JsonSerializer.Deserialize<Workload>(await File.ReadAllTextAsync(ReceiptPath(id))); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        if (saved?.Id != id) throw new IOException("The service receipt does not match its workload.");
        return await Inspect(saved) ?? Pending(saved);
    }

    async Task<Dictionary<string, RuntimeInstance>> InspectContainers(Workload[] workloads)
    {
        var containers = workloads.Where(w => w.Recipe.Kind is not ("Workstation" or "Robotics") &&
            !T3CodeWorkload.Is(w.Recipe)).ToDictionary(w => Name(w.Id), StringComparer.Ordinal);
        if (containers.Count < 2) return [];
        var result = await Processes.Run("podman", ["container", "inspect", ..containers.Keys], 20);
        return ParseInspections(result.StandardOutput, containers, (w, item) => ReadContainer(w, item, null));
    }

    // Podman may return a partial array and a non-zero status when a name
    // disappears. Recheck missing entries individually with the normal race
    // handling. Never match by position or retain raw inspect data in a cache.
    internal static Dictionary<string, RuntimeInstance> ParseInspections(string json,
        Dictionary<string, Workload> containers, Func<Workload, JsonElement, RuntimeInstance> read)
    {
        Dictionary<string, RuntimeInstance> instances = [];
        if (string.IsNullOrWhiteSpace(json)) return instances;
        JsonDocument document;
        try { document = JsonDocument.Parse(json); }
        catch (JsonException) { return instances; }
        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Array) return instances;
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (!item.TryGetProperty("Name", out var name) || name.GetString() is not string value ||
                    !containers.TryGetValue(value.TrimStart('/'), out var w)) continue;
                instances.Add(w.Id, read(w, item));
            }
        }
        return instances;
    }
}
