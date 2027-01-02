using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public record T3Connection(string Id,string WorkloadId,string Fingerprint,string ModelId,string Harness,string KeyId,string Name,bool Configured=false);
public record T3AvailableModel(string WorkloadId,string Name,string Engine,string State,string[] Profiles,string[] ModelIds,string? Error=null,Dictionary<string,int>? ContextLimits=null)
{
    internal Workload Definition {get;init;} = null!;
}

public sealed partial class T3Models
{
    readonly string path;
    readonly Func<CancellationToken,Task<ProfileState>> observe;
    readonly Func<CancellationToken,Task<BackendRoute[]>> routes;
    readonly HttpClient gateway;
    readonly ApiKeys keys;
    readonly Func<T3SetupRequest,Task<T3SetupState>> setup;
    readonly Func<T3ManagerEndpoint> resolveManager;
    readonly SemaphoreSlim gate=new(1);
    readonly object sync=new();
    T3Connection[] connections;
    static readonly JsonSerializerOptions json=new(JsonSerializerDefaults.Web);
    public T3Models(string directory,Func<CancellationToken,Task<ProfileState>> observe,Func<CancellationToken,Task<BackendRoute[]>> routes,HttpClient gateway,ApiKeys keys,
        Func<T3SetupRequest,Task<T3SetupState>> setup,Func<T3ManagerEndpoint> resolveManager,LinkRegistry? links=null,
        Func<T3OpenCodeSetup,Task<T3SetupState>>? setupGuest=null)
    {
        path=Path.Combine(directory,"t3-connections.json");this.observe=observe;this.routes=routes;this.gateway=gateway;this.keys=keys;this.setup=setup;this.resolveManager=resolveManager;
        connections=File.Exists(path)?JsonSerializer.Deserialize<T3Connection[]>(File.ReadAllText(path),json)??[]:[];
        t3 = new(OpenCodeId,"opencode","T3 · OpenCode Xur models",catalog=>setup(new("sync-models","opencode",Catalog:catalog)));
        guest = new(T3OsOpenCodeId,"t3os-opencode","t3os · OpenCode Xur models",
            setupGuest ?? (_=>throw new InvalidOperationException("t3os is unavailable.")));
        this.links=links;
        if(links!=null)links.LinksChanged+=Refresh;
    }
    public T3Connection[] Connections(){lock(sync)return connections.ToArray();}
    // Codex's tool probe can take minutes. Keep each harness's update
    // independent and merge under the file lock so neither rolls back the other.
    void Save(string harness,T3Connection[] updated)
    {
        lock(sync)
        {
            T3Connection[] value=[..connections.Where(c=>c.Harness!=harness),..updated];
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);var temp=path+".tmp";
            using(var file=new FileStream(temp,new FileStreamOptions{Mode=FileMode.Create,Access=FileAccess.Write,UnixCreateMode=(UnixFileMode)384}))
            {JsonSerializer.Serialize(file,value,json);file.Flush(true);}
            File.Move(temp,path,true);connections=value;
        }
    }
    static IEnumerable<Workload> Definitions(ProfileState state)=>(state.Active?.Workloads??[]).Concat(state.Profiles.SelectMany(p=>p.Workloads));
    public static bool IsTextModel(Workload w)=>ModelLaunchSettings.IsTextModel(w.Recipe);
    public static bool Ready(Workload w,ProfileState state,BackendRoute[] published)=>state.Runtime.Instances.Any(i=>i.Id==w.Id&&i.Fingerprint==w.Fingerprint&&i.State=="running"&&published.Any(r=>r.WorkloadId==w.Id&&r.Name==w.Route&&r.Endpoint==i.Endpoint));
    async Task<Dictionary<string,int>> Models(Workload w,BackendRoute route,CancellationToken stop=default)
    {
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        async Task<HttpResponseMessage> Get(string path)
        {
            using var request=new HttpRequestMessage(HttpMethod.Get,Uri.EscapeDataString(w.Route)+path);
            request.Headers.Add("X-Xur-Expected-Workload",w.Id);
            request.Headers.Add("X-Xur-Expected-Endpoint",route.Endpoint);
            return await gateway.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,timeout.Token);
        }
        using var response=await Get("/v1/models");
        response.EnsureSuccessStatusCode();await response.Content.LoadIntoBufferAsync(1024*1024,timeout.Token);
        using var document=JsonDocument.Parse(await response.Content.ReadAsStringAsync(timeout.Token));
        var result=new Dictionary<string,int>();
        var root=document.RootElement;
        var list=root.TryGetProperty("data",out var data)?data:root.GetProperty("models");
        foreach(var model in list.EnumerateArray().Take(128))
        {
            if(model.ValueKind!=JsonValueKind.Object ||
                (!model.TryGetProperty("id",out var identity)&&!model.TryGetProperty("model",out identity)) ||
                identity.ValueKind!=JsonValueKind.String)continue;
            var id=identity.GetString();if(string.IsNullOrWhiteSpace(id)||id.Length>512||id.Any(char.IsControl))continue;
            var context=0;
            foreach(var field in new[]{"max_model_len","context_length","n_ctx"})
                if(model.TryGetProperty(field,out var length)&&length.ValueKind==JsonValueKind.Number&&length.TryGetInt32(out var tokens)&&tokens>0){context=tokens;break;}
            result[id]=context is >=1024 and <=2097152?context:0;
        }
        if(w.Recipe.Engine=="llama.cpp"&&result.Count>0)
        {
            try
            {
                using var props=await Get("/props");
                props.EnsureSuccessStatusCode();
                await props.Content.LoadIntoBufferAsync(1024*1024,timeout.Token);
                using var info=JsonDocument.Parse(await props.Content.ReadAsStringAsync(timeout.Token));
                var context=info.RootElement.GetProperty("default_generation_settings").GetProperty("n_ctx").GetInt32();
                if(context is >=1024 and <=2097152)foreach(var id in result.Keys.ToArray())result[id]=context;
            }
            catch(Exception e)when(!stop.IsCancellationRequested && e is HttpRequestException or JsonException or KeyNotFoundException or InvalidOperationException or OperationCanceledException or FormatException){}
        }
        return result;
    }
    public async Task<T3AvailableModel[]> Available(CancellationToken stop=default)
    {
        var state=await observe(stop);var published=await routes(stop);
        async Task<T3AvailableModel> Describe(Workload w)
        {
            var ready=Ready(w,state,published);Dictionary<string,int> ids=[];string? error=null;
            if(ready)
            {
                try
                {
                    ids=await Models(w,published.Single(r=>r.Name==w.Route),stop);
                    if(ids.Count==0)throw new InvalidOperationException("No served models.");
                }
                catch(Exception e)when(!stop.IsCancellationRequested && (Unavailable(e)||e is KeyNotFoundException))
                {ready=false;error="Could not read the model list. Check the workload and retry.";}
            }
            return new(w.Id,w.Name,w.Recipe.Engine,ready?"Ready":state.Runtime.Instances.Any(i=>i.Id==w.Id)?"Starting or unavailable":"Profile not loaded",
                state.Profiles.Where(p=>p.Workloads.Any(x=>x.Id==w.Id&&x.Fingerprint==w.Fingerprint)).Select(p=>p.Name).ToArray(),ids.Keys.Order(StringComparer.Ordinal).ToArray(),error,ids){Definition=w};
        }
        return await Task.WhenAll(Definitions(state).Where(IsTextModel).GroupBy(w=>w.Id)
            .Select(group=>Describe(group.FirstOrDefault(w=>Ready(w,state,published))??group.First())));
    }
    public static string ValidateOrigin(string origin)
    {
        if(!Uri.TryCreate(origin,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo.Length>0||uri.AbsolutePath!="/"||uri.Query.Length>0||uri.Fragment.Length>0||uri.IsLoopback)
            throw new InvalidOperationException("Use Xur's HTTPS LAN or Tailscale address.");
        return uri.GetLeftPart(UriPartial.Authority);
    }
    public async Task<T3Connection> Connect(T3ModelConnectRequest request)
    {
        if(request.Harness!="codex"||!ProfilePolicy.EntityIdentifier(request.WorkloadId))throw new InvalidOperationException("Choose a local model for Codex.");
        await gate.WaitAsync();
        try
        {
            var state=await observe(default);var published=await routes(default);
            var w=Definitions(state).FirstOrDefault(w=>w.Id==request.WorkloadId&&IsTextModel(w)&&Ready(w,state,published))??throw new InvalidOperationException("Load this model's profile and wait for its endpoint to be ready.");
            var served=await Models(w,published.Single(r=>r.Name==w.Route));
            if(!served.TryGetValue(request.ModelId,out var reportedContext))throw new InvalidOperationException("Choose an exact model ID served by this workload.");
            var contextTokens=request.ContextTokens==0?reportedContext:request.ContextTokens;
            if(contextTokens is <1024 or >2097152||reportedContext>0&&contextTokens>reportedContext)throw new InvalidOperationException("Set a context limit between 1,024 tokens and the model's serving limit.");
            var id="xur_"+Canonical.Hash(new{w.Id,w.Fingerprint,request.ModelId,request.Harness})[..24];
            var manager=resolveManager();
            var model=new T3ModelSetup(id,w.Name,request.ModelId,manager.Origin+"/api/t3-code/inference/"+id+"/v1","",manager.Certificate,contextTokens);
            var existing=Connections().FirstOrDefault(c=>c.Id==id&&c.Configured&&keys.List().Any(k=>k.Id==c.KeyId&&k.RevokedAt==null&&(k.ExpiresAt==null||k.ExpiresAt>DateTimeOffset.UtcNow)));
            if(existing!=null&&(await setup(new("connection-status",request.Harness,Model:model))).State=="Configured")return existing;
            var key=keys.Create(new("T3 · "+w.Name[..Math.Min(w.Name.Length,60)],"coding",0));
            var connection=new T3Connection(id,w.Id,w.Fingerprint,request.ModelId,request.Harness,key.Key.Id,w.Name);
            var previous=Connections().Where(c=>c.Harness=="codex").ToArray();
            Save("codex",[..previous.Where(c=>c.Id!=id),connection]);
            try
            {
                var result=await setup(new("connect",request.Harness,Model:model with{ApiKey=key.Token}));
                if(result.State!="Succeeded")throw new InvalidOperationException(result.Message);
                connection=connection with{Configured=true};Save("codex",[..previous.Where(c=>c.Id!=id),connection]);
                foreach(var old in previous.Where(c=>c.Id==id))keys.Revoke(old.KeyId);
                return connection;
            }
            catch{keys.Revoke(key.Key.Id);Save("codex",previous);throw;}
        }
        finally{gate.Release();}
    }
    public async Task Forward(HttpContext context,string id,string path)
    {
        var connection=Connections().FirstOrDefault(c=>c.Id==id);
        if(connection==null||context.Items["apiKey"] is not ApiKeyInfo key||key.Id!=connection.KeyId)
        {context.Response.StatusCode=403;return;}
        if(id is OpenCodeId or T3OsOpenCodeId)
        {
            if(context.Request.Method=="GET"&&path=="models")
                await context.Response.WriteAsJsonAsync(new{data=Catalog.Select(m=>new{id=m.Id,@object="model",owned_by="xur"}),@object="list"});
            else if(context.Request.Method=="POST"&&path=="chat/completions")await Chat(context);
            else context.Response.StatusCode=404;
            return;
        }
        if(connection.Harness!="codex"||!(context.Request.Method=="GET"&&path=="models"||context.Request.Method=="POST"&&path=="responses"))
        {context.Response.StatusCode=404;return;}
        var state=await observe(context.RequestAborted);var published=await routes(context.RequestAborted);
        var workload=Definitions(state).FirstOrDefault(w=>w.Id==connection.WorkloadId&&w.Fingerprint==connection.Fingerprint&&Ready(w,state,published));
        if(workload==null)
        {context.Response.StatusCode=503;await context.Response.WriteAsJsonAsync(new{error=new{message="This Xur model is unavailable. Load a profile containing the original workload, then retry.",type="model_unavailable"}});return;}
        if(context.Request.Method=="GET")
        {
            await context.Response.WriteAsJsonAsync(new{data=new[]{new{id=connection.ModelId,@object="model",owned_by="xur"}},@object="list"});return;
        }
        // Keep an exact model binding even if the engine starts serving other aliases.
        using var body=new MemoryStream();var buffer=new byte[65536];int count;
        while((count=await context.Request.Body.ReadAsync(buffer,context.RequestAborted))>0)
        {
            if(body.Length+count>16*1024*1024){context.Response.StatusCode=413;return;}
            await body.WriteAsync(buffer.AsMemory(0,count),context.RequestAborted);
        }
        body.Position=0;
        try
        {
            using var parsed=await JsonDocument.ParseAsync(body,cancellationToken:context.RequestAborted);
            if(parsed.RootElement.GetProperty("model").GetString()!=connection.ModelId){context.Response.StatusCode=400;return;}
        }
        catch(Exception e)when(e is JsonException or KeyNotFoundException or InvalidOperationException){context.Response.StatusCode=400;return;}
        body.Position=0;context.Request.Body=body;context.Request.ContentLength=body.Length;
        var instance=state.Runtime.Instances.Single(i=>i.Id==workload.Id&&i.Fingerprint==workload.Fingerprint&&i.State=="running");
        context.Request.Headers["X-Xur-Expected-Workload"]=workload.Id;
        context.Request.Headers["X-Xur-Expected-Endpoint"]=instance.Endpoint;
        await StreamProxy.Forward(context,gateway,"http://localhost/"+Uri.EscapeDataString(workload.Route)+"/v1/"+path);
    }
    public static T3Models Map(WebApplication app,Appliance appliance,ProfileManager profiles,HttpClient gateway,HttpClient admin,ApiKeys keys,LiveFeed live,LinkRegistry links)
    {
        var setupClient=LocalClient.Create(Path.Combine(appliance.RunDirectory,"agent.sock"));setupClient.Timeout=TimeSpan.FromMinutes(5);
        app.Lifetime.ApplicationStopped.Register(setupClient.Dispose);
        var models=new T3Models(appliance.StateDirectory,profiles.State,async ct=>await admin.GetFromJsonAsync<BackendRoute[]>("/routes",ct)??[],gateway,keys,async request=>
        {
            using var response=await setupClient.PostAsJsonAsync("/t3-code/setup",request,app.Lifetime.ApplicationStopping);
            if(!response.IsSuccessStatusCode)throw new InvalidOperationException("T3 setup is unavailable. Finish any current setup, then retry.");
            return await response.Content.ReadFromJsonAsync<T3SetupState>()??throw new InvalidOperationException("Invalid T3 setup response.");
        },()=>T3ManagerEndpoint.Resolve(appliance),links,async catalog=>
        {
            using var response=await setupClient.PostAsJsonAsync("/t3os/models",catalog,app.Lifetime.ApplicationStopping);
            if(!response.IsSuccessStatusCode)throw new InvalidOperationException("Wait for t3os to be ready, then retry.");
            return await response.Content.ReadFromJsonAsync<T3SetupState>()??throw new InvalidOperationException("Invalid t3os setup response.");
        });
        async Task<IResult> Safe(Func<Task<object>> action)
        {
            if(appliance.Installer)return Results.Conflict();
            try{return Results.Json(await action());}
            catch(Exception e)when(e is InvalidOperationException or ArgumentException or HttpRequestException or IOException or OperationCanceledException or TimeoutException)
            {return Results.Conflict(new{error=e is InvalidOperationException or ArgumentException?e.Message:"Model connection unavailable. Check the workload and retry."});}
        }
        object Snapshot()=>new{models=models.available,connections=models.Connections().Where(c=>c.Harness=="codex"),
            openCode=models.Catalog,status=models.t3.Status};
        live.Add("t3-models",Timeout.InfiniteTimeSpan,_=>Task.FromResult<object?>(Snapshot()));
        models.changed=()=>live.Refresh("t3-models");
        app.MapGet("/api/t3-code/models",async (CancellationToken stop)=>
        {
            await models.Rescan(stop);
            return Results.Json(Snapshot());
        });
        // The manager chooses all model settings. The browser can only rescan or
        // explicitly replace a revoked guest credential.
        app.MapPost("/api/t3os/refresh",async (CancellationToken stop)=>
        {
            await models.Rescan(stop);
            return Results.Json(models.GuestModels);
        });
        app.MapPost("/api/t3os/reconnect",()=>Safe(async()=>await models.Reconnect(t3os:true)));
        app.MapPost("/api/t3-code/connect",(HttpContext context,T3ModelConnectRequest request)=>Safe(async()=>
        {
            // The browser origin checks the caller only. T3's credential-bearing
            // endpoint is always selected from this server's certified addresses.
            var origin=ValidateOrigin(request.Origin);
            if(!Uri.TryCreate("https://"+context.Request.Host,UriKind.Absolute,out var current)||new Uri(origin).Host!=current.Host||new Uri(origin).Port!=current.Port)
                throw new InvalidOperationException("Open Xur at its LAN or Tailscale HTTPS address before connecting a model.");
            if(request.Harness=="opencode")return await models.Reconnect();
            return await models.Connect(request);
        }));
        app.Map("/api/t3-code/inference/{id}/v1/{**path}",async(HttpContext context,string id,string? path)=>
        {
            if(appliance.Installer){context.Response.StatusCode=409;return;}
            await models.Forward(context,id,path??"");
        });
        return models;
    }
}
