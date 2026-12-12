using System.Text.Json;
using Xur.Util;
using Xur.Domain;
namespace Xur.Agent;
public sealed class ApplicationUpdates
{
    readonly SemaphoreSlim gate=new(1,1);
    static SignedUpdater Updater()=>new(UpdatePaths.Installed,new Runtime(),new DurableFiles(),new Downloads());

    public async Task<ApplicationUpdateStatus> Status(CancellationToken token)=>
        (await Updater().Status(token)).Deserialize<ApplicationUpdateStatus>(JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Application update status is unavailable.");

    static async Task Configure(string action,string[] arguments,string failure)
    {
        using var deadline=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try{await Updater().Execute(action,arguments,deadline.Token);}
        catch(Exception e) when(e is UserError or IOException or UnauthorizedAccessException or JsonException or OperationCanceledException or System.ComponentModel.Win32Exception)
        {throw new InvalidOperationException(failure,e);}
    }

    public async Task Act(ApplicationUpdateRequest request)
    {
        await gate.WaitAsync();try
        {
            if(await UpdateAll.Running())throw new InvalidOperationException("Wait for Update All to finish.");
            if(request.Action is not ("configure" or "development" or "channel" or "check" or "update" or "rollback"))throw new InvalidOperationException("Unknown application update action.");
            var state=await Processes.Run("systemctl",["is-active","--quiet","xur-app-update.service"],5);
            if(state.ExitCode==0)throw new InvalidOperationException("An application update is already running.");
            if(request.Action=="channel") {
                if(request.Channel is not ("nightly" or "stable" or "local"))throw new InvalidOperationException("Choose nightly, stable or local build testing.");
                if(request.Channel=="local" && (string.IsNullOrWhiteSpace(request.Server) || request.Server.Length>2048 || string.IsNullOrWhiteSpace(request.PublicKey) || request.PublicKey.Length>4096 || request.PublicKey.Contains("PRIVATE KEY",StringComparison.Ordinal)))
                    throw new InvalidOperationException("Enter a local server and its Ed25519 public key in PEM format. Never enter a private key.");
                await Configure("channel",request.Channel=="local"?["local",request.Server!,request.PublicKey!]:[request.Channel],
                    "Could not save the update channel. For local testing, enter a valid server address and an Ed25519 public key in PEM format.");
                return;
            }
            if(request.Action=="development")
            {
                await Configure("development",[request.Development?"true":"false"],"Could not save local build testing setting.");
                return;
            }
            if(request.Action=="configure")
            {
                if(string.IsNullOrWhiteSpace(request.Server) || request.Server.Length>2048)throw new InvalidOperationException("Enter the update server IP or domain.");
                await Configure("configure",[request.Server],"Enable local build testing in Settings, then enter a valid server address.");
                return;
            }
            var osUpdate=await Processes.Run("systemctl",["is-active","--quiet","xur-os-manual.service"],5);
            if(osUpdate.ExitCode==0)throw new InvalidOperationException("Wait for the OS update to finish.");
            var result=await Processes.Run("systemd-run",["--unit=xur-app-update","--collect","--no-block","--property=Type=oneshot","--property=TimeoutStartSec=1h","--property=OnFailure=xur-app-recovery.service",Path.GetFullPath(Path.Combine(Directory.ResolveLinkTarget("/var/lib/xur/app/current",true)!.FullName,"host/xurutil")),"app-update",request.Action],15);
            if(result.ExitCode!=0)throw new InvalidOperationException("Could not start the application update.");
        }finally{gate.Release();}
    }
}
