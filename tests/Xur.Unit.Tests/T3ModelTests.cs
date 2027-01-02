using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Http;
using Xur.Control;
using Xur.Domain;

static class T3ModelTests
{
    internal sealed class Engine:HttpMessageHandler
    {
        public string? ModelsJson,PropsJson;
        public bool ForwardedCredentials;public int Posts;public string? ExpectedWorkload,ExpectedEndpoint,Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            if(request.RequestUri!.AbsolutePath.EndsWith("/props"))return new(PropsJson==null?HttpStatusCode.NotFound:HttpStatusCode.OK){Content=new StringContent(PropsJson??"{}")};
            if(request.Method==HttpMethod.Get&&ModelsJson!=null)return new(HttpStatusCode.OK){Content=new StringContent(ModelsJson)};
            if(request.Method==HttpMethod.Get)return new(HttpStatusCode.OK){Content=JsonContent.Create(new{data=new[]{new{id="deepseek-1017",max_model_len=32768}}})};
            ForwardedCredentials=request.Headers.Contains("Authorization")||request.Headers.Contains(LinkTransport.LinkHeader)||request.Headers.Contains("Cookie");
            Posts++;ExpectedWorkload=request.Headers.GetValues("X-Xur-Expected-Workload").Single();ExpectedEndpoint=request.Headers.GetValues("X-Xur-Expected-Endpoint").Single();Body=await request.Content!.ReadAsStringAsync(token);
            return new(HttpStatusCode.OK){Content=new StringContent("data: {\"choices\":[]}\n\ndata: [DONE]\n\n",Encoding.UTF8,"text/event-stream")};
        }
    }
    public static async Task Run(Action<bool,string> check)
    {
        var directory=Path.GetFullPath(".build/evidence/t3-models-"+Guid.NewGuid().ToString("N"));
        var recipe=new Recipe("model","DeepSeek","image",[],8080,"/health","CPU",0,0,"",Engine:"vLLM");
        var workload=new Workload("12","DeepSeek 1017",recipe,[],"chat");
        var instance=new RuntimeInstance(workload.Id,workload.Fingerprint,"container",1,"boot","http://127.0.0.1:19000","running",[]);
        var profile=new Profile("3","Coding",1,[workload]);var state=new ProfileState([profile],profile,new("one",[],[instance]),null);
        BackendRoute[] routes=[new("chat",workload.Id,instance.Endpoint)];
        var engine=new Engine();using var gateway=new HttpClient(engine){BaseAddress=new("http://localhost/")};var keys=new ApiKeys(directory);
        var fail=false;var storagePresent=true;T3ModelSetup? configured=null;
        Task<T3SetupState> Setup(T3SetupRequest r)
        {
            if(r.Action=="connection-status")
            {
                var matches=storagePresent&&configured!=null&&r.Model==configured with{ApiKey=""};
                return Task.FromResult(new T3SetupState(matches?"Configured":"Missing","Storage inspected"));
            }
            if(!fail){configured=r.Model;storagePresent=true;}
            return Task.FromResult(new T3SetupState(fail?"Failed":"Succeeded",fail?"Tool check failed":"Connected"));
        }
        var manager=new T3ManagerEndpoint("https://192.0.2.10:9443","public certificate only");
        T3Models New()=>new(directory,_=>Task.FromResult(state),_=>Task.FromResult(routes),gateway,keys,Setup,()=>manager);
        try
        {
            var models=New();var available=await models.Available();
            check(available.Single() is {State:"Ready",ModelIds:["deepseek-1017"]}&&available[0].ContextLimits!["deepseek-1017"]==32768,"T3 discovers exact model IDs and serving context limits");
            var originalState=state;
            var qengine=workload with{Recipe=recipe with{Engine="QEngine",Image=EngineImages.For("QEngine","NVIDIA"),Vendor="NVIDIA",GpuCount=1}};
            state=state with{Active=profile with{Workloads=[qengine]},Profiles=[],Runtime=state.Runtime with{Instances=[instance with{Fingerprint=qengine.Fingerprint}]}};
            engine.ModelsJson="""{"data":[{"id":"model","max_model_len":262144}]}""";
            available=await models.Available();
            check(available.Single() is {Engine:"QEngine",State:"Ready",ModelIds:["model"]}&&available[0].ContextLimits!["model"]==262144,"T3 discovers QEngine's served name and live context size");
            var qDirectory=directory+"/qengine";
            var qKeys=new ApiKeys(qDirectory);
            T3ManagerEndpoint? direct=null;
            var syncCount=0;string? token=null;T3OpenCodeSetup? catalog=null;
            Task<T3SetupState> Sync(T3SetupRequest request)
            {
                if(request is not {Action:"sync-models",Provider:"opencode",Catalog:not null})throw new Exception("Unexpected OpenCode action");
                var change=request.Catalog;
                if(change.Models.Length!=0&&change.ApiKey==null&&(token==null||change.KeyId==null||change.KeyId!=qKeys.Authenticate(token)?.Id))
                    return Task.FromResult(new T3SetupState("MissingKey","Missing"));
                syncCount++;catalog=change;token=change.ApiKey??token;
                return Task.FromResult(new T3SetupState("Succeeded","Synced"));
            }
            T3Models OpenCode()=>new(qDirectory,_=>Task.FromResult(state),_=>Task.FromResult(routes),gateway,qKeys,Sync,
                ()=>direct??throw new InvalidOperationException("No certified host address."));
            var qModels=OpenCode();
            await qModels.Reconcile(true,default);
            check(catalog==null&&qKeys.List().Length==0,"An unavailable direct address stops setup before creating a coding key");
            direct=manager;
            await qModels.Reconcile(true,default);
            var first=catalog!.Models.Single();
            check(first.ContextTokens==262144&&catalog.BaseUrl==manager.Origin+"/api/t3-code/inference/xur_opencode/v1"&&catalog.Certificate==manager.Certificate,
                "Automatic QEngine setup uses the direct manager URL, certificate and live context");
            await qModels.Reconcile(true,default);
            check(syncCount==1&&qKeys.List().Length==1&&!File.ReadAllText(qDirectory+"/t3-connections.json").Contains(token!),
                "An unchanged OpenCode catalog skips setup and persists no token in control");
            engine.ModelsJson="""{"data":[{"id":"owner/other"},{"id":"model","max_model_len":4096}]}""";
            await qModels.Reconcile(true,default);
            check(syncCount==2&&catalog.Models.Length==2&&catalog.Models.Single(m=>m.Id==first.Id).ContextTokens==4096&&catalog.Models.Any(m=>m.ContextTokens==0),
                "OpenCode follows changes of served IDs and context, including unknown limits");
            qModels=OpenCode();await qModels.Reconcile(true,default);
            check(syncCount==3&&qKeys.List().Length==1&&catalog.ApiKey==null,"Manager restart reuses the OpenCode credential and rebuilds the catalog");
            var alias=catalog.Models.Single(m=>m.Id!=first.Id).Id;
            var chat=Context(alias,qKeys.Authenticate(token!));chat.Request.Headers.Authorization="Bearer fixture";
            await qModels.Forward(chat,T3Models.OpenCodeId,"chat/completions");
            check(chat.Response.StatusCode==200&&engine.Posts==1&&engine.Body!.Contains("owner/other")&&!engine.ForwardedCredentials,
                "OpenCode resolves a stable alias to the exact served ID without forwarding the coding credential");
            engine.ModelsJson="""{"data":[]}""";
            await qModels.Reconcile(true,default);
            var stale=Context(alias,qKeys.Authenticate(token!));
            await qModels.Forward(stale,T3Models.OpenCodeId,"chat/completions");
            check(catalog.Models.Length==0&&stale.Response.StatusCode==503&&engine.Posts==1,"Removing the final served model clears the managed provider and refuses stale selections");
            engine.Posts=0;
            qKeys.Revoke(qKeys.List().Single().Id);engine.ModelsJson=null;
            await qModels.Reconcile(true,default);
            check(qKeys.List().Length==1&&qKeys.Authenticate(token!)==null&&catalog.Models.Length==0,"Automatic sync clears the provider and never undoes an explicit key revocation");
            check((await qModels.Reconnect()).State=="Succeeded"&&qKeys.Authenticate(token!)!=null&&qKeys.List().Length==2,
                "Explicit OpenCode reconnect can restore a revoked inference key");

            var hostToken = token!;
            var hostSyncs = syncCount;
            string? guestToken = null;
            T3OpenCodeSetup? guestCatalog = null;
            bool guestOffline = false;
            Task<T3SetupState> Guest(T3OpenCodeSetup change)
            {
                if (guestOffline) throw new IOException("Guest stopped");
                if (change.Models.Length!=0 && change.ApiKey==null &&
                    (guestToken==null || change.KeyId==null || change.KeyId!=qKeys.Authenticate(guestToken)?.Id))
                    return Task.FromResult(new T3SetupState("MissingKey","Missing"));
                guestCatalog=change;
                guestToken=change.ApiKey??guestToken;
                return Task.FromResult(new T3SetupState("Succeeded","Synced"));
            }
            T3Models Both()=>new(qDirectory,_=>Task.FromResult(state),_=>Task.FromResult(routes),gateway,qKeys,Sync,
                ()=>manager,setupGuest:Guest);
            var both = Both();
            await both.Reconcile(false,default,guestRunning:true);
            var guestAlias = guestCatalog!.Models.Single().Id;
            var guestKey = qKeys.Authenticate(guestToken!)!;
            check(syncCount==hostSyncs && guestToken!=hostToken && guestKey.Scope=="coding" &&
                guestCatalog.BaseUrl==manager.Origin+"/api/t3-code/inference/"+T3Models.T3OsOpenCodeId+"/v1" &&
                guestCatalog.Certificate==manager.Certificate && guestCatalog.Models.SequenceEqual(catalog.Models) &&
                guestCatalog.LegacyIds.Length==0 && !File.ReadAllText(qDirectory+"/t3-connections.json").Contains(guestToken!),
                "t3os alone receives the live OpenCode catalog and its own private inference key");
            var guestChat=Context(guestAlias,guestKey);
            await both.Forward(guestChat,T3Models.T3OsOpenCodeId,"chat/completions");
            check(guestChat.Response.StatusCode==200 && engine.Posts==1 && engine.Body!.Contains("deepseek-1017") &&
                !engine.ForwardedCredentials,"Guest OpenCode chat resolves the served model through the guarded inference route");
            var cross=Context(guestAlias,guestKey);
            await both.Forward(cross,T3Models.OpenCodeId,"chat/completions");
            var reverse=Context(guestAlias,qKeys.Authenticate(hostToken));
            await both.Forward(reverse,T3Models.T3OsOpenCodeId,"chat/completions");
            check(cross.Response.StatusCode==403 && reverse.Response.StatusCode==403 && engine.Posts==1,
                "The two T3 servers cannot use each other's OpenCode connection");
            engine.Posts=0;
            both=Both();
            await both.Reconcile(true,default,guestRunning:true);
            check(guestCatalog.ApiKey==null && catalog.ApiKey==null && qKeys.List().Count(k=>k.RevokedAt==null)==2 &&
                both.Connections().Length==2 && both.GuestModels.Status.State=="Succeeded",
                "Both OpenCode connections reuse their own keys after manager restart");
            guestOffline=true;
            engine.ModelsJson="""{"data":[{"id":"replacement","context_length":4096}]}""";
            await both.Reconcile(true,default,guestRunning:true);
            check(both.GuestModels.Status.State=="Failed" && catalog.Models.Single().ContextTokens==4096,
                "A guest setup failure does not block the other T3 server");
            guestOffline=false;
            await both.Reconcile(true,default,guestRunning:true);
            check(guestCatalog.Models.SequenceEqual(catalog.Models) && guestCatalog.Models.Single().Id!=guestAlias,
                "Guest OpenCode catches up with the active profile on retry");
            qKeys.Revoke(guestKey.Id);
            await both.Reconcile(true,default,guestRunning:true);
            check(both.GuestModels.Status.State=="Revoked" && guestCatalog.Models.Length==0 &&
                catalog.Models.Length==1 && qKeys.Authenticate(hostToken)!=null && qKeys.Authenticate(guestToken!)==null,
                "Revoking the guest key clears only the guest catalog without automatic replacement");
            check((await both.Reconnect(t3os:true)).State=="Succeeded" && qKeys.Authenticate(guestToken!)!=null &&
                qKeys.Authenticate(hostToken)!=null && qKeys.List().Count(k=>k.RevokedAt==null)==2,
                "Explicit t3os reconnect only rotates the guest key");
            engine.ModelsJson="""{"data":[]}""";
            await both.Reconcile(true,default,guestRunning:true);
            check(guestCatalog.Models.Length==0 && catalog.Models.Length==0,
                "Unloading the last model disables both managed OpenCode providers");
            engine.ModelsJson=null;
            const string guestApi="/api/t3-code/inference/"+T3Models.T3OsOpenCodeId+"/v1/";
            check(ApiKeys.Allows("coding","GET",guestApi+"models") && ApiKeys.Allows("coding","POST",guestApi+"chat/completions")
                && !ApiKeys.Allows("coding","POST",guestApi+"responses") && !ApiKeys.Allows("coding","POST",guestApi+"models"),
                "The t3os OpenCode route only accepts a model list read and a chat completion");

            var upgrade=directory+"/upgrade";
            var oldKeys=new ApiKeys(upgrade);
            var manual=oldKeys.Create(new("Legacy model","coding",0));
            var codex=oldKeys.Create(new("Codex","coding",0));
            var oldConnection=new T3Connection("xur_"+new string('a',24),qengine.Id,qengine.Fingerprint,"model","opencode",manual.Key.Id,"Legacy",true);
            var preserve=oldConnection with {Id="xur_"+new string('b',24),KeyId=codex.Key.Id,Harness="codex"};
            File.WriteAllText(upgrade+"/t3-connections.json",System.Text.Json.JsonSerializer.Serialize(new[]{oldConnection,preserve}));
            bool publish=false;
            Task<T3SetupState> Migrate(T3SetupRequest request)
            {
                check(request.Catalog!.LegacyIds.SequenceEqual([oldConnection.Id]),"Only legacy OpenCode provider IDs are selected for migration");
                return Task.FromResult(new T3SetupState(request.Catalog.ApiKey==null?"MissingKey":publish?"Succeeded":"Failed","upgrade"));
            }
            var upgraded=new T3Models(upgrade,_=>Task.FromResult(state),_=>Task.FromResult(routes),gateway,oldKeys,Migrate,()=>manager);
            await upgraded.Reconcile(true,default);
            check(upgraded.Connections().Contains(oldConnection)&&oldKeys.Authenticate(manual.Token)!=null&&oldKeys.List().Count(k=>k.RevokedAt==null)==2,
                "Failed OpenCode migration retires only the temporary credential");
            publish=true;
            await upgraded.Reconcile(true,default);
            check(upgraded.Connections().Select(c=>c.Id).Order().SequenceEqual(new[]{preserve.Id,T3Models.OpenCodeId}.Order())&&
                oldKeys.Authenticate(manual.Token)==null&&oldKeys.Authenticate(codex.Token)!=null,
                "Successful migration retires old OpenCode credentials and preserves Codex");
            var llama=workload with{Recipe=workload.Recipe with{Engine="llama.cpp"}};
            state=state with{Active=profile with{Workloads=[llama]},Profiles=[profile with{Workloads=[llama]}],Runtime=state.Runtime with{Instances=[instance with{Fingerprint=llama.Fingerprint}]}};
            engine.ModelsJson="""{"models":[{"model":"deepseek-1017","meta":{"n_ctx_train":131072}}]}""";
            engine.PropsJson="""{"default_generation_settings":{"n_ctx":16384}}""";
            available=await models.Available();
            check(available.Single() is {State:"Ready",ModelIds:["deepseek-1017"]}&&available[0].ContextLimits!["deepseek-1017"]==16384,"Legacy llama model discovery uses the live per-slot context rather than training context");
            engine.ModelsJson="""{"data":[]}""";
            check((await models.Available()).Single() is {Error:not null,State:not "Ready"},"An empty server model list is shown as unavailable instead of an unusable connection form");
            state=originalState;engine.ModelsJson=null;engine.PropsJson=null;
            var overridden=workload with{ContextTokens=65536,Recipe=recipe with{Command=["serve","model","--max-model-len=4096"]}};
            check(ModelContext.Command(overridden).SequenceEqual(new[]{"serve","model","--max-model-len","65536"})&&overridden.Fingerprint!=(overridden with{ContextTokens=null}).Fingerprint,"Serving context overrides replace the runtime flag and change workload identity");
            check(overridden.Fingerprint==(overridden with{NetworkShares=[]}).Fingerprint,"Empty network assignments preserve an explicit context's identity");
            var llamaContext=llama with{ContextTokens=32768,Recipe=llama.Recipe with{Command=["-m","model.gguf","-c","4096","--parallel","1"]}};
            check(ModelContext.Command(llamaContext).SequenceEqual(new[]{"-m","model.gguf","--parallel","1","--ctx-size","32768"}),"llama serving context replaces the short flag without changing parallelism");
            foreach(var invalid in new[]{0,512,2097153})
            {bool denied=false;try{ModelContext.Command(workload with{ContextTokens=invalid});}catch(InvalidOperationException){denied=true;}check(denied,"Invalid serving context is rejected: "+invalid);}
            check(ModelContext.Command(workload).SequenceEqual(recipe.Command),"Existing workloads retain their exact serving command until the context is edited");
            foreach(var origin in new[]{"http://xur.test","https://localhost","https://127.0.0.1","https://user:secret@xur.test","https://xur.test/path","https://xur.test/#fragment"})
            {bool denied=false;try{T3Models.ValidateOrigin(origin);}catch(InvalidOperationException){denied=true;}check(denied,"T3 rejects unreachable or unsafe endpoint origins: "+origin);}
            var connection=await models.Connect(new(workload.Id,"codex","deepseek-1017","https://xur.test:8443"));
            check(configured?.ContextTokens==32768,"An automatic T3 context resolves to the active serving limit");
            check(connection.Configured&&configured?.BaseUrl==manager.Origin+"/api/t3-code/inference/"+connection.Id+"/v1"&&configured.Certificate=="public certificate only","T3 connection receives a workload-bound endpoint and public TLS certificate");
            check(!File.ReadAllText(directory+"/t3-connections.json").Contains(configured!.ApiKey)&&keys.Authenticate(configured.ApiKey)?.Scope=="coding","T3 connection records retain key IDs without bearer secrets");
            check((await New().Connect(new(workload.Id,"codex","deepseek-1017","https://xur.test:8443",32768))).Id==connection.Id&&keys.List().Length==1,"T3 connections survive restart and repeated connect does not mint extra keys");
            var oldToken=configured.ApiKey;storagePresent=false;
            connection=await models.Connect(new(workload.Id,"codex","deepseek-1017","https://xur.test:8443",32768));
            check(connection.Configured&&keys.Authenticate(oldToken)==null&&keys.Authenticate(configured.ApiKey)!=null&&keys.List().Length==2,"Reconnect repairs missing T3 storage and revokes the replaced credential");
            DefaultHttpContext Context(string model="deepseek-1017",ApiKeyInfo? key=null)
            {
                var c=new DefaultHttpContext();c.Items["apiKey"]=key??keys.Authenticate(configured!.ApiKey);c.Request.Method="POST";c.Request.ContentType="application/json";
                c.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes(System.Text.Json.JsonSerializer.Serialize(new{model,messages=new[]{new{role="user",content="hello"}}})));c.Response.Body=new MemoryStream();return c;
            }
            var good=Context();await models.Forward(good,connection.Id,"responses");
            check(good.Response.StatusCode==200&&engine.Posts==1&&engine.ExpectedWorkload==workload.Id&&engine.ExpectedEndpoint==instance.Endpoint&&engine.Body!.Contains("deepseek-1017"),"T3 forwards streaming bodies with gateway workload identity guards");
            var wrong=Context("different");await models.Forward(wrong,connection.Id,"responses");check(wrong.Response.StatusCode==400&&engine.Posts==1,"T3 rejects model substitution");
            var other=keys.Create(new("other","coding",0));var foreign=Context(key:other.Key);await models.Forward(foreign,connection.Id,"responses");check(foreign.Response.StatusCode==403&&engine.Posts==1,"A coding key cannot access another model connection");
            var original=state;state=state with{Active=null,Runtime=state.Runtime with{Instances=[]}};routes=[];
            var unloaded=Context();await models.Forward(unloaded,connection.Id,"responses");
            check(unloaded.Response.StatusCode==503&&engine.Posts==1&&(await models.Available()).Single().State=="Profile not loaded"&&models.Connections().Length==1,"Unloading preserves saved model selection and prevents requests");
            state=original;routes=[new("chat","someone-else",instance.Endpoint)];
            var changed=Context();await models.Forward(changed,connection.Id,"responses");check(changed.Response.StatusCode==503&&engine.Posts==1,"Republishing a route for another workload cannot redirect the saved connection");
            routes=[new("chat",workload.Id,instance.Endpoint)];fail=true;engine.ModelsJson="""{"data":[{"id":"second"},{"id":"deepseek-1017"}]}""";
            bool failed=false;try{await models.Connect(new(workload.Id,"codex","second","https://xur.test:8443",32768));}catch(InvalidOperationException){failed=true;}
            check(failed&&models.Connections().Length==1&&keys.List().Count(k=>k.RevokedAt!=null)==2,"Failed compatibility checks revoke the temporary key and preserve existing connections");
            storagePresent=false;failed=false;
            try{await models.Connect(new(workload.Id,"codex","deepseek-1017","https://xur.test:8443",32768));}catch(InvalidOperationException){failed=true;}
            check(failed&&models.Connections().Single()==connection&&keys.Authenticate(configured.ApiKey)!=null,"A failed repair restores the original connection and credential");
            check(ApiKeys.Allows("coding","POST","/api/t3-code/inference/"+connection.Id+"/v1/responses")&&ApiKeys.Allows("coding","POST","/api/t3-code/inference/xur_opencode/v1/chat/completions")&&!ApiKeys.Allows("coding","POST","/api/profiles/apply"),"Coding credentials are restricted to model inference");
            foreach(var scope in new[]{"coding","automation","testing","diagnostics"})foreach(var endpoint in new[]{"setup","connect","pair"})
                check(!ApiKeys.Allows(scope,"POST","/api/t3-code/"+endpoint),"API keys cannot manage coding credentials: "+scope+" "+endpoint);
        }
        finally{if(Directory.Exists(directory))Directory.Delete(directory,true);}
    }
}
