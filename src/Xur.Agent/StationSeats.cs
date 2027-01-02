using System.Text.Json;
using System.Text.RegularExpressions;
using Xur.Domain;
namespace Xur.Agent;

// One intent document covers the complete profile, including stations whose
// startup failed. Their peripherals remain reserved instead of leaking to primary.
public static class StationSeats
{
    const string Intent="/var/lib/xur/station-seats.json",Root="/run/xur/seats",Rules="/run/udev/rules.d/72-xur-seats.rules";
    static readonly SemaphoreSlim gate=new(1,1);
    static readonly Dictionary<string,string> applied=new();
    static readonly Dictionary<string,long> audioChecked=new();
    static volatile MoonlightPad[] moonlightPads=[];
    internal static MoonlightPad[] MoonlightPads=>moonlightPads;
    record Session(Workload Workload,int Uid,string[] Graphics);
    public static string Seat(string id)=>"seat-xur-"+Canonical.Hash(id)[..12];
    public static string Physical(string id)=>"xur/"+Seat(id);
    public static bool Registered(string id)=>File.Exists(Root+"/"+id+".json");
    internal static HostAccount? RegisteredAccount(Workload w,string root=Root,Func<string,HostAccount?>? lookup=null)
    {
        Session? session;
        try { session=JsonSerializer.Deserialize<Session>(File.ReadAllText(Path.Combine(root,w.Id+".json"))); }
        catch(FileNotFoundException){return null;}
        catch(DirectoryNotFoundException){return null;}
        var user=StationAccounts.Username(w);
        if(session?.Workload.Id!=w.Id || session.Workload.Recipe.Kind!=w.Recipe.Kind ||
            StationAccounts.Username(session.Workload)!=user || session.Uid is <1000 or >=65534)
            throw new InvalidOperationException("Display seat ownership changed. Stop was blocked.");
        var account=(lookup??HostAccount.Find)(user);
        if(account is {} identity && identity.Uid!=session.Uid)
            throw new InvalidOperationException("Display user identity changed. Stop was blocked.");
        return account;
    }
    internal static Workload[] ProfileSeats()=>File.Exists(Intent)?JsonSerializer.Deserialize<Workload[]>(File.ReadAllText(Intent))!:[];
    static Session[] Sessions(string pattern="*.json")
    {
        var result=new List<Session>();
        if(Directory.Exists(Root))foreach(var path in Directory.GetFiles(Root,pattern))
            try{result.Add(JsonSerializer.Deserialize<Session>(File.ReadAllText(path))!);}
            catch(FileNotFoundException){ /* A session finished during observation. */ }
        return result.ToArray();
    }
    // A console session's registration in /run is its only receipt. Never add
    // it to the persistent profile intent, even when the agent restarts.
    internal static Workload[] ConsoleClients()=>Sessions("thin-client-*.json").Select(s=>s.Workload)
        .Where(w=>ThinClients.Reserved(w.Id)).ToArray();
    static Workload[] Intentions()=>[..ProfileSeats(),..ConsoleClients()];
    public static ProfileSwitcherSession? SwitcherSession(int uid)
    {
        var own=Sessions().Where(s=>s.Uid==uid).ToArray();
        if(uid<1000 || own.Length!=1 || own[0].Workload.Recipe.Kind!="Workstation")return null;
        var station=own[0];return new(uid,StationAccounts.Username(station.Workload),station.Workload.Id,Seat(station.Workload.Id));
    }
    public static Dictionary<string,string> DisplayOwners()=>Intentions().Where(w=>w.Recipe.Kind=="Workstation" || w.Recipe.IsStreamingClient && Registered(w.Id))
        .SelectMany(w=>w.Gpus.Select(gpu=>(gpu,w.Id))).GroupBy(p=>p.gpu).ToDictionary(g=>g.Key,g=>g.First().Id);
    internal static async Task<Workload[]> Clients(CancellationToken stop)
    {
        await gate.WaitAsync(stop);
        try{return Sessions().Select(s=>s.Workload).Where(w=>w.Recipe.IsStreamingClient).ToArray();}
        finally{gate.Release();}
    }
    static async Task Run(string exe,string[] args)
    {var r=await Processes.Run(exe,args,30);if(r.ExitCode!=0)throw new InvalidOperationException("Workstation seat configuration failed: "+exe+". "+Redaction.Logs(r.Output));}
    static void Save<T>(string file,T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        using(var stream=new FileStream(file+".tmp",new FileStreamOptions{Mode=FileMode.Create,Access=FileAccess.Write,UnixCreateMode=(UnixFileMode)384}))
        {JsonSerializer.Serialize(stream,value);stream.Flush(true);}
        File.Move(file+".tmp",file,true);
    }
    public static async Task SetIntent(Workload[] workloads)
    {
        StationDevicePolicy.Validate(workloads);
        await gate.WaitAsync();try
        {
            if(workloads.Length==0&&!File.Exists(Intent)&&Sessions().Length==0)return;
            var clients=ConsoleClients();
            ThinClients.CheckProfile(workloads,clients);
            if(clients.Length>0 && workloads.Length>0)
                ThinClients.CheckHandoff([..ProfileSeats(),..clients],[..workloads,..clients],
                    StationDeviceInventoryReader.Read(await GpuInventory.Observe(probeRuntime:false)),protectClientsOnly:true);
            MarkControllers(workloads);Save(Intent,workloads);await ReconcileLocked();
        }finally{gate.Release();}
    }
    public static async Task Register(Workload w,GpuDevice gpu,int uid)
    {
        await gate.WaitAsync();try
        {
            var desired=ProfileSeats();
            if(ThinClients.Reserved(w.Id))
            {
                var existing=Intentions();
                var inventory=StationDeviceInventoryReader.Read(await GpuInventory.Observe(probeRuntime:false));
                CheckClientDevices(existing,w,inventory);
            }
            else if(!desired.Any(s=>s.Id==w.Id))
            {
                desired=[..desired,w];StationDevicePolicy.Validate(desired);ThinClients.CheckProfile(desired,ConsoleClients());
                MarkControllers(desired);Save(Intent,desired);
            }
            var graphics=StationDeviceAccess.Nodes(gpu).Concat(gpu.Vendor=="NVIDIA"?await NvidiaDevice.WorkstationNodes(gpu):[]).Distinct().ToArray();
            Save(Root+"/"+w.Id+".json",new Session(w,uid,graphics));
            await ReconcileLocked();
        }finally{gate.Release();}
    }
    internal static Workload AssignClientDevices(Workload[] existing,Workload client,StationDeviceInventory inventory,bool seatOnly)
    {
        // A named secondary can boot first with just its explicit devices.
        // The primary can then claim the remaining input without a handoff.
        if(!seatOnly && existing.All(w=>ThinClients.Reserved(w.Id) && w.Devices?.Primary!=true))
            client=client with {Devices=(client.Devices??new()) with {Primary=true}};
        CheckClientDevices(existing,client,inventory);
        return client;
    }
    internal static void CheckClientDevices(Workload[] existing,Workload client,StationDeviceInventory inventory)
    {
        if(existing.Any(w=>w.Id==client.Id||w.Gpus.Intersect(client.Gpus).Any()))
            throw new InvalidOperationException("The selected display is already in use.");
        var after=ThinClients.CheckHandoff(existing,[..existing,client],inventory,protectClientsOnly:false);
        var allocation=after.Single(a=>a.WorkloadId==client.Id);
        if(allocation.Problems.FirstOrDefault(p=>!p.Contains("disconnected")) is {} problem)
            throw new InvalidOperationException(problem);
        if(!allocation.Primary && !inventory.Devices.Any(d=>d.Kind=="Input" && allocation.Nodes.Contains(d.Node)))
            throw new InvalidOperationException("Connect a controller or keyboard assigned to this seat. Another session needs unassigned input.");
    }
    public static async Task Remove(string id)
    {
        await gate.WaitAsync();try
        {
            FileCleanup.DeleteIfPresent(Root+"/"+id+".json");FileCleanup.DeleteIfPresent(Root+"/"+id+".status");applied.Remove(id);audioChecked.Remove(id);
            await new StationDeviceAccess(root:"/var/lib/xur/station-peripheral-access").Revoke(id);
            await ReconcileLocked();
        }finally{gate.Release();}
    }
    public static StationDeviceAllocation[] Status()
    {
        var result=new List<StationDeviceAllocation>();
        if(Directory.Exists(Root))foreach(var path in Directory.GetFiles(Root,"*.status"))
            try{result.Add(JsonSerializer.Deserialize<StationDeviceAllocation>(File.ReadAllText(path))!);}
            catch(FileNotFoundException){/* A concurrent stop removed this station. */}
        return result.ToArray();
    }
    public static async Task Watch(CancellationToken token)
    {
        while(!token.IsCancellationRequested)
        {
            try{await gate.WaitAsync(token);try{await ReconcileLocked();}finally{gate.Release();}}
            catch(OperationCanceledException){break;}
            catch(Exception e){Console.Error.WriteLine("Workstation peripheral reconciliation: "+Redaction.Logs(e.Message));}
            try{await Task.Delay(2000,token);}catch(OperationCanceledException){break;}
        }
    }
    static string? DevicePath(string node)
    {
        var name=Path.GetFileName(node);var subsystem=node.StartsWith("/dev/dri/")?"drm":node.StartsWith("/dev/snd/")?"sound":node.StartsWith("/dev/input/")?"input":node.StartsWith("/dev/hidraw")?"hidraw":null;
        if(subsystem==null)return null;var real=SysfsPaths.Resolve("/sys/class/"+subsystem+"/"+name);
        return real.StartsWith("/sys/devices/")?real[4..]:null;
    }
    public static string RulesText(Workload[] desired,GpuDevice[] gpus,StationDeviceInventory inventory,StationDeviceAllocation[] allocations,Func<string,string?> resolve)
    {
        if(desired.Length==0)return "# No Xur workstation allocations\n";
        var lines=new List<string>{"# Generated from Xur workstation identities. Unclaimed devices wait for reconciliation.","SUBSYSTEM==\"input\", ENV{ID_SEAT}=\"seat-xur-unassigned\"","SUBSYSTEM==\"hidraw\", ENV{ID_SEAT}=\"seat-xur-unassigned\"","SUBSYSTEM==\"sound\", ENV{ID_SEAT}=\"seat-xur-unassigned\""};
        void Device(string node,string seat)
        {
            var path=resolve(node);if(path==null)return;
            if(!Regex.IsMatch(path,@"^/devices/[a-zA-Z0-9_./:+-]+$"))throw new InvalidOperationException("Invalid peripheral sysfs path.");
            lines.Add("DEVPATH==\""+path+"\", ENV{ID_SEAT}:=\""+seat+"\", TAG+=\"seat\", TAG+=\"uaccess\"");
            // libinput reads the event node's seat, but logind verifies access
            // against its inputN parent. Both must belong to the same station.
            var input=Regex.Match(path,@"^(.*/input\d+)/(?:event|js)\d+$");
            if(node.StartsWith("/dev/input/")&&input.Success)
                lines.Add("DEVPATH==\""+input.Groups[1].Value+"\", ENV{ID_SEAT}:=\""+seat+"\", TAG+=\"seat\", TAG+=\"uaccess\"");
        }
        foreach(var w in desired)
        {
            var seat=Seat(w.Id);
            lines.Add("SUBSYSTEM==\"input\", ATTRS{phys}==\""+Physical(w.Id)+"*\", ENV{ID_SEAT}:=\""+seat+"\", TAG+=\"seat\", TAG+=\"uaccess\"");
            lines.Add("SUBSYSTEM==\"hidraw\", ATTRS{phys}==\""+Physical(w.Id)+"*\", ENV{ID_SEAT}:=\""+seat+"\", TAG+=\"seat\", TAG+=\"uaccess\"");
            foreach(var gpu in gpus.Where(g=>w.Gpus.Contains(g.Pci)))foreach(var node in (gpu.Cards??[]).Concat(gpu.Nodes))Device(node,seat);
            foreach(var node in allocations.Single(a=>a.WorkloadId==w.Id).Nodes){Device(node,seat);var card=Regex.Match(node,@"^/dev/snd/(?:control|pcm|hw|midi)C(\d+)");if(card.Success)Device("/dev/snd/card"+card.Groups[1].Value,seat);}
        }
        return string.Join('\n',lines.Distinct())+"\n";
    }
    static void MarkControllers(Workload[] workloads)
    {
        if(workloads.Any(w=>w.Devices?.Controllers is {Length:>0}))Save("/var/lib/xur/controller-assignments-v1",true);
    }
    static async Task ReconcileLocked()
    {
        // Publish only fully applied controller assignments. Readers must
        // drop stale handles if seat reconciliation fails.
        try{moonlightPads=await ApplySeats();}
        catch{moonlightPads=[];throw;}
    }
    static async Task<MoonlightPad[]> ApplySeats()
    {
        var sessions=Sessions();var desired=Intentions();
        // After the last session stops, return physical devices to normal host policy.
        if(sessions.Length==0)
        {
            if(File.Exists(Rules))
            {
                // udev retains properties in its database after a rule disappears.
                await File.WriteAllTextAsync(Rules,"ENV{ID_SEAT}==\"seat-xur-*\", ENV{ID_SEAT}=\"\"\n");
                await ReloadDevices();FileCleanup.DeleteIfPresent(Rules);await Run("udevadm",["control","--reload"]);
            }
            return [];
        }
        var gpus=await GpuInventory.Observe(probeRuntime:false);var inventory=StationDeviceInventoryReader.Read(gpus);inventory=inventory with {Devices=inventory.Devices.Select(d=>d.Station==null?d:d with{Station=desired.SingleOrDefault(w=>(Physical(w.Id)==d.Station||d.Station.StartsWith(Physical(w.Id)+"/")))?.Id??"unassigned"}).ToArray()};var allocations=StationDevicePolicy.Plan(desired,inventory);
        var pads=new List<MoonlightPad>();
        foreach(var session in sessions)
        {
            var allocation=allocations.SingleOrDefault(a=>a.WorkloadId==session.Workload.Id);
            try
            {
            var nodes=allocation?.Nodes??[];
            var identities=nodes.Select(StationDeviceAccess.Identity).ToArray();
            var signature=Canonical.Hash(new{session.Graphics,session.Uid,nodes,identities,allocation?.Audio});
            if(applied.GetValueOrDefault(session.Workload.Id)!=signature)
            {
                audioChecked.Remove(session.Workload.Id);
                await ApplyBoundary(session,session.Graphics.Concat(nodes).Distinct().ToArray());
                await new StationDeviceAccess(root:"/var/lib/xur/station-peripheral-access").SetNodes(session.Workload.Id,session.Uid,nodes);
                applied[session.Workload.Id]=signature;
            }
            pads.AddRange(MoonlightPad.Assigned(session.Workload,inventory,nodes,identities));
            }
            catch(Exception error) when(error is InvalidOperationException or IOException or UnauthorizedAccessException)
            {
                applied.Remove(session.Workload.Id);
                var problem="Peripheral assignment failed: "+Redaction.Logs(error.Message);
                try
                {
                    await ApplyBoundary(session,session.Graphics);
                    await new StationDeviceAccess(root:"/var/lib/xur/station-peripheral-access").Revoke(session.Workload.Id);
                }
                catch(Exception cleanup) {problem+="; device access cleanup failed: "+Redaction.Logs(cleanup.Message);}
                allocation=(allocation??new StationDeviceAllocation(session.Workload.Id,false,[],[],[],[])) with{Nodes=[],Audio=[],Problems=[..allocation?.Problems??[],problem]};
                allocations=allocations.Select(a=>a.WorkloadId==session.Workload.Id?allocation:a).ToArray();
            }
            Save(Root+"/"+session.Workload.Id+".status",allocation??new StationDeviceAllocation(session.Workload.Id,false,[],[],[],["Workstation no longer belongs to the selected profile."]));
            await AudioDefault(session,allocation?.Audio??[],inventory);
        }
        var rules=RulesText(desired,gpus,inventory,allocations,DevicePath);
        if(!File.Exists(Rules)||File.ReadAllText(Rules)!=rules){Directory.CreateDirectory(Path.GetDirectoryName(Rules)!);await File.WriteAllTextAsync(Rules,rules);await ReloadDevices();}
        return pads.ToArray();
    }
    static async Task ApplyBoundary(Session session,string[] nodes)
    {
        var unit="user-"+session.Uid+".slice";
        var folder="/run/systemd/system/"+unit+".d";Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(folder+"/50-xur.conf","[Slice]\nDevicePolicy=closed\nDeviceAllow=\n"+string.Join('\n',nodes.Select(d=>"DeviceAllow="+d+" rw"))+"\n");
        await Run("systemctl",["daemon-reload"]);
        if(await SystemServices.Active(unit))
        {
            await Run("systemctl",["set-property","--runtime",unit,"DevicePolicy=closed","DeviceAllow="]);
            foreach(var node in nodes)await Run("systemctl",["set-property","--runtime",unit,"DeviceAllow="+node+" rw"]);
        }
    }
    static async Task ReloadDevices()
    {
        await Run("udevadm",["control","--reload"]);
        foreach(var subsystem in new[]{"drm","input","sound","hidraw"})await Run("udevadm",["trigger","--action=change","--subsystem-match="+subsystem]);
        await Run("udevadm",["settle","--timeout=10"]);
    }
    static async Task AudioDefault(Session session,string[] audio,StationDeviceInventory inventory)
    {
        var cards=audio.Select(p=>Regex.Match(p,@"^/dev/snd/(?:control|pcm|hw|midi)C(\d+)")).Where(m=>m.Success).Select(m=>m.Groups[1].Value).ToHashSet();
        if(cards.Count==0)return;
        if(audioChecked.TryGetValue(session.Workload.Id,out var last) && Environment.TickCount64-last<30000)return;
        string[] Args(params string[] args)=>["-u",StationAccounts.Username(session.Workload),"--","env","XDG_RUNTIME_DIR=/run/user/"+session.Uid,"pactl",..args];
        var sinks=await Processes.Run("runuser",Args("--format=json","list","sinks"),5);if(sinks.ExitCode!=0)return;
        try
        {
            using var doc=JsonDocument.Parse(sinks.Output);
            int Priority(JsonElement sink)
            {
                var card=sink.GetProperty("properties").GetProperty("alsa.card").ToString();
                var device=inventory.Devices.FirstOrDefault(d=>audio.Contains(d.Node)&&Regex.IsMatch(d.Node,@"^/dev/snd/(?:control|pcm|hw|midi)C"+card+@"(?:D|$)"));
                return device?.UsbId!=null?0:device?.Gpu!=null?1:2;
            }
            var allowed=doc.RootElement.EnumerateArray().Where(s=>!s.TryGetProperty("ports",out var ports)||ports.ValueKind!=JsonValueKind.Array||!ports.EnumerateArray().Any()||ports.EnumerateArray().Any(p=>!p.TryGetProperty("availability",out var a)||a.GetString() is not ("not available" or "no"))).Where(s=>s.TryGetProperty("properties",out var p)&&p.TryGetProperty("alsa.card",out var c)&&cards.Contains(c.ToString())).OrderBy(Priority).Select(s=>(Name:s.GetProperty("name").GetString()!,Rank:Priority(s))).ToArray();
            if(allowed.Length==0)return;
            var current=await Processes.Run("runuser",Args("get-default-sink"),5);
            if(!allowed.Any(s=>s.Name==current.StandardOutput.Trim()&&s.Rank==allowed[0].Rank) &&
               (await Processes.Run("runuser",Args("set-default-sink",allowed[0].Name),5)).ExitCode!=0)return;
            audioChecked[session.Workload.Id]=Environment.TickCount64;
        }catch(JsonException){}
    }
}
