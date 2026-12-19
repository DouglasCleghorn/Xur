using Xur.Domain;

namespace Xur.Agent;

// One inventory for display and telemetry. Workload planning, assignment and
// release continue to use the live probes directly. A cold start or an expired
// snapshot has a single reader even when multiple pages open at once.
public sealed class GpuDiscovery(Func<Task<GpuDevice[]>>? observe = null,
    Func<GpuDevice[], Task<GpuTopology>>? topology = null, TimeProvider? clock = null)
{
    readonly TimeProvider time = clock ?? TimeProvider.System;
    readonly SemaphoreSlim inventoryGate = new(1, 1);
    readonly SemaphoreSlim topologyGate = new(1, 1);
    sealed record Inventory(long At, GpuDevice[] Devices);
    volatile Inventory? current;
    (string Pci, string Id)[]? topologyIds;
    GpuTopology? links;
    long topologyAt;

    public async Task<GpuDevice[]> Devices(bool display = true)
    {
        // The 15-second worker refreshes after a minute. Pages can keep using
        // the previous result during that refresh, for at most two minutes.
        var interval = TimeSpan.FromMinutes(display ? 2 : 1);
        bool Valid(Inventory snapshot) => time.GetElapsedTime(snapshot.At) < interval;
        if (current is { } cached && Valid(cached)) return cached.Devices;
        await inventoryGate.WaitAsync();
        try
        {
            if (current is { } ready && Valid(ready)) return ready.Devices;
            var devices = await (observe?.Invoke() ?? GpuInventory.Observe());
            current = new(time.GetTimestamp(), devices);
            return devices;
        }
        finally { inventoryGate.Release(); }
    }

    public async Task<GpuTopology> Topology(GpuDevice[] devices)
    {
        var cards = devices.Where(g => g.Vendor == "NVIDIA").OrderBy(g => g.Pci, StringComparer.Ordinal).ToArray();
        var ids = cards.Select(g => (g.Pci, g.RuntimeId)).ToArray();
        await topologyGate.WaitAsync();
        try
        {
            if (links != null && topologyIds!.SequenceEqual(ids) &&
                time.GetElapsedTime(topologyAt) < TimeSpan.FromMinutes(links.Error == null ? 5 : 1)) return links;
            using var span = RequestTrace.Source.StartActivity("Read GPU topology");
            links = topology != null ? await topology(devices) :
                cards.Length == 0 ? new(time.GetUtcNow(), [], State: "NotApplicable") :
                Nvml.Shared.Topology(cards) ?? await NvLinkTopology.Observe(devices);
            topologyAt = time.GetTimestamp();
            topologyIds = ids;
            return links;
        }
        finally { topologyGate.Release(); }
    }
}
