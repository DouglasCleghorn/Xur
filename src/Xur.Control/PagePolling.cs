using Xur.Domain;
namespace Xur.Control;
public static class PagePolling
{
    // The model list updates publisher images in place while a scan is running.
    public static string Models(ModelScanStatus? status)=>Canonical.Hash(new{CapturedAt=status?.CapturedAt,Scanning=status?.Scanning,Import=status?.Import});
    public static string Tailscale(Appliance device)=>Canonical.Hash(new{device.TailscaleState,device.TailUrl,device.TailServeReady,device.TailServeStatus,device.TailLoginUrl,device.QrRunning,device.ConfirmedAdministrator,device.EnrollmentError});
}
