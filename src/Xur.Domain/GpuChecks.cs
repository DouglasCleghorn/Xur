namespace Xur.Domain;

public enum GpuCheckState { Inconclusive, Passed, Failed, Unsupported }

public record GpuCheckDevice(string Pci, string Label, string Name);
public record GpuPeerCheck(string From, string To, GpuCheckState State, string Detail);
public record GpuUnlockCheck(string Pci, GpuCheckState State, string Detail, double? OperationsPerCycle = null);
public record GpuMeasurements(DateTimeOffset CheckedAt, GpuPeerCheck[] Peers, GpuUnlockCheck[] Unlock);
public record GpuCheckReport(GpuCheckDevice[] Devices, GpuMeasurements? Results = null, string? Error = null);
