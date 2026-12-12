using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static class ModelStorageEndpointTests
{
    public static async Task Run(string root,Action<bool,string> check)
    {
        var state=Directory.CreateDirectory(root+"/http-state").FullName;
        var source=Directory.CreateDirectory(root+"/http-source").FullName;
        var move=source+"/move & keep.gguf";var delete=source+"/delete + one.gguf";
        foreach(var path in new[]{move,delete})File.WriteAllText(path,"GGUFtest");
        var entries=new Dictionary<string,ModelFolder>();int count=0;
        ModelLibrary.Scan(source,"Attached storage",entries,[],[],ref count,DateTimeOffset.UtcNow.AddSeconds(5));
        File.WriteAllText(state+"/model-library.json",JsonSerializer.Serialize(new ModelScanStatus(null,false,entries.Values.ToArray(),[],[])));
        var storage=new DataStorage(state);
        var library=new ModelLibrary(state,storage,root+"/no-volumes");library.Load();
        var runtime=new WorkloadRuntime(state+"/workloads",new RecipeCatalog("catalog"),dataStorage:storage);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while(library.Status().Scanning)await Task.Delay(10,timeout.Token);
        static WebApplicationBuilder Builder()
        {
            var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
            return builder;
        }
        await using var agent=Builder().Build();
        agent.MapModelStorage(library,runtime,false,()=>{});
        await agent.StartAsync();
        using var api=new HttpClient{BaseAddress=new Uri(agent.Urls.Single())};
        var builder=Builder();
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddAntiforgery();
        await using var control=builder.Build();
        var feed=new LiveFeed(control.Services.GetRequiredService<ILogger<LiveFeed>>());
        feed.Add("models",TimeSpan.FromHours(1),_=>Task.FromResult<object?>(PagePolling.Models(library.Status())));
        control.RefreshAfterChanges(feed);
        control.MapGet("/token",(HttpContext ctx,IAntiforgery csrf)=>csrf.GetAndStoreTokens(ctx).RequestToken!);
        control.Use(async(ctx,next)=>{
            if(ctx.Request.Method=="POST"&&!await ctx.RequestServices.GetRequiredService<IAntiforgery>().IsRequestValidAsync(ctx))
            {ctx.Response.StatusCode=400;return;}
            await next();
        });
        control.MapModelStorage(api,api);
        await control.StartAsync();
        using var browser=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(control.Urls.Single())};
        Task<HttpResponseMessage> Post(string route,params KeyValuePair<string,string>[] fields)=>
            browser.PostAsync("/models/"+route,new FormUrlEncodedContent(fields),timeout.Token);
        using var denied=await Post("import/preview",new KeyValuePair<string,string>("path",move));
        check(denied.StatusCode==HttpStatusCode.BadRequest,"Model preview form requires the browser token");
        browser.DefaultRequestHeaders.Add("RequestVerificationToken",await browser.GetStringAsync("/token"));
        using var stale=await Post("delete/preview",new("path",delete),new("deletePath",move));
        check(stale.StatusCode==HttpStatusCode.Conflict&&(await stale.Content.ReadAsStringAsync()).Contains("location changed"),
            "Control forwards model preview errors from Agent");
        using var preview=await Post("delete/preview",new("path",delete),new("deletePath",delete));
        var removal=(await preview.Content.ReadFromJsonAsync<ModelDeleteReview>())!;
        using var removed=await Post("delete",new("path",delete),new("deletePath",delete),new("confirm","true"),new("reviewDigest",removal.Digest));
        check(removed.Headers.Location?.OriginalString=="/models?deleted=true"&&!File.Exists(delete)&&File.Exists(move),
            "Browser deletion confirmation reaches only the reviewed file through Control and Agent");
        using var import=await Post("import/preview",new KeyValuePair<string,string>("path",move));
        var plan=(await import.Content.ReadFromJsonAsync<ModelImportReview>())!;
        await using var updates=feed.Watch("models",timeout.Token).GetAsyncEnumerator();
        await updates.MoveNextAsync();
        var prior=updates.Current.Value;
        using var accepted=await Post("import",new("path",move),new("destination",plan.Destination),new("confirm","true"),new("reviewDigest",plan.Digest));
        check(await updates.MoveNextAsync()&&!updates.Current.Failed&&!Equals(prior,updates.Current.Value),
            "Accepting a model import refreshes live viewers before the next scheduled read");
        while(runtime.StorageMoveBusy)await Task.Delay(10,timeout.Token);
        check(accepted.Headers.Location?.OriginalString=="/models"&&!File.Exists(move)&&File.ReadAllText(plan.Destination)=="GGUFtest",
            "Browser import confirmation preserves the reviewed destination through Control and Agent");
        await agent.StopAsync();
        using var offline=await Post("import/preview",new KeyValuePair<string,string>("path",move));
        check(offline.StatusCode==HttpStatusCode.ServiceUnavailable&&offline.Content.Headers.ContentType?.MediaType=="application/json",
            "An unavailable Agent returns a retryable JSON preview error");
        await control.StopAsync();
    }
}
