using Xur.Domain;
namespace Xur.Control;

public sealed partial class ProfileManager(ProfileStore store,IWorkloadRuntime runtime,IWorkloadGateway gateway,RecipeCatalog? catalog=null,Func<Task<StationAccount[]>>? users=null,Action<ProfileSwitchEvent>? audit=null,Func<Task<StationDeviceInventory>>? inventory=null)
{
    readonly SemaphoreSlim gate=new(1,1);
    Task? worker;
    string Epoch=>store.Get<string>("epoch","current") ?? "empty";
    static Transition? View(Journal? j)
    {
        if(j==null)return null;
        TransitionStep Describe(TransitionStep s)=>s with {Description=(s.WorkloadId.Length==0?"":(j.Plan.Target.Workloads.FirstOrDefault(w=>w.Id==s.WorkloadId)?.Name??s.WorkloadId)+": ")+s.Description};
        var done=j.Done().ToHashSet();
        var current=j.RunningSteps is {Length:>0}?j.RunningSteps:Enumerable.Range(0,j.Plan.Steps.Length).Where(i=>!done.Contains(i)).Take(1).ToArray();
        return new(j.Plan.Id,j.Plan.Target.Name,j.Stage,done.Count,j.Plan.Steps.Length,j.Error,j.Updated,j.Plan.Unload,
            j.Plan.Steps.Where((s,i)=>done.Contains(i)).Select(Describe).ToArray(),
            current.Length>0?string.Join("; ",current.Select(i=>Describe(j.Plan.Steps[i]).Description)):null);
    }
    void Idle(bool storage=false)
    {
        if(!storage&&Transfer is {Busy:true})throw new InvalidOperationException("Wait for the storage move to finish.");
        if(worker is {IsCompleted:false} || store.Get<Journal>("journal","current") is { Stage:not ("Complete" or "Cancelled") })
            throw new InvalidOperationException("Finish or resume the current profile change first.");
    }
    async Task ValidateUsers(Profile profile)
    {
        var selected=profile.Workloads.Where(w=>w.User is {Temporary:false}).Select(w=>w.User!).ToArray();
        if(users==null || selected.Length==0)return;
        var available=await users();
        if(selected.Any(u=>!available.Any(a=>a.Username==u.Username&&a.Uid==u.Uid)))throw new InvalidOperationException("A workstation user changed or is unavailable. Select the user again.");
    }
    Profile StationNames(Profile profile,IReadOnlyDictionary<string,string>? seats=null)=>profile with {Workloads=profile.Workloads.Where(w=>!T3CodeWorkload.Is(w.Recipe)).Select(w=>
    {
        if(w.Recipe.Kind=="Workstation" && store.Get<StationDefinition>("station",w.Id) is {} station)w=w with{Name=station.Name};
        if(w.SeatId==null)return w;
        var label=seats==null?store.Get<SeatDefinition>("seat",w.SeatId)?.Name:seats.GetValueOrDefault(w.SeatId);
        return w with{SeatName=label??"Unavailable seat"};
    }).ToArray()};
    public async Task<StationDefinition[]> Stations()
    {await gate.WaitAsync();try{return store.List<StationDefinition>("station");}finally{gate.Release();}}
    public bool UpdateBusy => worker is {IsCompleted:false}||Transfer is {Busy:true};
    internal async Task<string?> ConsoleProfileName(ProfileAccessSettings access)
    {
        // The console only needs the committed name. Avoid polling the workload runtime.
        await gate.WaitAsync();
        try{return access.ConsoleAllowed ? store.Get<Profile>("active","current")?.Name??"None" : null;}
        finally{gate.Release();}
    }
    public async Task<Profile[]> ExportProfiles()
    {
        await gate.WaitAsync();try{return store.List<Profile>("profile");}finally{gate.Release();}
    }
    public async Task<Transition?> Progress(CancellationToken stop=default)
    {
        await gate.WaitAsync(stop);
        try { return View(store.Get<Journal>("journal","current")); }
        finally { gate.Release(); }
    }
    public Task<ProfileState> State()=>State(default);
    public async Task<ProfileState> State(CancellationToken stop)
    {
        using var span = RequestTrace.Source.StartActivity("Read profile state");
        var observation=await runtime.ObserveForDisplay(stop);
        await gate.WaitAsync(stop);
        try
        {
            var seats=store.List<SeatDefinition>("seat").ToDictionary(s=>s.Id,s=>s.Name);
            var profiles=store.List<Profile>("profile").Select(p=>StationNames(p,seats)).ToArray();
            var active=store.Get<Profile>("active","current");
            return new(profiles,active==null?null:StationNames(active,seats),observation,View(store.Get<Journal>("journal","current")))
                {SeatNames=seats.Count==0?null:seats};
        }
        finally { gate.Release(); }
    }
    public async Task<Profile> Save(Profile profile)
    {
        await gate.WaitAsync();try
        {
            Idle();profile=RepairRecipes(profile);if(store.Get<Profile>("deleted-profile",profile.Id)!=null)throw new InvalidOperationException("This profile was deleted. Create a new profile.");foreach(var w in profile.Workloads)catalog?.Verify(w.Recipe);var current=store.Get<Profile>("profile",profile.Id);
            if(profile.Revision!=(current?.Revision ?? 0))throw new InvalidOperationException("This profile changed. Reload before saving.");
            profile=profile with {Workloads=profile.Workloads.Select(w=>ResolveSeat(w)).ToArray()};
            ProfilePolicy.Validate(profile,await runtime.Observe());await ValidateSeatOverlap(profile);await ValidateUsers(profile);
            var next=profile with {Revision=profile.Revision+1};store.Save(next);return next;
        } finally {gate.Release();}
    }
    public async Task<Profile> Create(string? copy=null)
    {
        await gate.WaitAsync();try
        {
            Idle();
            var source=string.IsNullOrEmpty(copy)?null:store.Get<Profile>("profile",copy) ?? throw new InvalidOperationException("Profile not found.");
            var id=store.Allocate("profile");
            var profile=new Profile(id,"Profile "+id,1,source?.Workloads ?? []);
            store.Save(profile);return profile;
        }finally{gate.Release();}
    }
    public async Task<Profile> SaveSelection(string id,long revision,WorkloadSelection[] selections,string? name=null)
    {
        await gate.WaitAsync();try
        {
            Idle();
            var current=store.Get<Profile>("profile",id) ?? throw new InvalidOperationException("Profile not found.");
            if(current.Revision!=revision)throw new InvalidOperationException("This profile changed. Reload before saving.");
            if(selections.Length>32)throw new InvalidOperationException("Use at most 32 workloads.");
            var known=(store.Get<Profile>("active","current")?.Workloads ?? []).Concat(store.List<Profile>("profile").SelectMany(p=>p.Workloads)).ToArray();
            var observed=await runtime.Observe();
            var definitions=new List<StationDefinition>();var workloads=new List<Workload>();var used=new HashSet<string>();
            foreach(var selection in selections)
            {
                if(string.IsNullOrEmpty(selection.Recipe))continue;
                var recipe=catalog?.Recipes.SingleOrDefault(r=>r.Id==selection.Recipe) ?? throw new InvalidOperationException("Select a recipe.");
                if(T3CodeWorkload.Is(recipe))throw new InvalidOperationException("Manage T3 Code on its own page. It runs independently of profiles.");
                recipe=RecipeGpuSelection.Select(recipe,selection.Gpus,observed.Gpus);
                var old=current.Workloads.SingleOrDefault(w=>w.Id==selection.Id);
                if(!string.IsNullOrEmpty(selection.Id) && old==null)throw new InvalidOperationException("Reload the workload selection.");
                if(old!=null && old.Recipe.Kind!=recipe.Kind)old=null;
                StationDefinition? station=null;
                if(recipe.Kind=="Workstation" && !string.IsNullOrEmpty(selection.StationId))
                    station=store.Get<StationDefinition>("station",selection.StationId) ?? throw new InvalidOperationException("Workstation identity not found.");
                var user=station?.User ?? (recipe.Kind=="Workstation"?selection.User:null);
                if(station!=null)user=station.User;
                // An explicit new identity must not borrow another station's pairing.
                if(recipe.Kind=="Workstation" && selection.StationId!=null)old=null;
                if(recipe.Kind=="Workstation" && user==null && station==null && (old==null || old.Recipe.Kind!="Workstation" || old.User!=null))throw new InvalidOperationException("Select a workstation user.");
                var candidate=new Workload("",recipe.Name,recipe,selection.Gpus,"",user,recipe.UsesSeat?selection.Devices:null,selection.NetworkShares,selection.ContextTokens,selection.Moonlight){SteamLinkAutoConnect=selection.SteamLinkAutoConnect};
                candidate=ResolveSeat(candidate with{SeatId=selection.SeatId},selection.SeatRevision);
                // Selecting the same runtime in another profile keeps its exact
                // identity/allocation/route, rather than creating a second model.
                if(recipe.Kind!="Workstation" || selection.StationId==null)old??=known.FirstOrDefault(w=>w.SeatId==candidate.SeatId && w.Fingerprint==candidate.Fingerprint && !used.Contains(w.Id));
                var key=station?.Id ?? old?.Id ?? store.Allocate("workload");
                if(recipe.Kind=="Workstation") {
                    var label=station?.Name ?? selection.StationName?.Trim();
                    if(string.IsNullOrEmpty(label))label=station?.Name ?? old?.Name ?? "Workstation "+key;
                    if(label.Length>80 || label.Any(char.IsControl))throw new InvalidOperationException("Use a workstation name of at most 80 characters without control characters.");
                    definitions.Add(new(key,label,user));candidate=candidate with{Name=label};
                }
                if(!used.Add(key))throw new InvalidOperationException("Select each workload once.");
                workloads.Add(candidate with {Id=key,Route=old?.Route ?? "workload-"+key});
            }
            var next=current with {Name=name?.Trim()??current.Name,Revision=current.Revision+1,Workloads=workloads.ToArray()};
            ProfilePolicy.Validate(next,observed);await ValidateSeatOverlap(next);await ValidateUsers(next);store.Save(next,definitions.ToArray());return next;
        }finally{gate.Release();}
    }
    bool PeripheralHandoff(Profile target,RuntimeObservation observed)
    {
        // A handoff only changes the plan for a display session that would otherwise be kept.
        if(!target.Workloads.Any(w=>w.Recipe.UsesSeat &&
            observed.Instances.Any(i=>i.Id==w.Id && i.State=="running" && i.Fingerprint==w.Fingerprint)))return false;

        // An edited profile can differ from the active snapshot. Only search history
        // for instances whose exact runtime definition is still missing.
        var remaining=observed.Instances.ToDictionary(i=>i.Id,i=>i.Fingerprint);
        var previous=new List<Workload>();
        var profiles=store.Enumerate<Profile>("active").Prepend(target)
            .Concat(store.Enumerate<Profile>("profile"))
            .Concat(store.Enumerate<Profile>("revision"));
        foreach(var profile in profiles)
        {
            foreach(var w in profile.Workloads)
            {
                if(!remaining.TryGetValue(w.Id,out var observedFingerprint))continue;
                var fingerprint=w.Fingerprint;
                if(observedFingerprint!=fingerprint && observedFingerprint!="legacy-seat:"+fingerprint)continue;
                remaining.Remove(w.Id);
                if(w.Recipe.UsesSeat)previous.Add(w);
            }
            if(remaining.Count==0)break;
        }
        static string Signature(IEnumerable<Workload> workloads)
        {
            var stations=workloads.Where(w=>w.Recipe.UsesSeat).OrderBy(w=>w.Id).ToArray();
            var primary=stations.SingleOrDefault(w=>w.Devices?.Primary==true)?.Id??(stations.Length==1?stations[0].Id:null);
            return Canonical.Hash(new{Primary=primary,Claims=stations.Where(w=>StationDevicePolicy.ClaimsUsb(w) && w.Devices?.Usb is {Length:>0}).Select(w=>new{w.Id,Usb=w.Devices!.Usb!.Order().ToArray()}).ToArray(),Controllers=stations.Where(w=>w.Devices?.Controllers is {Length:>0}).Select(w=>new{w.Id,Controllers=w.Devices!.Controllers!.Order().ToArray()}).ToArray()});
        }
        return previous.Count>0&&Signature(previous)!=Signature(target.Workloads);
    }
    internal Task<(ProfilePlan Plan,ProfileState? Review)> PreviewSwitch(string? id,bool includeReview)=>
        id==null?PreviewUnload(storage:false,includeReview):Preview(id,storage:false,includeReview);
    public Task<ProfilePlan> Preview(string id)=>Preview(id,false);
    async Task<ProfilePlan> Preview(string id,bool storage)=>(await Preview(id,storage,includeReview:false)).Plan;
    async Task<(ProfilePlan Plan,ProfileState? Review)> Preview(string id,bool storage,bool includeReview)
    {
        await gate.WaitAsync();try
        {
            Idle(storage);var target=store.Get<Profile>("profile",id) ?? throw new InvalidOperationException("Profile not found.");
            target=StationNames(storage?target:SaveRepairs(target));
            var observed=await runtime.Observe();await ValidateLoad(target,observed);
            return SavePreview(target,observed,includeReview,unload:false);
        } finally {gate.Release();}
    }
    public async Task Delete(string id,long revision)
    {
        await gate.WaitAsync();try
        {
            Idle();var profile=store.Get<Profile>("profile",id) ?? throw new InvalidOperationException("Profile not found.");
            if(profile.Revision!=revision)throw new InvalidOperationException("This profile changed. Reload before deleting.");
            if(store.Get<Profile>("active","current")?.Id==id)throw new InvalidOperationException("Unload this profile before deleting it.");
            // Saved definitions only. Runtime ownership and model/user data are untouched.
            store.DeleteProfile(profile);
        }finally{gate.Release();}
    }
    public Task<ProfilePlan> PreviewUnload()=>PreviewUnload(false);
    async Task<ProfilePlan> PreviewUnload(bool storage)=>(await PreviewUnload(storage,includeReview:false)).Plan;
    async Task<(ProfilePlan Plan,ProfileState? Review)> PreviewUnload(bool storage,bool includeReview)
    {
        await gate.WaitAsync();try
        {
            Idle(storage);var active=store.Get<Profile>("active","current");var observed=await runtime.Observe();
            if(active==null && observed.Instances.Length==0)throw new InvalidOperationException("No profile is loaded.");
            var target=(active ?? new Profile("unload","Running workloads",0,[])) with {Workloads=[]};
            return SavePreview(target,observed,includeReview,unload:true,active);
        }finally{gate.Release();}
    }
    (ProfilePlan Plan,ProfileState? Review) SavePreview(Profile target,RuntimeObservation observed,bool includeReview,bool unload,Profile? active=null)
    {
        var steps=ProfilePolicy.Steps(target,observed,!unload && PeripheralHandoff(target,observed));
        var plan=new ProfilePlan(Guid.NewGuid().ToString("N"),"",observed.Generation,Epoch,target,steps,DateTimeOffset.UtcNow.AddMinutes(5),unload);
        plan=plan with {Digest=Canonical.Hash(plan)};store.Put("plan",plan.Id,plan);
        if(!includeReview)return (plan,null);

        // Render from the same observation as the plan. Only partial loads can
        // need fallback names for workloads outside both the active and target profiles.
        if(!unload)active=store.Get<Profile>("active","current");
        if(active!=null)active=StationNames(active);
        var needsFallback=steps.Any(s=>s.Kind=="Stop" && active?.Workloads.Any(w=>w.Id==s.WorkloadId)!=true &&
            !target.Workloads.Any(w=>w.Id==s.WorkloadId));
        var fallback=needsFallback?store.List<Profile>("profile").Select(p=>StationNames(p)).ToArray():[];
        return (plan,new ProfileState(fallback,active,observed,null));
    }
    bool TargetMatches(ProfilePlan plan)
    {
        if(!plan.Unload)return store.Get<Profile>("profile",plan.Target.Id)?.Revision==plan.Target.Revision;
        var active=store.Get<Profile>("active","current");
        return active==null ? plan.Target.Id=="unload" && plan.Target.Revision==0 : active.Id==plan.Target.Id && active.Revision==plan.Target.Revision;
    }
    public async Task<ProfilePlan?> Plan(string id,CancellationToken stop=default)
    {await gate.WaitAsync(stop);try{return store.Get<ProfilePlan>("plan",id);}finally{gate.Release();}}
    public Task<Transition> Apply(Approval approval,ProfileSwitchOrigin? origin=null)=>Apply(approval,origin,false);
    async Task<Transition> Apply(Approval approval,ProfileSwitchOrigin? origin,bool storage)
    {
        await gate.WaitAsync();try
        {
            Idle(storage);var plan=store.Get<ProfilePlan>("plan",approval.Id) ?? throw new InvalidOperationException("Review the profile again.");
            if(plan.Digest!=approval.Digest || plan.Expires<=DateTimeOffset.UtcNow || plan.SourceEpoch!=Epoch || !TargetMatches(plan))
                throw new InvalidOperationException("The preview changed or expired. Review the profile again.");
            var now=await runtime.Observe();
            if(now.Generation!=plan.ObservationGeneration)throw new InvalidOperationException("Workloads or GPU inventory changed. Review again.");
            await ValidateLoad(plan.Target,now);
            var journal=new Journal(plan,now,0,"Applying",null,DateTimeOffset.UtcNow,Origin:origin);store.Put("journal","current",journal);
            Audit(journal,"accepted");
            worker=Task.Run(Run);return View(journal)!;
        }finally{gate.Release();}
    }
    public Task Resume(bool automatic=false)=>ResumeCore(automatic,false);
    async Task ResumeCore(bool automatic,bool storage)
    {
        await gate.WaitAsync();try
        {
            if(!storage&&Transfer is {Busy:true})throw new InvalidOperationException("Wait for the storage move to finish.");
            var j=store.Get<Journal>("journal","current");
            if(j==null || j.Stage is "Complete" or "Cancelled" || worker is {IsCompleted:false} || automatic && j.Stage=="Failed")return;
            if(j.Stage!="Cancelling" && !j.Plan.Unload)j=await RepairForResume(j);
            store.Put("journal","current",j with {Stage=j.Stage=="Cancelling"?"Cancelling":"Applying",Error=null,RunningSteps=[],Updated=DateTimeOffset.UtcNow});Audit(j,"resumed");worker=Task.Run(Run);
        }finally{gate.Release();}
    }
    public async Task Cancel(string? operationId=null,bool allowCompleted=false)
    {
        await gate.WaitAsync();try
        {
            if(Transfer is {Busy:true})throw new InvalidOperationException("Wait for the storage move to finish.");
            var j=store.Get<Journal>("journal","current");
            if(j==null || operationId!=null && j.Plan.Id!=operationId)throw new InvalidOperationException("This profile change is no longer current. Refresh the page.");
            if(j.Stage is "Cancelled" or "Cancelling")return;
            if(j.Stage=="Complete")
            {
                if(allowCompleted)return;
                throw new InvalidOperationException("This profile change has already completed.");
            }
            if(worker is {IsCompleted:false})
                store.Put("journal","current",j with {Stage="Cancelling",Updated=DateTimeOffset.UtcNow});
            else {store.Cancel(j with {Stage="Cancelled",Updated=DateTimeOffset.UtcNow});Audit(j,"cancelled");}
        }finally{gate.Release();}
    }
    public async Task Wait() {var task=worker;if(task!=null)await task;}
    async Task Run()
    {
        await gate.WaitAsync();bool unload;
        try{unload=store.Get<Journal>("journal","current")!.Plan.Unload;}finally{gate.Release();}
        try {if(unload)await RunUnload();else await RunLoad();}
        finally
        {
            await gate.WaitAsync();try {if(store.Get<Journal>("journal","current") is {} journal)Audit(journal,journal.Stage.ToLowerInvariant());}finally{gate.Release();}
        }
    }
    void Audit(Journal journal,string result)
    {
        try {audit?.Invoke(new(DateTimeOffset.UtcNow,journal.Plan.Id,journal.Plan.Unload?"unload":"load",journal.Plan.Target.Id,journal.Plan.Target.Name,result,journal.Origin??new("internal","system")));}
        catch(Exception e){Console.Error.WriteLine("Profile switch logging failed: "+Redaction.Logs(e.Message));}
    }
}
public record WorkloadSelection(string? Id,string Recipe,string[] Gpus,StationUser? User=null,string? StationId=null,string? StationName=null,StationDevices? Devices=null,NetworkShareMount[]? NetworkShares=null,int? ContextTokens=null,MoonlightSettings? Moonlight=null,bool SteamLinkAutoConnect=false,string? SeatId=null,long? SeatRevision=null);

public sealed class AgentWorkloadRuntime(HttpClient client,HttpClient? downloadClient=null):IWorkloadRuntime
{
    public async Task Prepare(Workload[] workloads)=>await Ensure(await client.PostAsJsonAsync("/workloads/prepare",workloads));
    public Task<RuntimeObservation> Observe()=>Observe(default);
    public async Task<RuntimeObservation> Observe(CancellationToken stop)=>await client.GetFromJsonAsync<RuntimeObservation>("/workloads",stop) ?? throw new IOException();
    public async Task<RuntimeObservation> ObserveForDisplay(CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/workloads");
        request.Headers.Add("X-Xur-GPU-Inventory", "snapshot");
        using var response = await client.SendAsync(request, stop);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<RuntimeObservation>(stop) ?? throw new IOException();
    }
    public async Task<RuntimeInstance> Start(Workload w)
    {
        var startClient=w.Recipe.Engine=="QEngine"?downloadClient??client:client;
        using var r=await startClient.PostAsJsonAsync("/workloads/start",new RuntimeStart(w));
        await Ensure(r);return (await r.Content.ReadFromJsonAsync<RuntimeInstance>())!;
    }
    public async Task Stop(RuntimeStop request)=>await Ensure(await client.PostAsJsonAsync("/workloads/stop",request));
    static async Task Ensure(HttpResponseMessage r)
    {if(!r.IsSuccessStatusCode)
        {
            var text=await r.Content.ReadAsStringAsync();
            try {using var doc=System.Text.Json.JsonDocument.Parse(text);text=doc.RootElement.GetProperty("error").GetString() ?? text;}catch(System.Text.Json.JsonException){}catch(KeyNotFoundException){}
            if(string.IsNullOrWhiteSpace(text))text=$"Agent request {r.RequestMessage?.RequestUri?.AbsolutePath ?? "(unknown operation)"} failed (HTTP {(int)r.StatusCode}). Open Diagnostics for the agent error, then resume after resolving it.";
            throw new InvalidOperationException(text);
        }}
}
public sealed class LocalWorkloadGateway(HttpClient client):IWorkloadGateway
{
    public event Action? Changed;
    public async Task Drain(string id)
    {using var r=await client.PostAsJsonAsync("/drain",new {id});Changed?.Invoke();if(!r.IsSuccessStatusCode)throw new InvalidOperationException("Active requests have not finished draining. Resume after they finish.");}
    public async Task Publish(BackendRoute[] routes)
    {using var r=await client.PostAsJsonAsync("/routes",routes);r.EnsureSuccessStatusCode();Changed?.Invoke();}
}
