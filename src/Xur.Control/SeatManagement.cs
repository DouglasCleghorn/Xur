using Xur.Domain;

namespace Xur.Control;

internal static class SeatInventory
{
    public static async Task<StationDeviceInventory> Read(Appliance device)
    {
        try
        {
            if(await device.Agent.GetFromJsonAsync<StationDeviceInventory>("/station-devices") is {} result)return result;
        }
        catch(Exception e) when(e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException) { }
        return new([],[],["Device inventory unavailable."]);
    }
}

public sealed partial class ProfileManager
{
    public async Task<SeatDefinition[]> Seats()
    {
        await gate.WaitAsync();
        try{return store.List<SeatDefinition>("seat").OrderBy(s=>s.Name,StringComparer.OrdinalIgnoreCase).ToArray();}
        finally{gate.Release();}
    }

    Workload ResolveSeat(Workload workload,long? revision=null)
    {
        if(workload.SeatId==null)return workload;
        var seat=store.Get<SeatDefinition>("seat",workload.SeatId)
            ?? throw new InvalidOperationException("This seat is no longer available. Reload the profile and choose another seat.");
        if(revision.HasValue && revision!=seat.Revision)
            throw new InvalidOperationException("This seat changed. Reload the profile to review its hardware.");
        return seat.Assign(workload);
    }

    async Task ValidateSeatOverlap(Profile profile,StationDeviceInventory? devices=null)
    {
        var loads=profile.Workloads;
        if(!loads.Any(w=>w.SeatId!=null) || loads.Count(w=>StationDevicePolicy.ClaimsUsb(w) && w.Devices?.Usb is {Length:>0})<2)return;
        if(devices==null && inventory!=null)devices=await inventory();
        if(devices!=null && StationDevicePolicy.Plan(loads,devices).Any(a=>a.Problems.Contains(StationDevicePolicy.HubConflict)))
            throw new InvalidOperationException(StationDevicePolicy.HubConflict);
    }

    async Task ValidateLoad(Profile target,RuntimeObservation observed)
    {
        ProfilePolicy.Validate(target,observed);
        if(observed.ConsoleClients is {Length:>0} clients && target.Workloads.Any(w=>w.Recipe.UsesSeat))
        {
            ThinClients.CheckProfile(target.Workloads,clients);
            var current=store.Get<Profile>("active","current")?.Workloads??[];
            var devices=inventory==null?new StationDeviceInventory([],[],[]):await inventory();
            ThinClients.CheckHandoff([..current,..clients],[..target.Workloads,..clients],devices,protectClientsOnly:true);
        }
        else await ValidateSeatOverlap(target);
        await ValidateUsers(target);
    }

    public async Task<SeatDefinition> SaveSeat(string? id,long revision,string name,string gpu,string[] usb,string[] controllers)
    {
        await gate.WaitAsync();
        try
        {
            Idle();
            var previous=string.IsNullOrEmpty(id)?null:store.Get<SeatDefinition>("seat",id)
                ?? throw new InvalidOperationException("This seat no longer exists. Reload Seats.");
            if(revision!=(previous?.Revision??0))throw new InvalidOperationException("This seat changed. Reload Seats before saving.");
            name=name.Trim();
            if(name.Length is 0 or >80 || name.Any(char.IsControl))
                throw new InvalidOperationException("Use a seat name of 1–80 characters without control characters.");
            if(store.List<SeatDefinition>("seat").Any(s=>s.Id!=id && s.Name.Equals(name,StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("This seat name is already in use. Choose another name.");

            StationDevicePolicy.ValidateIds(usb,controllers);
            var seat=new SeatDefinition(previous?.Id??"seat-"+Guid.NewGuid().ToString("N"),name,revision+1,gpu,
                usb.Distinct().Order(StringComparer.Ordinal).ToArray(),controllers.Distinct().Order(StringComparer.Ordinal).ToArray());
            if(previous!=null && previous.Gpu==gpu && previous.Usb.SequenceEqual(seat.Usb) && previous.Controllers.SequenceEqual(seat.Controllers))
            {
                if(previous.Name==name)return previous;
                store.Put("seat",seat.Id,seat);
                return seat;
            }
            if(previous?.Gpu!=gpu && !(await runtime.Observe()).Gpus.Any(g=>g.Pci==gpu && g.Cards is {Length:>0}))
                throw new InvalidOperationException("Choose a display GPU on this machine.");
            var devices=inventory==null?new StationDeviceInventory([],[],[]):await inventory();
            // A saved, disconnected device stays reserved. New selections must
            // identify one assignable device, even when a form has gone stale.
            foreach(var key in seat.Usb.Except(previous?.Usb??[]))
                if(devices.Usb.Where(d=>d.Id==key).ToArray() is not [{RootHub:false}])
                    throw new InvalidOperationException("A USB device is missing or ambiguous. Check the connection and reload Seats.");
            foreach(var key in seat.Controllers.Except(previous?.Controllers??[]))
                if((devices.Controllers??[]).Where(d=>d.Id==key).ToArray() is not [{Problem:null}])
                    throw new InvalidOperationException("A controller is missing or ambiguous. Turn it on and reload Seats.");

            var revisions=new List<Profile>();
            foreach(var p in store.List<Profile>("profile").Where(p=>p.Workloads.Any(w=>w.SeatId==seat.Id)))
            {
                var updated=p with {Revision=p.Revision+1,Workloads=p.Workloads.Select(w=>w.SeatId==seat.Id?seat.Assign(w):w).ToArray()};
                try
                {
                    if(updated.Workloads.Count(w=>w.Gpus.Contains(gpu))>1)
                        throw new InvalidOperationException("Another workload already uses this GPU.");
                    StationDevicePolicy.Validate(updated.Workloads);
                    await ValidateSeatOverlap(updated,devices);
                }
                catch(InvalidOperationException e)
                {
                    throw new InvalidOperationException($"Conflict in profile “{p.Name}”. {e.Message}",e);
                }
                revisions.Add(updated);
            }
            store.SaveSeat(seat,revisions);
            return seat;
        }
        finally{gate.Release();}
    }

    public async Task DeleteSeat(string id,long revision)
    {
        await gate.WaitAsync();
        try
        {
            Idle();
            var seat=store.Get<SeatDefinition>("seat",id)??throw new InvalidOperationException("This seat no longer exists.");
            if(seat.Revision!=revision)throw new InvalidOperationException("This seat changed. Reload Seats before deleting.");
            if(store.List<Profile>("profile").Concat(store.List<Profile>("active")).Any(p=>p.Workloads.Any(w=>w.SeatId==id)))
                throw new InvalidOperationException("Remove this seat from saved profiles and unload it before deleting.");
            store.Remove("seat",id);
        }
        finally{gate.Release();}
    }
}
