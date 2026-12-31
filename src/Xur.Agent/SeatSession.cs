using Xur.Domain;
namespace Xur.Agent;

// Common logind, GPU and peripheral ownership for local display workloads.
// Each workload supplies its own session process and readiness check.
internal static class SeatSession
{
    public static async Task<RuntimeInstance?> Inspect(Workload w,string unit,Func<string,string[],int,Task<ProcessResult>>? runner=null)
    {
        var fields=await SystemServices.Inspect(unit,false,runner);
        if(fields==null)throw new IOException("Could not inspect the display session.");
        if(fields.GetValueOrDefault("LoadState")=="not-found")return null;
        int.TryParse(fields.GetValueOrDefault("MainPID"),out var pid);
        var invocation=fields.GetValueOrDefault("InvocationID","");if(invocation.Length==0)return null;
        return new(w.Id,StationSeats.Registered(w.Id)?w.Fingerprint:"legacy-seat:"+w.Fingerprint,invocation,pid,File.ReadAllText("/proc/sys/kernel/random/boot_id").Trim(),"",fields.GetValueOrDefault("ActiveState")=="active"?"running":"exited",w.Gpus);
    }

    public static async Task<StationAccount> PrepareAccount(Workload w)
    {
        foreach(var manager in new[]{"plasmalogin.service","sddm.service","gdm.service"})
            if(await SystemServices.Active(manager))throw new InvalidOperationException("Another display manager already owns the local seat.");
        var user=StationAccounts.Username(w);
        if(HostAccount.Find(user) is {} previous && previous.Processes().Count>0)throw new InvalidOperationException("The selected user already has an active session. Sign out before loading this display.");
        return await new StationAccounts().Prepare(w);
    }

    public static async Task Acquire(Workload w,GpuDevice gpu,StationAccount account)
    {
        if(HostAccount.Require(account.Username).Uid!=account.Uid)throw new InvalidOperationException("Display user identity changed.");
        new StationNetworkPolicy().Apply(w.Id,account.Username);
        await new StationDeviceAccess().GrantAccess(w.Id,account.Uid,gpu);
        await StationSeats.Register(w,gpu,account.Uid);
        var allocation=StationSeats.Status().Single(a=>a.WorkloadId==w.Id);
        if(allocation.Problems.Any(p=>!p.Contains("disconnected")))throw new InvalidOperationException(string.Join(" ",allocation.Problems));
    }

    public static async Task Release(Workload w)
    {
        // Do not touch a user if client setup failed before registering a
        // seat (for example, a conflicting local account or a missing display).
        var ownsSession=!w.Recipe.IsStreamingClient || StationSeats.Registered(w.Id);
        var user=StationAccounts.Username(w);
        var identity=ownsSession?HostAccount.Find(user):null;
        if(identity is {} account)
        {
            StationAccounts.ValidateForStop(w);
            await Processes.Run("loginctl",["terminate-user",user],30);
            await Processes.Run("pkill",["-KILL","-u",user],10);
            for(var n=0;n<30;n++)
            {
                if(account.Processes().Count==0)break;
                if(n==29)throw new InvalidOperationException("Display session processes have not stopped.");
                await Task.Delay(500);
            }
        }
        new StationNetworkPolicy().Remove(w.Id);
        await StationSeats.Remove(w.Id);
        if(identity is {} stopped)
        {
            var uid=stopped.Uid;
            FileCleanup.DeleteIfPresent("/run/systemd/system/user-"+uid+".slice.d/50-xur.conf");
            // set-property also writes to a higher priority runtime directory.
            foreach(var property in new[]{"DeviceAllow","DevicePolicy"})
                FileCleanup.DeleteIfPresent("/run/systemd/system.control/user-"+uid+".slice.d/50-"+property+".conf");
            await Processes.Run("systemctl",["daemon-reload"],10);
        }
        await new StationDeviceAccess().Revoke(w.Id);
    }
}
