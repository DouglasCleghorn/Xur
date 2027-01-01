using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

// The agent never loads CUDA. A timed process owns every test context so a
// driver fault, timeout or disconnect cannot strand GPU allocations here.
internal sealed class GpuChecks(Func<Task<GpuDevice[]>> inventory,
    Func<string[], CancellationToken, Task<ProcessResult>>? probe = null)
{
    readonly SemaphoreSlim gate = new(1, 1);

    public async Task<GpuCheckReport> Inventory()
    {
        var cards = (await inventory()).Where(d => d.Vendor == "NVIDIA")
            .OrderBy(d => d.Pci, StringComparer.Ordinal)
            .Select(d => new GpuCheckDevice(d.Pci, d.ShortId ?? d.Pci, d.Name)).ToArray();
        return new(cards);
    }

    static Task<ProcessResult> Launch(string[] addresses, CancellationToken token)
    {
        var executable = Environment.ProcessPath ?? throw new IOException("Missing agent executable");
        string[] prefix = Path.GetFileName(executable) == "dotnet" ? [typeof(GpuChecks).Assembly.Location] : [];
        return Processes.Run(executable, [.. prefix, "--gpu-checks", .. addresses], 45, token);
    }

    public async Task<GpuCheckReport> Run(CancellationToken token)
    {
        var report = await Inventory();
        if (report.Devices.Length == 0) return report;
        if (!gate.Wait(0))
            return report with { Error = "Another GPU check is running. Try again when it finishes." };
        try
        {
            var addresses = report.Devices.Select(d => d.Pci).ToArray();
            var process = await (probe ?? Launch)(addresses, token);
            if (process.ExitCode == 0 && JsonSerializer.Deserialize<GpuMeasurements>(process.StandardOutput) is {} results
                && Complete(results, addresses))
                return report with { Results = results };
            return report with { Error = "The CUDA check stopped before it finished. Check the NVIDIA driver and available GPU memory." };
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return report with { Error = "The GPU check timed out. Retry when the GPUs are less busy." };
        }
        catch (Exception ex) when (ex is IOException or JsonException or System.ComponentModel.Win32Exception)
        {
            return report with { Error = "Could not read the CUDA test results. Run the checks again." };
        }
        finally { gate.Release(); }
    }

    // Never count an incomplete or duplicate report as full coverage.
    static bool Complete(GpuMeasurements data, string[] ids) =>
        data.Unlock is not null && data.Peers is not null &&
        data.Unlock.Length == ids.Length && data.Peers.Length == ids.Length * (ids.Length - 1) &&
        data.Unlock.All(c => c != null && Enum.IsDefined(c.State)) &&
        data.Peers.All(p => p != null && Enum.IsDefined(p.State)) &&
        data.Unlock.Select(c => c.Pci).ToHashSet().SetEquals(ids) &&
        data.Peers.Select(p => (p.From, p.To)).ToHashSet().SetEquals(
            from a in ids from b in ids where a != b select (a, b));
}
