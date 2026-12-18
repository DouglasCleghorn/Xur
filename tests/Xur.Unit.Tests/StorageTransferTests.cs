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
            handler.PersistedBusy=true;
            await Reject(()=>manager.ReviewStorage(client,request),"An unrecognized service still blocks the move");
            handler.Services=[new("t3-code","T3 Code",1,false),new("other","Tools",4,false)];
            var initial=await manager.ReviewStorage(client,request);
            check(initial.Services.SequenceEqual(handler.Services)&&initial.Workloads.SequenceEqual(["Test"]),"Review names the profile workloads and independent services");
            await Reject(()=>manager.StartStorage(client,new(request,initial.Digest),origin),"Stopping services requires explicit permission");
            handler.Services[0]=handler.Services[0] with{Revision=2};
            await Reject(()=>manager.StartStorage(client,new(request,initial.Digest,true),origin),"A changed service invalidates approval before unloading the profile");
            check(runtime.Stops==0&&handler.Posts==0,"Review and stale approvals never interrupt workloads");
            var containers=new DataStorageRequest("containers","a111-b222",RemoveSource:true);
            await Reject(()=>manager.ReviewStorage(client,containers with{RemoveSource=false}),"Container review requires confirmation of original removal");
            await Reject(()=>manager.ReviewStorage(client,containers with{Destination="inherit"}),"Container storage cannot inherit a default");
            await Reject(()=>manager.ReviewStorage(client,containers with{Destination="smb-"+new string('a',32)}),"Container storage cannot use a network share");
            var reviewed=await manager.ReviewStorage(client,containers);
            check(reviewed.Profile==profile.Name&&reviewed.Estimate?.Bytes==123,"Container review includes the active profile and a capacity estimate");
            handler.UnsafeDestination=true;
            await Reject(()=>manager.ReviewStorage(client,containers),"An unsafe container destination blocks review");
            await Reject(()=>manager.StartStorage(client,new(containers,reviewed.Digest,true),origin),"Confirmation rechecks permissions before stopping workloads");
            check(runtime.Stops==0&&runtime.Instance!=null&&handler.Posts==0&&manager.Transfer==null,
                "An unprotected drive leaves the active profile and services running without starting a move");
            handler.UnsafeDestination=false;
            var protection=new DriveProtection("/data","0777","1777","drive");
            handler.Protection=protection;
            var shared=await manager.ReviewStorage(client,containers);
            await Reject(()=>manager.StartStorage(client,new(containers,shared.Digest,true),origin),"Restart approval alone cannot protect a drive");
            await Reject(()=>manager.StartStorage(client,new(containers,shared.Digest,false,true),origin),"Drive approval alone cannot stop workloads");
            handler.Protection=protection with{Digest="remounted"};
            await Reject(()=>manager.StartStorage(client,new(containers,shared.Digest,true,true),origin),"A different mount invalidates approval even with the same mode");
            check(handler.Protections==0&&handler.Posts==0&&runtime.Stops==0,"Review and invalid approvals never change permissions");
            handler.Protection=protection;
            handler.FailProtection=true;
            await Reject(()=>manager.StartStorage(client,new(containers,shared.Digest,true,true),origin),"An unsuccessful protection change blocks a move");
            check(handler.Protections==1&&handler.Posts==0&&runtime.Stops==0&&manager.Transfer==null,
                "Drive protection must succeed before the profile stops");
            handler.FailProtection=false;
            handler.Protection=null;
            handler.ContainerPath="/different/store";
            await Reject(()=>manager.StartStorage(client,new(containers,reviewed.Digest,true),origin),"A changed container path invalidates confirmation before profile unload");
            var preview=await manager.ReviewStorage(client,request);
            check(preview.Profile==profile.Name&&preview.Estimate?.Bytes==123,"Review identifies the loaded profile and selection size");
            await Reject(()=>manager.StartStorage(client,new(request with{Destination="system"},preview.Digest,true),origin),"Changing the approved destination requires a fresh review");
            profile=await manager.Save(profile);
            await Reject(()=>manager.StartStorage(client,new(request,preview.Digest,true),origin),"Newer saved changes block the original approval until that revision is loaded");
            check(runtime.Stops==0&&runtime.Instance!=null,"A stale confirmation cannot stop the active workload");
            plan=await manager.Preview(profile.Id);
            await manager.Apply(new(plan.Id,plan.Digest));
            await manager.Wait();

            foreach(var scenario in new[]{"Complete","Failed","Restart","Service failed","Reload failed"})
            {
                handler.FailCopy=scenario=="Failed";
                handler.RestartError=scenario=="Service failed"?"Could not restart T3 Code.":null;
                handler.Reached=new(TaskCreationOptions.RunContinuationsAsynchronously);
                handler.Release=new(TaskCreationOptions.RunContinuationsAsynchronously);
                var protect=scenario=="Complete";
                handler.Protection=protect?protection:null;
                var move=protect?containers:request;
                var review=await manager.ReviewStorage(client,move);
                using var stopping=new CancellationTokenSource();
                var accepted=await manager.StartStorage(client,new(move,review.Digest,true,protect),origin,stopping.Token);
                await handler.Reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
                check(handler.Protections==2,"Only the reviewed container move requests drive protection");
                check(accepted.Busy&&runtime.Instance==null&&(await manager.State()).Active==null,"Storage receives the move only after the active workload stops");
                await Reject(()=>manager.Preview(profile.Id),"Competing profile operations wait for the storage move");
                if(scenario=="Restart")
                {
                    var posts=handler.Posts;
                    stopping.Cancel();
                    await handler.Disconnected.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    manager=new ProfileManager(store,runtime,new Gateway());
                    check(manager.UpdateBusy&&manager.Transfer?.JobId=="move","A restarted controller holds the transfer lock and remembers the accepted job");
                    await Reject(()=>manager.Cancel(),"Cancel cannot interrupt a profile transition owned by storage");
                    await Reject(()=>manager.Resume(),"A manual resume waits for the agent's storage job");
                    await Reject(()=>manager.BackupConfiguration(root+"/mid-move.db"),"Backup cannot capture a transient unloaded state");
                    await Reject(()=>manager.Preview(profile.Id),"A restarted controller blocks a competing profile load");
                    var recovering=manager.RecoverStorage(client);
                    handler.Release.SetResult();
                    await recovering.WaitAsync(TimeSpan.FromSeconds(5));
                    check(handler.Posts==posts&&manager.Transfer?.Stage=="Complete"&&(await manager.State()).Active?.Revision==profile.Revision&&runtime.Instance!=null,
                        "A control restart follows the existing job and reloads the same profile without submitting a second copy");

                    // Simulate a restart after saving intent but before the unload began.
                    var running=runtime.Instance;
                    store.Put("storage-transfer","current",new{Status=new StorageTransfer("pending","Preparing","Preparing…",true),
                        ProfileId=profile.Id,profile.Revision,Origin=origin});
                    manager=new ProfileManager(store,runtime,new Gateway());
                    await manager.RecoverStorage(client);
                    check(manager.Transfer is {Stage:"Failed"} interrupted&&interrupted.Message.Contains("Research is active.")&&
                        !interrupted.Message.Contains("Reloaded")&&ReferenceEquals(running,runtime.Instance)&&handler.Posts==posts,
                        "Recovery before unload reports the active profile without restarting the workload or submitting a copy");
                    continue;
                }
                runtime.Fail=scenario=="Reload failed";
                handler.Release.SetResult();
                // No browser polls or requests another load after acceptance.
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
                while(manager.Transfer?.Busy==true)await Task.Delay(10,timeout.Token);
                var result=manager.Transfer!;
                var state=await manager.State();
                if(runtime.Fail)
                    check(result.Stage=="Failed"&&result.Message.Contains("Could not reload Research")&&state.Operation?.Stage=="Failed","A failed restart directs the operator to profile recovery");
                else if(handler.RestartError!=null)
                    check(result.Stage=="Failed"&&result.Message.Contains("Verified. Could not restart T3 Code. Reloaded Research.")&&state.Active!=null,
                        "A failed service restart does not hide a verified copy or prevent profile restoration");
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
        public string ContainerPath="/var/lib/containers/storage";
        public bool FailCopy,PersistedBusy,UnsafeDestination;
        public DriveProtection? Protection;
        public bool FailProtection;
        public int Protections;
        public StorageService[] Services=[];
        public string? RestartError;
        public int Posts;
        public TaskCompletionSource Disconnected=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Reached=null!,Release=null!;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        {
            static HttpResponseMessage Reply<T>(T value)=>new(){Content=JsonContent.Create(value)};
            switch(request.RequestUri!.AbsolutePath)
            {
                case "/storage/locations" when request.Method==HttpMethod.Get:return Reply(new DataStorageStatus("system",
                    [new("data","/data","/dev/data","ext4",100L<<30,20L<<30,80L<<30,false,false,false,"a111-b222")],
                    [new("containers","Container storage","system",[ContainerPath],80L<<30,null)],false,null,PersistedBusy:PersistedBusy,Services:Services));
                case "/storage/estimate" when UnsafeDestination:
                    return new(System.Net.HttpStatusCode.Conflict){Content=JsonContent.Create(new{error="The drive is writable by everyone."})};
                case "/storage/estimate":return Reply(new StorageEstimate(123,80L<<30,10L<<30,Protection));
                case "/storage/protect-container-drive":
                    var drive=await request.Content!.ReadFromJsonAsync<ProtectDriveRequest>(token);
                    if(drive!=new ProtectDriveRequest("a111-b222","drive"))throw new Exception("Wrong drive protection request.");
                    Protections++;
                    if(FailProtection)return new(System.Net.HttpStatusCode.Conflict){Content=JsonContent.Create(new{error="Drive unavailable."})};
                    return Reply(true);
                case "/storage/move" when request.Method==HttpMethod.Post:
                    var execution=await request.Content!.ReadFromJsonAsync<StorageExecution>(token);
                    if(!execution!.Services.SequenceEqual(Services))throw new Exception("Wrong services submitted.");
                    Posts++;
                    return Reply(new{id="move"});
                case "/storage/move":
                    Reached.TrySetResult();
                    try{await Release.Task.WaitAsync(token);}
                    catch(OperationCanceledException){Disconnected.TrySetResult();throw;}
                    return Reply(new StorageMoveState(false,new("move",FailCopy?"Failed":"Complete",FailCopy?"Copy failed.":"Verified.",DateTimeOffset.UtcNow,[],true,RestartError:RestartError)));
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
