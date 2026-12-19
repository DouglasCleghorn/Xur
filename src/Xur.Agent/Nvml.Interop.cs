using System.Runtime.InteropServices;
using Xur.IO;

namespace Xur.Agent;

// Linux NVML ABI. The v3 process queries take nvmlProcessInfo_t (the v2
// structure), including its two MIG IDs after the aligned 64-bit memory size.
internal sealed partial class Nvml
{
    [StructLayout(LayoutKind.Sequential)] struct Utilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] struct Memory { public ulong Total, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] struct MemoryV2 { public uint Version; public ulong Total, Reserved, Free, Used; }
    [StructLayout(LayoutKind.Sequential)] struct ProcessInfo { public uint Pid; public ulong Bytes; public uint GpuInstance, ComputeInstance; }
    [StructLayout(LayoutKind.Sequential)] struct TemperatureInfo { public uint Version, Sensor; public int Degrees; }

    const string Library = "libnvidia-ml.so.1";

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlInit_v2();
    static int Init()
    {
        using var trace = PlatformTrace.Native(nameof(nvmlInit_v2));
        return trace.Result(nvmlInit_v2());
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlShutdown();
    static int Shutdown()
    {
        using var trace = PlatformTrace.Native(nameof(nvmlShutdown));
        return trace.Result(nvmlShutdown());
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetHandleByPciBusId_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string pci, out nint device);
    static int HandleByPci(string pci, out nint device)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetHandleByPciBusId_v2));
        return trace.Result(nvmlDeviceGetHandleByPciBusId_v2(pci, out device));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetUUID(nint device, [Out] byte[] uuid, uint size);
    static int GetUuid(nint device, byte[] uuid, uint size)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetUUID));
        return trace.Result(nvmlDeviceGetUUID(device, uuid, size));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetName(nint device, [Out] byte[] name, uint size);
    static int GetName(nint device, byte[] name, uint size)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetName));
        return trace.Result(nvmlDeviceGetName(device, name, size));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlSystemGetDriverVersion([Out] byte[] version, uint size);
    static int GetDriver(byte[] version, uint size)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlSystemGetDriverVersion));
        return trace.Result(nvmlSystemGetDriverVersion(version, size));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetMemoryInfo_v2(nint device, ref MemoryV2 memory);
    static int GetMemoryV2(nint device, ref MemoryV2 memory)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetMemoryInfo_v2));
        return trace.Result(nvmlDeviceGetMemoryInfo_v2(device, ref memory));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetMemoryInfo(nint device, out Memory memory);
    static int GetMemory(nint device, out Memory memory)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetMemoryInfo));
        return trace.Result(nvmlDeviceGetMemoryInfo(device, out memory));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetUtilizationRates(nint device, out Utilization utilization);
    static int GetUtilization(nint device, out Utilization utilization)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetUtilizationRates));
        return trace.Result(nvmlDeviceGetUtilizationRates(device, out utilization));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetPowerUsage(nint device, out uint milliwatts);
    static int GetPower(nint device, out uint milliwatts)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetPowerUsage));
        return trace.Result(nvmlDeviceGetPowerUsage(device, out milliwatts));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetPowerManagementLimit(nint device, out uint milliwatts);
    static int GetPowerLimit(nint device, out uint milliwatts)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetPowerManagementLimit));
        return trace.Result(nvmlDeviceGetPowerManagementLimit(device, out milliwatts));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetPowerManagementDefaultLimit(nint device, out uint milliwatts);
    static int GetDefaultLimit(nint device, out uint milliwatts)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetPowerManagementDefaultLimit));
        return trace.Result(nvmlDeviceGetPowerManagementDefaultLimit(device, out milliwatts));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetPowerManagementLimitConstraints(nint device, out uint min, out uint max);
    static int GetConstraints(nint device, out uint min, out uint max)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetPowerManagementLimitConstraints));
        return trace.Result(nvmlDeviceGetPowerManagementLimitConstraints(device, out min, out max));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetClockInfo(nint device, uint domain, out uint mhz);
    static int GetClock(nint device, uint domain, out uint mhz)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetClockInfo));
        return trace.Result(nvmlDeviceGetClockInfo(device, domain, out mhz));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetFanSpeed(nint device, out uint percent);
    static int GetFan(nint device, out uint percent)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetFanSpeed));
        return trace.Result(nvmlDeviceGetFanSpeed(device, out percent));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetTemperature(nint device, uint sensor, out uint degrees);
    static int GetTemperature(nint device, uint sensor, out uint degrees)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetTemperature));
        return trace.Result(nvmlDeviceGetTemperature(device, sensor, out degrees));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetTemperatureV(nint device, ref TemperatureInfo value);
    static int GetTemperatureV(nint device, ref TemperatureInfo value)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetTemperatureV));
        return trace.Result(nvmlDeviceGetTemperatureV(device, ref value));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetPerformanceState(nint device, out uint state);
    static int GetState(nint device, out uint state)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetPerformanceState));
        return trace.Result(nvmlDeviceGetPerformanceState(device, out state));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetComputeRunningProcesses_v3(nint device, ref uint count, [Out] ProcessInfo[] processes);
    static int Compute(nint device, ref uint count, ProcessInfo[] processes)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetComputeRunningProcesses_v3));
        return trace.Result(nvmlDeviceGetComputeRunningProcesses_v3(device, ref count, processes));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetGraphicsRunningProcesses_v3(nint device, ref uint count, [Out] ProcessInfo[] processes);
    static int Graphics(nint device, ref uint count, ProcessInfo[] processes)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetGraphicsRunningProcesses_v3));
        return trace.Result(nvmlDeviceGetGraphicsRunningProcesses_v3(device, ref count, processes));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetTopologyCommonAncestor(nint device, nint peer, out uint level);
    static int GetAncestor(nint device, nint peer, out uint level)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetTopologyCommonAncestor));
        return trace.Result(nvmlDeviceGetTopologyCommonAncestor(device, peer, out level));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetNvLinkState(nint device, uint link, out uint active);
    static int GetLinkState(nint device, uint link, out uint active)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetNvLinkState));
        return trace.Result(nvmlDeviceGetNvLinkState(device, link, out active));
    }

    [DllImport(Library, ExactSpelling = true)]
    static extern int nvmlDeviceGetMinorNumber(nint device, out uint minor);
    static int GetMinor(nint device, out uint minor)
    {
        using var trace = PlatformTrace.Native(nameof(nvmlDeviceGetMinorNumber));
        return trace.Result(nvmlDeviceGetMinorNumber(device, out minor));
    }
}
