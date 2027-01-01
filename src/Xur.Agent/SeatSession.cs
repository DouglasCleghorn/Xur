using System.Text.Json;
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
        if(HostAccount.Find(user) is {} previous)RequireAvailable(previous);
        return await new StationAccounts().Prepare(w);
    }

    internal static void RequireAvailable(HostAccount account,string proc="/proc")
    {
        // Device policy applies to the entire user slice, including existing
        // SSH sessions and user services still exiting after sign-out.
        if(account.SessionProcesses(proc).Count>0)
            throw new InvalidOperationException("The selected user's login or desktop services are still running. Sign out or wait for them to stop, then resume.");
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

    internal static async Task StopLogin(HostAccount account,string seat,
        Func<string,string[],int,Task<ProcessResult>>? runner=null,string proc="/proc")
    {
        Task<ProcessResult> Login(params string[] args)=>runner!=null?runner("loginctl",args,10):Processes.Run("loginctl",args,10);
        var result=await Login("list-sessions","--json=short");
        if(result.ExitCode!=0)throw new InvalidOperationException("Could not verify the display login. Check systemd-logind and retry.");
        using var sessions=JsonDocument.Parse(result.StandardOutput);
        foreach(var session in sessions.RootElement.EnumerateArray())
        {
            if(session.GetProperty("uid").GetUInt32()!=account.Uid || session.GetProperty("seat").GetString()!=seat)continue;
            var id=session.GetProperty("session").GetString();
            if(string.IsNullOrEmpty(id)||!id.All(char.IsAsciiLetterOrDigit))throw new InvalidOperationException("Invalid display login ID.");
            // The session may already have exited after stopping its unit.
            // Never signal every process with this UID, even as a fallback.
            await Login("terminate-session",id);
        }
        for(var n=0;n<30;n++)
        {
            if(account.SessionProcesses(proc).Count==0)return;
            if(n<29)await Task.Delay(500);
        }
        throw new InvalidOperationException("Display session processes have not stopped. Check for another login and retry.");
    }

    public static async Task<bool> Release(Workload w)
    {
        // A saved workload can be pending because the user was already signed
        // in. Only a registered seat owns a session and user-slice settings.
        var identity=StationSeats.RegisteredAccount(w);
        if(identity is {} account)
        {
            StationAccounts.ValidateForStop(w);
            await StopLogin(account,StationSeats.Seat(w.Id));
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
        return identity!=null;
    }
}
