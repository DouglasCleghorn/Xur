using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using System.Text.Json.Nodes;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xur.Control;
using Xur.Domain;

static class UpdateScheduleTests
{
    public static async Task Run(Action<bool,string> check)
    {
        await Cache(check);
        var application=JsonSerializer.Deserialize<ApplicationUpdateStatus>("""
            {"server":"private server","current":{"id":"current","version":"1"},"busy":false,"publicKey":"private key",
             "available":{"id":"next","version":"2","sequence":42,"sha256":"private checksum","bytes":12345}}
            """,JsonSerializerOptions.Web)!;
        var os=new OsUpdateStatus(null,null,null,null,false,true,true,null,"private operation log");
        var progress=UpdateProgress.From(os,application,null);
        check(progress is {Current:"current",OsBusy:true} && !JsonSerializer.Serialize(progress).Contains("private"),
            "Update progress excludes logs, keys, release metadata and repository settings");
        check(progress!=UpdateProgress.From(os with {Logs="next line"},application,null) &&
            progress!=UpdateProgress.From(os with {Schedule=new("03:00",[6])},application,null) &&
            progress!=UpdateProgress.From(os,application with {Available=null},null),
            "Log, schedule and release changes reach live views even if operation IDs stay the same");
        var calls=new List<(string Action,JsonObject? Request)>();
        var updater=new Xur.Agent.OsUpdates((action,request,_)=>{calls.Add((action,request));return Task.FromResult<JsonObject?>(null);},
            (_,_,_,_)=>throw new Exception("A settings request spawned a process"));
        await updater.Start(new OsUpdateAction("schedule",new("22:30",[0,4],30)));
        var request=calls.Single().Request!.Deserialize<OsUpdateAction>(JsonSerializerOptions.Web);
        check(calls[0].Action=="schedule" && request is {Schedule.Time:"22:30",Schedule.WarningMinutes:30} && request.Schedule.Days.SequenceEqual([0,4]),"Agent passes validated schedule fields to the shared updater in process");
        await updater.Start(new OsUpdateAction("skip",WindowId:"123"));
        check(calls.Last().Action=="skip" && calls.Count==2 && calls.Last().Request!["windowId"]!.GetValue<string>()=="123","Agent handles skips synchronously without waiting on update jobs");
        foreach(var invalid in new[]{new OsUpdateAction("schedule",new("25:00",[0])),new("schedule",new("03:00",[])),new("schedule",new("03:00",[7])),new("schedule",new("03:00",[0],0)),new("skip",WindowId:"123;reboot")})
        {
            var rejected=false;try{await updater.Start(invalid);}catch(InvalidOperationException){rejected=true;}
            check(rejected && calls.Count==2,"Invalid update schedules and skip identities never reach the updater");
        }

        var directory=Path.GetFullPath(Path.Combine(".build","update-api-"+Guid.NewGuid().ToString("N")[..8]));Directory.CreateDirectory(directory);
        var previous=Environment.GetEnvironmentVariable("XUR_RUN");var mode=Environment.GetEnvironmentVariable("XUR_MODE");
        Environment.SetEnvironmentVariable("XUR_RUN",directory);Environment.SetEnvironmentVariable("XUR_MODE","Installed");
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>k.ListenUnixSocket(directory+"/agent.sock"));
        await using var agent=builder.Build();OsUpdateAction? received=null;bool fail=false;
        UpdateNotice notice=new(null);
        int fullReads=0;
        agent.MapGet("/updates/window",()=>notice);
        agent.MapGet("/updates/progress",IResult ()=>fail?Results.StatusCode(503):Results.Json(progress));
        agent.MapGet("/application-updates",()=>Results.Json(application));
        agent.MapGet("/updates",()=>{fullReads++;return Results.Problem();});
        agent.MapPost("/updates",IResult(OsUpdateAction value)=>{received=value;return fail?Results.Conflict(new{error="This window has ended"}):Results.Accepted();});
        var controlBuilder=WebApplication.CreateBuilder();controlBuilder.Logging.ClearProviders();controlBuilder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
        var device=new Appliance();using var applianceAgent=device.Agent;
        controlBuilder.Services.AddSingleton(device);controlBuilder.Services.AddRazorComponents();
        controlBuilder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        await using var control=controlBuilder.Build();control.UseAntiforgery();
        control.MapUpdates(device);
        try
        {
            await agent.StartAsync();await control.StartAsync();using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(control.Urls.Single())};
            check(await client.GetFromJsonAsync<UpdateProgress>("/api/page-state/updates")==progress,
                "Page refreshes receive compact update progress");
            var available=(await client.GetFromJsonAsync<JsonObject>("/api/application-updates"))!["available"]!;
            check(available["sequence"]?.GetValue<long>()==42 && available["sha256"]?.GetValue<string>()=="private checksum" &&
                available["bytes"]?.GetValue<long>()==12345,"Cached application status preserves signed release metadata for API clients");
            check((await client.GetAsync("/updates/notice")).StatusCode==HttpStatusCode.NoContent,"Unchanged empty notices need no HTML");
            notice=new(new("123",1800000000,1800000000,"45 <test>","Waiting"));
            var fragment=await client.GetStringAsync("/updates/notice");
            check(fragment.Contains("45 &lt;test&gt;") && fragment.Contains("value=\"123\"") && fragment.Contains("Skip this window") &&
                !fragment.Contains("<script") && !fragment.Contains("<html"),"Changed notices use the same escaped static Razor component without a page or script");
            check((await client.GetAsync("/updates/notice?shown=123")).StatusCode==HttpStatusCode.NoContent,"Displayed windows use empty refreshes");
            notice=new(null);
            check((await client.GetStringAsync("/updates/notice?shown=123")).Contains("hidden") && fullReads==0,"Removing a notice never reads deployment logs");
            using var api=await client.PostAsJsonAsync("/api/updates",new OsUpdateAction("schedule",new("22:30",[0,4],30)));
            check(api.StatusCode==HttpStatusCode.Accepted && received is {Schedule.Time:"22:30",Schedule.WarningMinutes:30},"Authenticated update API preserves the full typed schedule request");
            var form=new[]{new KeyValuePair<string,string>("action","schedule"),new("time","21:00"),new("days","1"),new("days","5"),new("warningMinutes","45")};
            using var saved=await client.PostAsync("/updates/action",new FormUrlEncodedContent(form));
            check(saved.StatusCode==HttpStatusCode.Redirect && received is {Schedule.Time:"21:00",Schedule.WarningMinutes:45} && received.Schedule.Days.SequenceEqual([1,5]),"Browser schedule form preserves multiple selected days and returns to Updates");
            using var skipped=await client.PostAsJsonAsync("/local/updates/skip",new OsUpdateAction("stage",WindowId:"123"));
            check(skipped.StatusCode==HttpStatusCode.Accepted && received is {Action:"skip",WindowId:"123"},"Private console skip route preserves the window ID and fixes the action to its route");
            fail=true;using var stale=await client.PostAsJsonAsync("/api/updates",new OsUpdateAction("skip",WindowId:"123"));
            check((await client.GetAsync("/api/page-state/updates")).StatusCode==HttpStatusCode.ServiceUnavailable,
                "Unavailable Agent progress returns a retryable response");
            check(stale.StatusCode==HttpStatusCode.Conflict && (await stale.Content.ReadAsStringAsync()).Contains("window has ended"),"Stale skip requests preserve the host's conflict response");
            var count=received;
            using var bad=await client.PostAsync("/updates/action",new FormUrlEncodedContent([new("action","schedule"),new("days","Monday"),new("warningMinutes","15")]));
            check(bad.StatusCode==HttpStatusCode.BadRequest && received==count,"Malformed schedule form values are rejected before forwarding");
        }
        finally{await control.StopAsync();await agent.StopAsync();Environment.SetEnvironmentVariable("XUR_RUN",previous);Environment.SetEnvironmentVariable("XUR_MODE",mode);Directory.Delete(directory,true);}
    }

    static async Task Cache(Action<bool,string> check)
    {
        using var log=new ApplicationLog("fixture",TextWriter.Null);
        var started=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int reads=0;
        using var cache=new Xur.Agent.UpdateStatusCache<string>("fixture",async token=>{
            var count=Interlocked.Increment(ref reads);
            if(count==1){started.SetResult();await release.Task.WaitAsync(token);}
            if(count==3)throw new IOException("offline");
            return count.ToString();
        },_=>false,log);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await cache.StartAsync(timeout.Token);
        try
        {
            await started.Task.WaitAsync(timeout.Token);
            var readers=Enumerable.Range(0,64).Select(_=>cache.Read(timeout.Token)).ToArray();
            check(reads==1 && cache.Current==null && readers.All(r=>!r.IsCompleted),"Cold update reads share one background observation");
            cache.Invalidate();release.SetResult();
            var snapshots=await Task.WhenAll(readers);
            check(snapshots.All(s=>s=="2") && cache.Current=="2" && reads==2,"A setting changed mid-probe prevents obsolete results reaching any reader");
            for(var i=0;i<100;i++)await cache.Read(timeout.Token);
            check(reads==2,"Warm status requests launch no more processes");
            cache.Invalidate();
            bool failed=false;
            try{await cache.Read(timeout.Token);}catch(InvalidOperationException){failed=true;}
            check(failed && cache.Current==null && log.Read().Contains("offline"),"Failed probes surface an outage without reporting stale status");
            cache.Invalidate();
            check(await cache.Read(timeout.Token)=="4","Refresh recovers after a failed probe");
        }
        finally{await cache.StopAsync(timeout.Token);}
    }
}
