using System.Net.Http.Json;
using System.Net;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Xur.Control;
using Xur.Control.Components;
using Xur.Domain;

static class UpdatesRender
{
    // Loopback only. Keep the real Razor shell, circuit, anti-forgery checks
    // and manager actions. No command or reboot reaches the actual host.
    public static async Task Run()
    {
        var root=Path.GetFullPath(".build/u-"+Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        Environment.SetEnvironmentVariable("XUR_RUN",root);
        Environment.SetEnvironmentVariable("XUR_STATE",root);
        Environment.SetEnvironmentVariable("XUR_MODE","Installed");
        Environment.SetEnvironmentVariable("TZ","America/Denver");
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>k.ListenUnixSocket(Path.Combine(root,"agent.sock")));
        await using var agent=builder.Build();
        const string image="ghcr.io/ublue-os/bazzite-nvidia-open:stable";
        const double now=1798697282;
        var current=new OsDeployment("44.20261026","sha256:"+new string('a',64),image,false);
        var next=new OsDeployment("45.20261228","sha256:"+new string('b',64),image,false);
        var baseline=new OsUpdateStatus(current,null,new("44.20261012.1","sha256:"+new string('c',64),image,false),next,
            false,true,false,new("example-stage","stage","Failed",now,"bootc failed. Review the OS update log."),
            "Image specification is unchanged.\nImporting image layers\nSetting xattrs: fsetxattr(security.selinux): Invalid argument",
            new("03:00",[6],15),null,1798970400,"America/Denver (-07:00)");
        var os=baseline;
        var application=new ApplicationUpdateStatus("github",new("current","26.12.018"),new("previous","26.12.013"),
            new("current","26.12.018"),new("example-app","Complete","Application updated",(long)now),false,false,"nightly");
        var app=application;
        var batch=new UpdateAllStatus(false,new("example-batch","Failed","Finished with errors.",
            [new("Operating system","Failed","The image could not be staged."),new("Xur","Complete","Updated.")],now-1200));
        var all=batch;
        var reject=false;
        var disconnected=false;
        var inventory=new Xur.Agent.ToolUpdateInventory(AppContext.BaseDirectory,(exe,args,timeout)=>Task.FromResult(
            new ProcessResult(0,exe switch {
                "podman"=>"[]", "rpm"=>"mesa-dri-drivers\t26.2.1\nplasma-workspace\t6.6.5\npodman\t5.8.0\n",
                "uname"=>"7.2.11-ogc4.1.fc44.x86_64","nvidia-smi"=>"615.78.08","tailscale"=>"1.96.0", _=>""})));
        agent.MapGet("/application-updates",()=>app);
        agent.MapGet("/updates/window",()=>new UpdateNotice(os.Window));
        agent.MapGet("/updates",()=>os);
        agent.MapGet("/update-all",()=>all);
        agent.MapGet("/updates/progress",IResult ()=>disconnected?Results.StatusCode(503):Results.Json(UpdateProgress.From(os,app,all)));
        agent.MapGet("/tool-updates",()=>inventory.Read());
        agent.MapPost("/updates",IResult (OsUpdateAction request)=>{
            if(reject){reject=false;return Results.Conflict(new{error="The schedule could not be saved."});}
            os=request.Action switch
            {
                "skip" when request.WindowId==os.Window?.Id=>os with {Window=null},
                "enable" or "disable"=>os with {Automatic=request.Action=="enable"},
                "schedule"=>os with {Schedule=request.Schedule},
                "rollback"=>os with {RollbackQueued=true},
                _=>os with {Busy=true,Operation=new("active",request.Action,"Running",now+60,""),Logs="Fetching image layers"}
            };
            return Results.Accepted();
        });
        agent.MapPost("/application-updates",(ApplicationUpdateRequest request)=>{
            app=app with {Busy=true,Operation=new("working","Running","Checking for a release",(long)now)};
            return Results.Accepted();
        });
        agent.MapPost("/update-all",()=>{all=all with { Busy=true,Operation=new("new","Running","Checking operating system",[],now) };return Results.Accepted();});
        agent.MapPost("/power/reboot",()=>Results.Conflict(new{error="Power is blocked during a deployment."}));
        var web=WebApplication.CreateBuilder(new WebApplicationOptions{ApplicationName=typeof(App).Assembly.GetName().Name});
        web.Logging.ClearProviders();
        web.WebHost.UseStaticWebAssets().ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
        var device=new Appliance();
        web.Services.AddSingleton(device);
        web.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        web.Services.AddRazorComponents().AddInteractiveServerComponents();
        web.Services.AddHttpContextAccessor();
        web.Services.AddSingleton<LiveFeed>();
        web.Services.AddSingleton<LiveSessions>();
        web.Services.AddScoped<LiveConnection>();
        web.Services.AddScoped<Microsoft.AspNetCore.Components.Server.Circuits.CircuitHandler>(sp=>sp.GetRequiredService<LiveConnection>());
        await using var host=web.Build();
        var feed=host.Services.GetRequiredService<LiveFeed>();
        feed.Add("updates",TimeSpan.FromMilliseconds(250),async token=>await device.Agent.GetFromJsonAsync<UpdateProgress>("/updates/progress",token));
        feed.Add("notice",TimeSpan.FromSeconds(1),token=>Task.FromResult<object?>(new UpdateNotice(os.Window)));
        host.Use(async(context,nextMiddleware)=>{
            if(context.Request.Path.StartsWithSegments("/api") && context.Request.Method=="POST" &&
                !await context.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(context))
            {context.Response.StatusCode=400;return;}
            await nextMiddleware();
        });
        host.UseAntiforgery();
        host.RefreshAfterChanges(feed);
        host.MapStaticAssets();
        host.MapUpdates(device);
        host.MapReboot(device.Agent,"fixture");
        host.MapPost("/fixture/{state}",(string state)=>{
            switch(state)
            {
                case "reset": os=baseline;all=batch;app=application;break;
                case "progress": os=os with {Logs="Fetching image layers\nDeploying image"};break;
                case "ready":
                    os=os with {Busy=false,Pending=next,Logs="Deployment staged for the next boot.",Operation=new("active","stage","Complete",now+120,"Reboot to finish")};
                    all=new(false,new("example-complete","Complete","Update checks finished.",
                        [new("Operating system","Complete","Staged for the next boot."),new("Xur","Complete","Up to date.")],now+120));
                    break;
                case "downloaded": os=baseline with {Pending=next with {DownloadOnly=true},Operation=null,Logs=""};break;
                case "local": os=baseline with {Layered=true,Current=next,Pending=next,Available=null,Operation=null,Logs=""};break;
                case "low-boot": os=os with {BootSpaceWarning="/boot has 104 MiB free. Allow 330 MiB for another boot image."};break;
                case "rebuilt": os=baseline with {Layered=true,Current=current with {Version=next.Version},Pending=next,Available=null,Operation=null,Logs=""};break;
                case "reject": reject=true;break;
                case "offline": disconnected=true;break;
                case "online": disconnected=false;break;
                case "missing": os=baseline with {Current=null,Available=null,ReleaseVersion="44.20261012.0",Problem="Cannot verify the running OS image."};break;
                case "layered": os=baseline with {Layered=true,Current=baseline.Previous,Operation=null,Logs=""};break;
                case "installed":
                    os=baseline with {Layered=true,Current=baseline.Previous,Available=null,Operation=null,Logs=""};
                    all=new(false,null);
                    break;
                case "notice": os=os with {Window=new("123",now,now+900,"45","Waiting")};break;
                case "available": app=application with {Available=new("next","26.12.019")};break;
                default:return Results.BadRequest();
            }
            return Results.Ok();
        });
        host.MapRazorComponents<App>().AddInteractiveServerRenderMode();
        try
        {
            await agent.StartAsync();
            await host.StartAsync();
            Console.WriteLine(host.Urls.Single());
            await host.WaitForShutdownAsync();
        }
        finally {await agent.StopAsync(); device.Agent.Dispose(); Directory.Delete(root,true);}
    }
}
