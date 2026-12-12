using System.Net.Http.Json;
using Xur.Control;
using Xur.Domain;

static class StorageTransferTests
{
    public static async Task Run(Action<bool,string> check)
    {
        var root=Path.GetFullPath(".build/evidence/storage/"+Guid.NewGuid().ToString("N"));
        try
        {
            using var store=new ProfileStore(root);
            var runtime=new Runtime();
            var manager=new ProfileManager(store,runtime,new Gateway());
            var recipe=new Recipe("test","Test","example.invalid/engine@sha256:"+new string('a',64),[],8080,"/health","CPU",0,0,"");
            var profile=await manager.Save(new("p","Research",0,[new("test","Test",recipe,[],"test")]));
            var plan=await manager.Preview(profile.Id);
            await manager.Apply(new(plan.Id,plan.Digest));
            await manager.Wait();
            var request=new DataStorageRequest("items","a111-b222",[new string('c',64)],true);
            var origin=new ProfileSwitchOrigin("api","tester");
            var handler=new Agent();
            using var client=new HttpClient(handler){BaseAddress=new("http://agent/")};
            async Task Reject(Func<Task> action,string name)
            {
                var rejected=false;
                try{await action();}catch(InvalidOperationException){rejected=true;}
                check(rejected,name);
            }
            handler.Enabled=true;
            await Reject(()=>manager.ReviewStorage(client,request),"An enabled T3 service blocks review before any profile unload");
            handler.Enabled=false;
            var preview=await manager.ReviewStorage(client,request);
            check(preview.Profile==profile.Name&&preview.Estimate?.Bytes==123,"Review identifies the loaded profile and selection size");
            await Reject(()=>manager.StartStorage(client,new(request with{Destination="system"},preview.Digest),origin),"Changing the approved destination requires a fresh review");
            profile=await manager.Save(profile);
            await Reject(()=>manager.StartStorage(client,new(request,preview.Digest),origin),"Newer saved changes block the original approval until that revision is loaded");
            check(runtime.Stops==0&&runtime.Instance!=null,"A stale confirmation cannot stop the active workload");
            plan=await manager.Preview(profile.Id);
            await manager.Apply(new(plan.Id,plan.Digest));
            await manager.Wait();

            foreach(var scenario in new[]{"Complete","Failed","Reload failed"})
            {
                handler.FailCopy=scenario=="Failed";
                handler.Reached=new(TaskCreationOptions.RunContinuationsAsynchronously);
                handler.Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
                var review=await manager.ReviewStorage(client,request);
                var accepted=await manager.StartStorage(client,new(request,review.Digest),origin);
                await handler.Reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
                check(accepted.Busy&&runtime.Instance==null&&(await manager.State()).Active==null,"Storage receives the move only after the active workload stops");
                await Reject(()=>manager.Preview(profile.Id),"Competing profile operations wait for the storage move");
                runtime.Fail=scenario=="Reload failed";
                handler.Release.SetResult();
                // No browser polls or requests another load after acceptance.
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while(manager.Transfer?.Busy==true)await Task.Delay(10,timeout.Token);
                var result=manager.Transfer!;
                var state=await manager.State();
                if(runtime.Fail)
                    check(result.Stage=="Failed"&&result.Message.Contains("Could not reload Research")&&state.Operation?.Stage=="Failed","A failed restart directs the operator to profile recovery");
                else
                    check(result.Stage==scenario&&result.Message.Contains("Reloaded Research")&&state.Active?.Revision==profile.Revision&&
                        state.Active.Id==profile.Id&&runtime.Instance?.Fingerprint==profile.Workloads[0].Fingerprint,
                        "The same profile revision resumes without the browser after a "+(handler.FailCopy?"failed":"successful")+" copy");
            }
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    sealed class Agent:HttpMessageHandler
    {
        public bool Enabled,FailCopy;
        public TaskCompletionSource Reached=null!,Release=null!;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            static HttpResponseMessage Reply<T>(T value)=>new(){Content=JsonContent.Create(value)};
            switch(request.RequestUri!.AbsolutePath)
            {
                case "/storage/locations" when request.Method==HttpMethod.Get:return Reply(new DataStorageStatus("system",[],[],false,null));
                case "/t3-code/status":return Reply(new T3CodeStatus(null,"Stopped",Enabled:Enabled));
                case "/storage/estimate":return Reply(new StorageEstimate(123,80L<<30,10L<<30));
                case "/storage/locations":
                    Reached.SetResult();
                    await Release.Task.WaitAsync(token);
                    return Reply(new{id="move"});
                case "/storage/move":return Reply(new StorageMoveState(false,new("move",FailCopy?"Failed":"Complete",FailCopy?"Copy failed.":"Verified.",DateTimeOffset.UtcNow,[],true)));
                default:throw new Exception(request.RequestUri.AbsolutePath);
            }
        }
    }

    sealed class Runtime:IWorkloadRuntime
    {
        public int Stops;
        public bool Fail;
        public RuntimeInstance? Instance;
        public Task<RuntimeObservation> Observe()=>Task.FromResult(new RuntimeObservation("generation",[],Instance==null?[]:[Instance]));
        public Task<RuntimeInstance> Start(Workload workload)
        {
            if(Fail)throw new InvalidOperationException("Test reload error");
            Instance=new(workload.Id,workload.Fingerprint,"instance",100,"boot","http://test/","running",[]);
            return Task.FromResult(Instance);
        }
        public Task Stop(RuntimeStop stop){Stops++;Instance=null;return Task.CompletedTask;}
    }
    sealed class Gateway:IWorkloadGateway
    {
        public Task Drain(string id)=>Task.CompletedTask;
        public Task Publish(BackendRoute[] routes)=>Task.CompletedTask;
    }
}
