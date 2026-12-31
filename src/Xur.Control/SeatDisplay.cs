using Xur.Domain;

namespace Xur.Control;

public static class SeatDisplay
{
    public static string Display(GpuDevice? gpu,string pci)=>gpu==null ? "GPU unavailable ("+pci+")" :
        gpu.DisplayName+" · "+(gpu.Displays is {Length:>0}?string.Join(", ",gpu.Displays):"No display detected");

    public static string Controller(ControllerPeripheral item,StationDeviceInventory devices)=>
        (devices.Controllers??[]).Count(c=>c.Name==item.Name)>1
            ? item.Name+" ("+(item.Serial??Path.GetFileName(item.Path))+")" : item.Name;

    public static string Usb(UsbPeripheral item,StationDeviceInventory devices)=>
        devices.Usb.Count(d=>d.Name==item.Name)>1 ? item.Name+" ("+Path.GetFileName(item.Path)+")" : item.Name;

    public static IEnumerable<string> Devices(SeatDefinition seat,StationDeviceInventory devices)
    {
        foreach(var id in seat.Controllers)
            yield return devices.Controllers?.FirstOrDefault(c=>c.Id==id) is {} c?Controller(c,devices):"Disconnected controller";
        foreach(var id in seat.Usb)
            yield return devices.Usb.FirstOrDefault(d=>d.Id==id) is {} d?Usb(d,devices):"Disconnected USB device";
    }

    // The editor can show which other workload would lose a resource before
    // saving. The manager checks the current assignments again under its lock.
    public static Dictionary<string,string> Conflicts(Profile[] profiles,string seatId,StationDeviceInventory devices)
    {
        var conflicts=new Dictionary<string,string>();
        foreach(var profile in profiles)
        foreach(var other in profile.Workloads.Where(w=>w.SeatId!=seatId))
        {
            var owner=other.Name+" in “"+profile.Name+"”";
            foreach(var gpu in other.Gpus)conflicts.TryAdd(gpu,owner);
            foreach(var controller in other.Devices?.Controllers??[])conflicts.TryAdd(controller,owner);
            if(!StationDevicePolicy.ClaimsUsb(other))continue;
            foreach(var id in other.Devices?.Usb??[])
            {
                conflicts.TryAdd(id,owner);
                foreach(var claimed in devices.Usb.Where(d=>d.Id==id))
                foreach(var device in devices.Usb)
                    if(claimed.Hub&&device.Ancestors.Contains(claimed.Path) || device.Hub&&claimed.Ancestors.Contains(device.Path))
                        conflicts.TryAdd(device.Id,owner);
            }
        }
        return conflicts;
    }
}
