using Xur.Domain;

namespace Xur.Agent;

public sealed partial class WorkloadRuntime
{
    // A local exit leaves the profile selected. Restore it on the next boot,
    // without reopening a deliberately closed client on an agent restart.
    static string BootId() => File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim();
    internal static string SeatMarker(Workload w,string boot,string invocation) =>
        w.Recipe.IsStreamingClient ? w.Fingerprint+"\n"+boot+"\n"+invocation : w.Fingerprint;
    internal static bool ShouldRestore(Workload w,string marker,string boot) =>
        w.Recipe.IsStreamingClient ? marker.Split('\n') is [var fingerprint,{Length:>0} previous,{Length:>0}]
            && fingerprint==w.Fingerprint && previous!=boot : marker==w.Fingerprint;
    // Preserve the systemd invocation after --collect removes the unit. A
    // pending profile change still has to match that exact client instance.
    internal static RuntimeInstance? ClosedClient(Workload w,string marker,string boot) =>
        marker.Split('\n') is [var fingerprint,var previous,{Length:>0} invocation] && fingerprint==w.Fingerprint && previous==boot
            ? new(w.Id,fingerprint,invocation,0,boot,"","exited",w.Gpus) : null;
    async Task<string> ReadSeatMarker(Workload w)
    {
        try{return await File.ReadAllTextAsync(Path.Combine(directory,w.Id+".station-active"));}
        catch(FileNotFoundException){return "";}
    }

    // Installation and pairing can take minutes. An initializing seat has
    // no client unit yet and must not delay exit handling on another GPU.
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,byte> openingClients=new();

    async Task<RuntimeInstance> StartSeat(Workload w,GpuDevice gpu,RuntimeInstance? instance)
    {
        var client=w.Recipe.IsStreamingClient;
        RuntimeInstance started;
        if(client && instance?.State=="running")
        {
            if(instance.Fingerprint!=w.Fingerprint)throw new InvalidOperationException("Unload the previous streaming client session first.");
            started=instance;
        }
        else
        {
            if(client)
            {
                StreamingClientRuntime.DisplayCard(gpu);
                openingClients[w.Id]=0;
            }
            try
            {
                if(instance?.State!="running")
                {
                    if(consoles!=null)await consoles.Release(gpu.Pci);
                    if(client && StationSeats.Registered(w.Id))await clients.Stop(w);
                    await GpuInventory.VerifyReleased([gpu]);
                }
                started=client?await clients.Start(w,gpu):await station.Start(w,gpu);
            }
            finally
            {
                if(client)openingClients.TryRemove(w.Id,out _);
                if(consoles!=null)await consoles.FinishHandoff(gpu.Pci);
            }
        }
        var marker=Path.Combine(directory,w.Id+".station-active");
        using(var f=new FileStream(marker+".tmp",FileMode.Create,FileAccess.Write))
        {
            f.Write(System.Text.Encoding.UTF8.GetBytes(SeatMarker(w,started.BootId,started.InstanceId)));
            f.Flush(true);
        }
        File.Move(marker+".tmp",marker,true);
        if(client)File.Delete(Path.Combine(directory,w.Id+".error.log"));
        return started;
    }

    async Task ReleaseSeat(Workload w)
    {
        var pci=w.Gpus.Single();
        try
        {
            if(consoles!=null)await consoles.Release(pci);
            if(w.Recipe.IsStreamingClient)await clients.Stop(w);
            else await station.Stop(w);
            if(ThinClients.Reserved(w.Id))await WakeAfterClient();
            await GpuInventory.VerifyReleased((await GpuInventory.Observe()).Where(g=>g.Pci==pci).ToArray());
        }
        finally
        {
            if(consoles!=null)await consoles.FinishHandoff(pci);
        }
    }

    public Task WatchClients(CancellationToken stop) =>
        Task.WhenAll(WatchClosedClients(stop), WatchMoonlightExit(stop));

    async Task WatchClosedClients(CancellationToken stop)
    {
        using var timer=new PeriodicTimer(TimeSpan.FromSeconds(2));
        while(!stop.IsCancellationRequested)
        {
            try
            {
                if(!await timer.WaitForNextTickAsync(stop))break;
                await Task.WhenAll((await StationSeats.Clients(stop)).Select(ReleaseClosedClient));
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested){break;}
            catch(Exception e){Console.Error.WriteLine("Streaming client cleanup failed: "+Redaction.Logs(e.Message));}
        }
    }

    async Task ReleaseClosedClient(Workload w)
    {
        if(openingClients.ContainsKey(w.Id) || !await clients.Closed(w))return;
        await ReleaseClient(w, () => clients.Closed(w));
    }

    async Task ReleaseClient(Workload w, Func<Task<bool>> canRelease)
    {
        // A pairing, first install or profile switch may still hold the seat.
        // Always recheck the live definition and client unit after the lock.
        await using var operation=await Stops.Enter();
        await using var allocation=await Stops.Resources(["workload:"+w.Id,"user:"+StationAccounts.Username(w),"gpu:"+w.Gpus.Single()]);
        if(openingClients.ContainsKey(w.Id) || !StationSeats.Registered(w.Id) ||
            !Definitions().Any(d=>d.Id==w.Id && d.Fingerprint==w.Fingerprint) || !await canRelease())return;
        try{await ReleaseSeat(w);}
        finally{display.Invalidate();}
    }
}
