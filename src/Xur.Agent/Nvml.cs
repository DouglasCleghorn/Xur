using System.Runtime.InteropServices;
using System.Text;
using Xur.Domain;

namespace Xur.Agent;

// One lazy NVML session per agent. Serialize handle lookup, use and shutdown so
// a driver reset cannot invalidate a handle while another reader is using it.
// No native dependency is loaded on a machine without NVIDIA hardware.
internal sealed partial class Nvml : IDisposable
{
    internal static readonly Nvml Shared = new();
    internal sealed record Identity(string Uuid, string Name, long MemoryMiB);
    internal sealed record Limits(string Uuid, double Current, double Default, double Min, double Max);
    readonly Dictionary<string, nint> handles = new(StringComparer.OrdinalIgnoreCase);
    readonly object gate = new();
    bool initialized, disposed;
    long retryAt;
    const int Unsupported = 3, InsufficientSize = 7, VersionMismatch = 25;
    const double MiB = 1024 * 1024;

    sealed class DriverError(int code) : Exception
    {
        public int Code => code;
    }

    static void Require(int code)
    {
        if (code != 0) throw new DriverError(code);
    }

    static bool Optional(int code)
    {
        if (code is Unsupported or 4) return false; // unsupported or permission denied
        Require(code);
        return true;
    }

    T? Query<T>(Func<T> read) where T : class
    {
        lock (gate)
        {
            if (disposed || Environment.TickCount64 < retryAt) return null;
            try
            {
                if (!initialized)
                {
                    Require(Init());
                    initialized = true;
                }
                return read();
            }
            catch (DriverError e)
            {
                // Uninitialized, driver unloaded, GPU lost, reset required, or
                // an unknown driver error. Drop all handles before reattaching.
                if (!initialized || e.Code is 1 or 9 or 15 or 16 or 999) Reset();
            }
            catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                // Older drivers can lack one binding while other APIs still work.
                if (!initialized) Reset();
            }
            return null;
        }
    }

    void Reset()
    {
        handles.Clear();
        retryAt = Environment.TickCount64 + 30_000;
        if (!initialized) return;
        initialized = false;
        try { Shutdown(); } catch (EntryPointNotFoundException) { }
    }

    public void Dispose()
    {
        lock (gate) { disposed = true; Reset(); }
    }

    internal bool HasHandle(string pci) { lock (gate) return handles.ContainsKey(pci); }

    nint Device(string pci)
    {
        if (!handles.TryGetValue(pci, out var device))
        {
            Require(HandleByPci(pci, out device));
            if (device == 0) throw new DriverError(999);
            handles.Add(pci, device);
        }
        return device;
    }

    static string Text(byte[] buffer)
    {
        var length = Array.IndexOf(buffer, (byte)0);
        if (length <= 0) throw new DriverError(999);
        return Encoding.UTF8.GetString(buffer, 0, length);
    }

    static string Uuid(nint device)
    {
        var bytes = new byte[128];
        Require(GetUuid(device, bytes, (uint)bytes.Length));
        var id = Text(bytes);
        if (!id.StartsWith("GPU-", StringComparison.Ordinal)) throw new DriverError(999);
        return id;
    }

    nint CheckedDevice(GpuDevice gpu)
    {
        var device = Device(gpu.Pci);
        if (gpu.RuntimeId.StartsWith("GPU-", StringComparison.Ordinal) &&
            !StringComparer.OrdinalIgnoreCase.Equals(Uuid(device), gpu.RuntimeId))
            throw new DriverError(15);
        return device;
    }

    static Memory ReadMemory(nint device)
    {
        // v2 reports firmware reservations separately from allocated VRAM.
        var info = new MemoryV2 { Version = (uint)Marshal.SizeOf<MemoryV2>() | (2u << 24) };
        try
        {
            var code = GetMemoryV2(device, ref info);
            if (code == 0) return new() { Total = info.Total, Used = info.Used, Free = info.Free };
            if (code is not (Unsupported or VersionMismatch)) Require(code);
        }
        catch (EntryPointNotFoundException) { }
        Require(GetMemory(device, out var memory));
        return memory;
    }

    internal Identity? Identify(string pci) => Query(() =>
    {
        var device = Device(pci);
        var name = new byte[256];
        Require(GetName(device, name, (uint)name.Length));
        var memory = ReadMemory(device);
        if (memory.Total < MiB) throw new DriverError(999);
        return new Identity(Uuid(device), Text(name), (long)(memory.Total / MiB));
    });

    static string Driver()
    {
        var bytes = new byte[128];
        Require(GetDriver(bytes, (uint)bytes.Length));
        return Text(bytes);
    }

    internal string? DriverVersion() => Query(Driver);

    internal string? MinorNumber(GpuDevice gpu) => Query(() =>
    {
        Require(GetMinor(CheckedDevice(gpu), out var minor));
        return minor.ToString(System.Globalization.CultureInfo.InvariantCulture);
    });

    // TopologyCommonAncestor only describes PCIe. Preserve the richer CLI
    // topology probe for NVLink (including inactive links and peer speeds).
    internal GpuTopology? Topology(GpuDevice[] cards) => Query(() =>
    {
        var devices = cards.Select(CheckedDevice).ToArray();
        foreach (var device in devices)
        {
            var code = GetLinkState(device, 0, out _);
            if (code == 0) throw new DriverError(Unsupported);
            if (code is not (2 or Unsupported)) Require(code);
        }
        var links = new List<GpuLink>();
        for (int i = 0; i < devices.Length; i++)
            for (int j = i + 1; j < devices.Length; j++)
            {
                Require(GetAncestor(devices[i], devices[j], out var level));
                var connection = level switch
                {
                    10 => "PIX", 20 => "PXB", 30 => "PHB", 40 => "NODE", 50 => "SYS",
                    _ => throw new DriverError(Unsupported)
                };
                links.Add(new(cards[i].Pci, cards[j].Pci, "PCIe", null, null, connection));
            }
        return new GpuTopology(DateTimeOffset.UtcNow, links.ToArray(), State: "Observed");
    });

    internal Limits? PowerLimits(GpuDevice gpu) => Query(() =>
    {
        var device = CheckedDevice(gpu);
        Require(GetPowerLimit(device, out var current));
        Require(GetDefaultLimit(device, out var normal));
        Require(GetConstraints(device, out var min, out var max));
        return new Limits(Uuid(device), current / 1000d, normal / 1000d, min / 1000d, max / 1000d);
    });

    // A context can appear between sizing and reading the list. Retry with
    // headroom, and never treat a failed or truncated list as proof of release.
    static ProcessInfo[] Processes(nint device, bool graphics)
    {
        var buffer = new ProcessInfo[16];
        for (int attempt = 0; attempt < 4; attempt++)
        {
            var count = (uint)buffer.Length;
            var code = graphics ? Graphics(device, ref count, buffer) : Compute(device, ref count, buffer);
            if (code == InsufficientSize && count <= 65536)
            {
                buffer = new ProcessInfo[count + 8];
                continue;
            }
            Require(code);
            if (count > buffer.Length) throw new DriverError(InsufficientSize);
            for (var i = 0; i < count; i++)
                if (buffer[i].Pid is 0 or > int.MaxValue) throw new DriverError(999);
            return buffer[..(int)count];
        }
        throw new DriverError(InsufficientSize);
    }

    internal int[]? ComputePids(GpuDevice gpu) => Query(() =>
        Processes(CheckedDevice(gpu), false).Select(p => checked((int)p.Pid)).ToArray());

    static double? Temperature(nint device)
    {
        var value = new TemperatureInfo { Version = (uint)Marshal.SizeOf<TemperatureInfo>() | (1u << 24) };
        try
        {
            var code = GetTemperatureV(device, ref value);
            if (code != VersionMismatch) return Optional(code) ? value.Degrees : null;
        }
        catch (EntryPointNotFoundException) { }
        return Optional(GetTemperature(device, 0, out var degrees)) ? degrees : null;
    }

    internal GpuTelemetry? Sample(GpuDevice gpu, DateTimeOffset at) => Query(() =>
    {
        var device = CheckedDevice(gpu);
        var memory = ReadMemory(device);
        var reading = new GpuReading(at,
            Optional(GetUtilization(device, out var utilization)) ? utilization.Gpu : null,
            memory.Used / MiB, memory.Total / MiB, memory.Free / MiB,
            Optional(GetPower(device, out var power)) ? power / 1000d : null,
            Optional(GetPowerLimit(device, out var limit)) ? limit / 1000d : null,
            Temperature(device),
            Optional(GetFan(device, out var fan)) ? fan : null, null,
            Optional(GetClock(device, 0, out var graphics)) ? graphics : null,
            Optional(GetClock(device, 2, out var ram)) ? ram : null,
            Optional(GetState(device, out var state)) && state <= 15 ? "P" + state : null);
        var processes = Processes(device, false).Concat(Processes(device, true))
            .GroupBy(p => (int)p.Pid)
            .Select(group => new GpuProcess(group.Key, GpuMonitor.ProcessName(group.Key),
                group.Where(p => p.Bytes != ulong.MaxValue).Select(p => (double?)(p.Bytes / MiB)).Max()))
            .ToArray();
        return new GpuTelemetry(gpu, Driver(), reading, [], processes);
    });
}
