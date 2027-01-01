using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xur.Agent;
using Xur.Control.Components;
using Xur.Domain;
using static Xur.Domain.GpuCheckState;

static class GpuChecksTests
{
    static readonly string[] pci = ["0000:01:00.0", "0000:02:00.0", "0000:03:00.0", "0000:04:00.0"];

    // Run only in a dedicated test process. Never substitute for a real
    // NVIDIA driver in the agent, the normal test suite or another fixture.
    public static void Driver(string path, Action<bool,string> check)
    {
        var library = NativeLibrary.Load(Path.GetFullPath(path));
        bool available = false;
        NativeLibrary.SetDllImportResolver(typeof(CudaProbe).Assembly, (name, _, _) =>
            name != "libcuda.so.1" ? 0 : available ? library : throw new DllNotFoundException());
        var missing = CudaProbe.Measure(pci);
        check(missing.Unlock.All(c => c.State == Inconclusive) && missing.Peers.All(p => p.State == Inconclusive),
            "Missing CUDA cannot imply success or a locked GPU");

        available = true;
        var data = CudaProbe.Measure(pci);
        GpuPeerCheck Pair(int from, int to) => data.Peers.Single(p => p.From == pci[from] && p.To == pci[to]);
        check(data.Peers.Length == 12 && data.Peers.All(p => p.From != p.To), "Every ordered pair is checked");
        check(Pair(0, 1).State == Failed && Pair(0, 1).Detail.Contains("write") && Pair(1, 0).State == Passed,
            "A corrupted final peer write fails only that direction despite advertised support");
        check(Pair(0, 2).State == Failed && Pair(0, 2).Detail.Contains("read") && Pair(2, 0).State == Passed,
            "A corrupted final read cannot pass on the strength of a write");
        check(Pair(2, 1).State == Unsupported && Pair(1, 2).State == Passed,
            "Asymmetric CUDA capability is reported separately");
        check(data.Unlock[0] is { State: Passed, OperationsPerCycle: > 1000 } &&
            data.Unlock[1] is { State: Inconclusive, OperationsPerCycle: < 512 } && data.Unlock[2].State == Failed,
            "Full rate requires correct BF16 math as well as fast timings");
        check(data.Unlock[3].State == Inconclusive && Pair(0, 3).State == Inconclusive && Pair(3, 0).State == Inconclusive,
            "An out-of-memory context leaves unrelated cards testable");
        check(CudaProbe.Measure(pci).Peers.SequenceEqual(data.Peers), "Peer access and contexts are released after failures");
    }

    public static async Task Run(Action<bool,string> check)
    {
        check(CudaProbe.Supported("NVIDIA GeForce RTX 3090", 8, 6) && CudaProbe.Supported("NVIDIA GeForce RTX 4090", 8, 9)
            && !CudaProbe.Supported("NVIDIA RTX A6000", 8, 6) && !CudaProbe.Supported("NVIDIA GeForce RTX 5090", 12, 0),
            "Do not apply a consumer BF16 limit to other GPU families");
        GpuCheckState Rate(double value) => CudaProbe.Classify(pci[0], [.. Enumerable.Repeat(value, 40)]).State;
        check(Rate(1015) == Passed && Rate(512) == Inconclusive && Rate(550) == Inconclusive &&
            Rate(double.NaN) == Inconclusive && Rate(1500) == Inconclusive, "Stock, ambiguous and invalid timings never prove unlock");
        var first = new GpuDevice(pci[0], "NVIDIA", "RTX 3090", "nvidia", "GPU-1", 24576, [], [], ShortId:"GPU 3");
        var second = first with { Pci = pci[1], ShortId = "GPU 5" };
        var other = first with { Pci = pci[2], Vendor = "AMD" };
        var devices = new[] { other };
        Task<GpuDevice[]> Inventory() => Task.FromResult(devices);
        var data = new GpuMeasurements(DateTimeOffset.UtcNow,
            [new(pci[0], pci[1], Passed, "Verified"), new(pci[1], pci[0], Failed, "Read mismatch")],
            [new(pci[0], Passed, "Above stock", 1015), new(pci[1], Inconclusive, "Retry when idle", 501)]);
        int runs = 0;
        var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new GpuChecks(Inventory, async (ids, ct) =>
        {
            runs++;
            check(ids.SequenceEqual(pci[..2]), "Only inventoried NVIDIA addresses reach the worker");
            await pending.Task.WaitAsync(ct);
            return new(0, JsonSerializer.Serialize(data));
        });
        check((await service.Run(default)).Devices.Length == 0 && runs == 0, "No CUDA launch on non-NVIDIA hosts");
        devices = [second, other, first];
        var idle = await service.Inventory();
        check(runs == 0 && idle.Results == null && idle.Devices[0].Label == "GPU 3", "Opening the page does not run CUDA or renumber cards");
        var run = service.Run(default);
        check((await service.Run(default)).Error != null && runs == 1, "Duplicate GPU checks cannot overlap");
        pending.SetResult();
        var report = await run;
        check(report.Results?.Peers.Length == 2 && report.Error == null, "Partial failure retains the other direction");
        data = data with { Peers = [data.Peers[0], data.Peers[0]] };
        check(await service.Run(default) is { Results:null, Error:not null }, "Duplicate directions cannot masquerade as complete coverage");
        var timeout = new GpuChecks(Inventory, (_, _) => throw new OperationCanceledException());
        check((await timeout.Run(default)).Error?.Contains("timed out") == true, "A timeout never reuses an old result");

        var services = new ServiceCollection();
        services.AddLogging();
        await using var provider = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(provider, provider.GetRequiredService<ILoggerFactory>());
        Task<string> Render(GpuCheckReport value) => renderer.Dispatcher.InvokeAsync(async () =>
            (await renderer.RenderComponentAsync<GpuCheckResults>(ParameterView.FromDictionary(
                new Dictionary<string,object?> { ["Report"] = value }))).ToHtmlString());
        var ready = await Render(idle);
        check(!ready.Contains("passed") && !ready.Contains("verified") && ready.Contains("2 directions"), "Idle checks never predeclare success");
        var html = await Render(report);
        check(html.Contains("GPU 5 accessing GPU 3, Failed") && html.Contains("Read mismatch") && html.Contains("1 of 2 verified")
            && html.Contains("Retry when idle") && html.Contains("1015"), "Results identify the failing direction and individual tensor rates");
        check((await Render(new([idle.Devices[0]]))).Contains("at least two NVIDIA GPUs"), "One GPU can still run the tensor check");
    }
}
