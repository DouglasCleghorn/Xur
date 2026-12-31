using System.Text.Json;
using System.Text.Json.Nodes;
using Xur.Domain;
using Xur.Util;
namespace Xur.Agent;

public sealed class OsUpdates
{
    const string Program = "/var/lib/xur/app/current/host/xurutil";
    readonly OsUpdate core=OsUpdate.Installed();
    readonly Func<string,JsonObject?,CancellationToken,Task<JsonObject?>> execute;
    readonly Func<string,IEnumerable<string>,int,CancellationToken,Task<ProcessResult>> run;

    public OsUpdates(Func<string,JsonObject?,CancellationToken,Task<JsonObject?>>? execute=null,
        Func<string,IEnumerable<string>,int,CancellationToken,Task<ProcessResult>>? run=null)
    {
        this.execute=execute ?? ((action,request,token)=>core.Execute(action,token,request:request));
        this.run=run ?? Processes.Run;
    }

    public static bool Allowed(string action)=>action is "check" or "stage" or "rollback" or "enable" or "disable" or "schedule" or "skip";

    public async Task Initialize(CancellationToken token)
    {
        if(File.Exists(Program))await execute("initialize",null,token);
    }

    // Always test the live lease, even if status collection is unavailable.
    public Task<bool> PowerBlocked()=>Task.FromResult(core.PowerBlocked());

    public async Task<OsUpdateStatus> Status(CancellationToken token=default)
    {
        var result=await execute("status",null,token);
        var status=result?.Deserialize<OsUpdateStatus>(JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Invalid OS update status.");
        var unit=await run("systemctl",["is-active","xur-os-manual.service"],10,token);
        return status with {Busy=status.Busy || unit.Output.Trim() is "active" or "activating"};
    }

    public Task Start(string action)=>Start(new OsUpdateAction(action));
    public async Task Start(OsUpdateAction request)
    {
        try { await Apply(request); }
        catch(UserError e){throw new InvalidOperationException(e.Message,e);}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or OperationCanceledException or JsonException or System.ComponentModel.Win32Exception)
        {throw new InvalidOperationException("Could not complete the OS update request. Check the system logs and retry.",e);}
    }

    async Task Apply(OsUpdateAction request)
    {
        var action=request.Action;
        if(!Allowed(action))throw new InvalidOperationException("Unknown OS update action.");
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token=deadline.Token;
        if(action is "schedule" or "skip" or "enable" or "disable")
        {
            var payload=new JsonObject();
            if(action=="schedule")
            {
                var schedule=request.Schedule ?? throw new InvalidOperationException("Choose a valid schedule.");
                payload["schedule"]=UpdateSchedule.Validate(schedule.Time,schedule.Days,schedule.WarningMinutes);
            }
            if(action=="skip")
            {
                if(request.WindowId is not {Length:>0 and <=20} || !request.WindowId.All(char.IsAsciiDigit))
                    throw new InvalidOperationException("Refresh status and select the current update window.");
                payload["windowId"]=request.WindowId;
            }
            await execute(action,payload,token);
            return;
        }
        if((await run("systemctl",["is-active","xur-update-all.service"],5,token)).Output.Trim() is "active" or "activating")
            throw new InvalidOperationException("Wait for Update All to finish.");
        // A cached display snapshot can never authorize a deployment.
        var status=await Status(token);
        if(status.Busy)throw new InvalidOperationException("An OS update operation is already running.");
        if(status.Problem!=null || status.Current==null)
            throw new InvalidOperationException(status.Problem ?? "Cannot verify the running OS image.");
        if(status.Pending?.DownloadOnly==true)throw new InvalidOperationException("The image was only downloaded. Check the deployment status.");
        if(status.Pending!=null || status.RollbackQueued)
            throw new InvalidOperationException("An OS deployment is already queued. Reboot to finish.");
        if(action=="rollback" && status.Previous==null)throw new InvalidOperationException("No previous deployment is available.");
        var result=await run("systemd-run",["--unit=xur-os-manual","--collect","--no-block","--property=Type=oneshot",
            "--property=TimeoutStartSec=2h",Program,"os-update",action],15,token);
        if(result.ExitCode!=0)throw new InvalidOperationException("Could not start the OS update operation.");
    }
}
