using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Xur.Domain;
namespace Xur.Agent;

public sealed class GpuPower
{
    readonly string directory,sys;
    readonly Func<Task<GpuDevice[]>> inventory;
    readonly Func<string,string[],int,Task<ProcessResult>> run;
    readonly bool useNvml;
    readonly SemaphoreSlim gate=new(1,1);
    readonly Dictionary<string,string> errors=[];
    Dictionary<string,double?> saved=[];
    string? configurationError;
    record Probe(GpuPowerCard Card,string? CapPath,GpuDevice Device);
    public GpuPower(string directory="/var/lib/xur",string sys="/sys",Func<Task<GpuDevice[]>>? inventory=null,Func<string,string[],int,Task<ProcessResult>>? run=null)
    {
        useNvml = run == null;
        this.directory=directory;this.sys=sys;this.inventory=inventory??(()=>GpuInventory.Observe());this.run=run??((exe,args,timeout)=>Processes.Run(exe,args,timeout));
        var path=Path.Combine(directory,"gpu-power.json");
        try{if(File.Exists(path))saved=JsonSerializer.Deserialize<Dictionary<string,double?>>(File.ReadAllText(path))??[];}
        catch(Exception e) when(e is JsonException or IOException or UnauthorizedAccessException){configurationError="Saved GPU power settings could not be read. Restore gpu-power.json before changing limits.";}
    }
    static double? Number(string value)=>double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var n)&&double.IsFinite(n)&&n>=0?n:null;
    static string Read(string path){try{return File.ReadAllText(path).Trim();}catch{return "";}}
    async Task<Probe> Observe(GpuDevice g)
    {
        string id=g.Vendor+":"+g.Pci, message="This driver does not expose an adjustable GPU power limit.";
        double? current=null,min=null,max=null,normal=null;string? cap=null;bool intelSustained=false;
        try
        {
            if(g.Vendor=="NVIDIA" && useNvml && Nvml.Shared.PowerLimits(g) is { } limits)
            {
                id="NVIDIA:"+limits.Uuid;
                current=limits.Current;normal=limits.Default;min=limits.Min;max=limits.Max;
            }
            else if(g.Vendor=="NVIDIA")
            {
                var r=await run("nvidia-smi",["--id="+g.Pci,"--query-gpu=uuid,power.limit,power.default_limit,power.min_limit,power.max_limit","--format=csv,noheader,nounits"],10);
                var rows=r.StandardOutput.Trim().Split('\n');var f=rows[0].Split(',',StringSplitOptions.TrimEntries);
                if(r.ExitCode==0 && rows.Length==1 && f.Length==5 && f[0].StartsWith("GPU-",StringComparison.Ordinal))
                {id="NVIDIA:"+f[0];current=Number(f[1]);normal=Number(f[2]);min=Number(f[3]);max=Number(f[4]);}
            }
            else if(g.Vendor is "AMD" or "Intel" && Regex.IsMatch(g.Pci,@"^[0-9a-f]{4}:[0-9a-f]{2}:[0-9a-f]{2}\.[0-7]$"))
            {
                var device=sys+"/bus/pci/devices/"+g.Pci;
                var unique=Read(device+"/unique_id");if(unique.TrimStart('0','x').Length==0)unique="";
                id=g.Vendor+":"+(unique.Length>0?unique:g.Pci+":"+Read(device+"/vendor")+":"+Read(device+"/device"));
                // Only GPU-local hwmon caps. Never substitute CPU/package RAPL
                // controls for an integrated GPU that has no independent cap.
                var sensors=Directory.Exists(device+"/hwmon")?Directory.GetDirectories(device+"/hwmon"):[];
                var field=g.Vendor=="Intel"?"power1_max":"power1_cap";
                var matches=sensors.Where(p=>(g.Vendor=="AMD"?Read(p+"/name")=="amdgpu":Read(p+"/name") is "i915" or "xe") && File.Exists(p+"/"+field)).ToArray();
                if(matches.Length==1)
                {
                    var p=matches[0];cap=p+"/"+field;
                    double? Watts(string field)=>Number(Read(p+"/"+field))/1000000;
                    current=Watts(field);
                    if(g.Vendor=="Intel")
                    {
                        // Intel's PL1 sustained limit is power1_max. power1_cap
                        // is a separate burst limit on xe and must not be used.
                        intelSustained=true;normal=Watts("power1_rated_max");max=normal;
                    }
                    else {min=Watts("power1_cap_min");max=Watts("power1_cap_max");normal=Watts("power1_cap_default");}
                    // Missing bounds/default remain unavailable instead of guessed.
                    if((File.GetUnixFileMode(cap)&UnixFileMode.UserWrite)==0)cap=null;
                }
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception or OperationCanceledException){message="Could not read the driver's power controls.";}
        bool supported=current!=null&&(min!=null||intelSustained)&&max!=null&&normal!=null&&max>0&&(min??0)<=max&&normal>=(min??0)&&normal<=max&&(g.Vendor=="NVIDIA"||cap!=null);
        return new(new(g.Pci,id,g.DisplayName,g.Vendor,current,min,max,normal,saved.TryGetValue(id,out var wanted)?wanted:null,supported&&configurationError==null,configurationError??errors.GetValueOrDefault(id)??(supported?(intelSustained?"Sustained limit (PL1). Xur caps it at the card’s rated default; the driver validates lower values.":null):message),saved.ContainsKey(id),g.Name),cap,g);
    }
    async Task<Probe[]> Probes(GpuDevice[]? displayInventory=null)
    {
        var result=new List<Probe>();foreach(var gpu in displayInventory??await inventory())result.Add(await Observe(gpu));
        var duplicates=result.GroupBy(p=>p.Card.Identity).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet();
        return result.Select(p=>duplicates.Contains(p.Card.Identity)?p with{Card=p.Card with{CanChange=false,Message="Duplicate GPU identity; power changes are disabled."}}:p).ToArray();
    }
    public async Task<GpuPowerSnapshot> Status(GpuDevice[]? displayInventory=null)
    {await gate.WaitAsync();try{return new((await Probes(displayInventory)).Select(p=>p.Card).ToArray());}finally{gate.Release();}}
    static void Validate(Probe p,double watts)
    {if(!p.Card.CanChange||!double.IsFinite(watts)||watts<=0||watts<(p.Card.MinimumWatts??1)||watts>p.Card.MaximumWatts)throw new InvalidOperationException("Choose a power limit within the driver's supported range.");}
    async Task Apply(Probe p,double watts)
    {
        Validate(p,watts);
        if(p.Card.Vendor=="NVIDIA")
        {
            var uuid=p.Card.Identity["NVIDIA:".Length..];
            var r=await run("nvidia-smi",["--id="+uuid,"--power-limit="+watts.ToString(CultureInfo.InvariantCulture)],10);
            if(r.ExitCode!=0)throw new InvalidOperationException("The NVIDIA driver rejected the power limit.");
        }
        else await File.WriteAllTextAsync(p.CapPath!,Math.Round(watts*1000000).ToString(CultureInfo.InvariantCulture));
        var after=await Observe(p.Device);
        if(after.Card.Identity!=p.Card.Identity||after.Card.CurrentWatts is not {} actual||Math.Abs(actual-watts)>.1)throw new InvalidOperationException("The driver did not confirm the requested power limit.");
    }
    public async Task Set(GpuPowerRequest request)
    {
        await gate.WaitAsync();try
        {
            if(configurationError!=null)throw new InvalidOperationException(configurationError);
            var probes=await Probes();
            var p=probes.SingleOrDefault(p=>p.Card.Pci==request.Pci&&p.Card.Identity==request.Identity)??throw new InvalidOperationException("GPU identity changed. Refresh the page.");
            if(!p.Card.CanChange)throw new InvalidOperationException("This GPU's power limit cannot be changed. Refresh the page.");
            var targets=request.SameType?probes.Where(x=>x.Card.CanChange&&x.Card.Vendor==p.Card.Vendor&&x.Card.Model==p.Card.Model).ToArray():[p];
            // Check every card before saving or applying any part of a type change.
            double Watts(Probe target)=>request.Watts??target.Card.DefaultWatts??throw new InvalidOperationException("The default power limit is unavailable.");
            foreach(var target in targets)Validate(target,Watts(target));
            var next=new Dictionary<string,double?>(saved);
            foreach(var target in targets)next[target.Card.Identity]=request.Watts;
            // Write the durable intent first. A crash is recovered by the next
            // reconciliation; driver errors remain visible and are retried.
            Directory.CreateDirectory(directory);var path=Path.Combine(directory,"gpu-power.json");
            using(var f=new FileStream(path+".tmp",FileMode.Create,FileAccess.Write)){JsonSerializer.Serialize(f,next);f.Flush(true);}
            File.SetUnixFileMode(path+".tmp",UnixFileMode.UserRead|UnixFileMode.UserWrite);File.Move(path+".tmp",path,true);saved=next;
            var failures=new List<string>();
            foreach(var target in targets)
            {
                try{await Apply(target,Watts(target));errors.Remove(target.Card.Identity);}
                catch(Exception e) when(e is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    errors[target.Card.Identity]="Saved, but the driver has not applied the limit. Check the GPU and try again.";
                    if(!request.SameType)throw;
                    failures.Add(target.Card.Name+" ("+target.Card.Pci+")");
                }
            }
            if(failures.Count>0)throw new InvalidOperationException($"Settings saved for {targets.Length} GPUs, but {failures.Count} could not apply the limit: {string.Join(", ",failures)}. Xur will retry.");
        }finally{gate.Release();}
    }
    public async Task Reconcile()
    {
        await gate.WaitAsync();try
        {
            if(saved.Count==0)return;
            foreach(var p in await Probes())if(saved.TryGetValue(p.Card.Identity,out var desired))
            {
                try{var watts=desired??p.Card.DefaultWatts??throw new InvalidOperationException("Default limit unavailable");Validate(p,watts);if(p.Card.CurrentWatts is not {} actual||Math.Abs(actual-watts)>.1)await Apply(p,watts);errors.Remove(p.Card.Identity);}
                catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException){errors[p.Card.Identity]="Saved limit could not be restored. Check the driver and supported range.";}
            }
        }finally{gate.Release();}
    }
    public async Task Run(CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try{await Reconcile();}catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException){}
            try{await Task.Delay(TimeSpan.FromSeconds(30),stop);}catch(OperationCanceledException){break;}
        }
    }
}
