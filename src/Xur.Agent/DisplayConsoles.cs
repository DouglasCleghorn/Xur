using System.Text.Json;
using Xur.Domain;
namespace Xur.Agent;

// Independent 2D consoles on unassigned cards. Only the selected card's console
// is released for a desktop; compute allocations retain their display console.
public sealed class DisplayConsoles(string directory,string runDirectory,
    Func<string,string[],int,Task<ProcessResult>>? runner=null,Func<Task<GpuDevice[]>>? observer=null,
    string? runtimePath=null,string sysRoot="/sys",TimeProvider? clock=null)
{
    readonly SemaphoreSlim gate=new(1,1);
    readonly HashSet<string> handingOff=[];
    public string? Error {get;private set;}
    readonly StartupDisplayRecovery startupRecovery=new(runDirectory,clock);
    string? lastRecovery;
    public string? LastRecovery=>lastRecovery??startupRecovery.LastAttempt;
    static string Unit(string pci)=>"xur-console-"+Canonical.Hash(pci)[..16]+".service";
    static string RuntimePath=>Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"console"));
    readonly TimeProvider time=clock??TimeProvider.System;
    readonly Dictionary<string,(long Started,TimeSpan Delay,int Attempts,long? HealthySince)> recovery=[];
    string Fault(string pci)=>Path.Combine(runDirectory,"console-fault-"+Canonical.Hash(pci)[..16]);
    string SafePower(string pci)=>Path.Combine(runDirectory,"console-safe-power-"+Canonical.Hash(pci)[..16]);
    Task<ProcessResult> RunProcess(string exe,string[] args,int seconds)=>runner?.Invoke(exe,args,seconds)??Processes.Run(exe,args,seconds);
    static string Read(string file){try{return File.ReadAllText(file).Trim();}catch(IOException){return "";}catch(UnauthorizedAccessException){return "";}}
    public static string OutputSignature(string card,IEnumerable<string> displays,string sysRoot="/sys")=>Canonical.Hash(
        displays.Where(d=>d.StartsWith(Path.GetFileName(card)+"-",StringComparison.Ordinal)).Order().Select(d=>new{
            Connector=d,Modes=Read(Path.Combine(sysRoot,"class/drm",d,"modes")),
            Edid=ReadEdid(Path.Combine(sysRoot,"class/drm",d,"edid"))}).ToArray());
    static string ReadEdid(string file){try{return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(file)));}catch(IOException){return "";}catch(UnauthorizedAccessException){return "";}}
    bool NeedsRecovery(GpuDevice gpu,string card)
    {
        var now=time.GetTimestamp();
        var outputs=(gpu.Displays??[]).Where(d=>d.StartsWith(Path.GetFileName(card)+"-",StringComparison.Ordinal)
            && !File.Exists(DisplayPower.SleepMarker(runDirectory,d))).ToArray();
        if(outputs.Length==0){recovery.Remove(gpu.Pci);return false;}
        if(!File.Exists(Fault(gpu.Pci)) && !outputs.Any(d=>Read(Path.Combine(sysRoot,"class/drm",d,"enabled"))=="disabled" || Read(Path.Combine(sysRoot,"class/drm",d,"dpms")) is "Off" or "Standby" or "Suspend"))
        {
            // A restarted renderer needs time to report a stall. Briefly healthy
            // sysfs flags must not replenish its restart budget indefinitely.
            if(recovery.TryGetValue(gpu.Pci,out var healthy))
            {
                if(healthy.Attempts==0 || (healthy.HealthySince is long since && time.GetElapsedTime(since,now)>=TimeSpan.FromSeconds(60)))recovery.Remove(gpu.Pci);
                else recovery[gpu.Pci]=healthy with{HealthySince=healthy.HealthySince??now};
            }
            return false;
        }
        if(!recovery.TryGetValue(gpu.Pci,out var state)){recovery[gpu.Pci]=(now,TimeSpan.FromSeconds(15),0,null);return false;}
        recovery[gpu.Pci]=state with{HealthySince=null};
        if(state.Attempts>=3){Error="A connected display is still inactive after console recovery. Check display diagnostics.";return false;}
        if(time.GetElapsedTime(state.Started,now)<state.Delay)return false;
        recovery[gpu.Pci]=(now,TimeSpan.FromSeconds(30),state.Attempts+1,null);return true;
    }
    internal static IEnumerable<(int Width, int Height)> ModeSizes(IEnumerable<string> modes) =>
        modes.Select(mode =>
        {
            var m = System.Text.RegularExpressions.Regex.Match(mode, @"^(\d+)x(\d+)$");
            return m.Success && int.TryParse(m.Groups[1].Value, out var w) && int.TryParse(m.Groups[2].Value, out var h)
                ? (w, h) : (0, 0);
        });

    // Scale 8x16 Unifont cells in whole steps. Keep at least 120x33 cells
    // when enlarging the text, including on the smallest cloned output.
    public static int FontSize(IEnumerable<string> modes) => ModeSizes(modes)
        .Select(size => 16 * Math.Clamp(Math.Min(size.Width / (8 * 120), size.Height / (16 * 33)), 1, 8))
        .DefaultIfEmpty(16).Min();
    public static int DisplayFontSize(string card,IEnumerable<string> displays,string sysRoot="/sys") =>
        FontSize(PreferredModes(card, displays, sysRoot));
    internal static IEnumerable<string> PreferredModes(string card,IEnumerable<string> displays,string sysRoot)
    {
        var modes=new List<string>();
        foreach(var display in displays.Where(d=>d.StartsWith(Path.GetFileName(card)+"-",StringComparison.Ordinal)))
        {
            try{modes.Add(File.ReadLines(Path.Combine(sysRoot,"class/drm",display,"modes")).FirstOrDefault()??"");}
            catch(IOException){modes.Add("");}catch(UnauthorizedAccessException){modes.Add("");}
        }
        return modes;
    }
    async Task<HashSet<string>> DesktopCards()
    {
        var result=new HashSet<string>(handingOff);
        result.UnionWith(StationSeats.ConsoleClients().SelectMany(w=>w.Gpus));
        if(Directory.Exists(directory))foreach(var p in Directory.GetFiles(directory,"*.json"))
        {
            Workload? w;try{w=JsonSerializer.Deserialize<Workload>(await File.ReadAllTextAsync(p));}catch{continue;}
            if(w?.Recipe.UsesSeat!=true)continue;
            var unit=w.Recipe.IsStreamingClient?StreamingClientRuntime.Unit(w):"xur-station-"+w.Id+".service";
            var state=await SystemServices.State(unit,runner);
            if(state is "active" or "activating" or "deactivating")foreach(var pci in w.Gpus)result.Add(pci);
        }
        return result;
    }
    public async Task Release(string pci)
    {
        await gate.WaitAsync();try
        {
            handingOff.Add(pci);
            var r=await RunProcess("systemctl",["stop",Unit(pci)],20);
            var state=await SystemServices.State(Unit(pci),runner);
            if(state is not ("inactive" or "failed" or ""))throw new InvalidOperationException("The display console has not released the selected GPU.");
        }finally{gate.Release();}
    }
    public async Task FinishHandoff(string pci)
    {await gate.WaitAsync();try{handingOff.Remove(pci);}finally{gate.Release();}await Refresh();}
    public async Task Refresh()
    {
        await gate.WaitAsync();try
        {
            Error=null;
            var root=runtimePath??RuntimePath;
            if(!File.Exists(root+"/kmscon")||!File.Exists(root+"/client")){Error="Display console runtime is missing.";return;}
            Directory.CreateDirectory(runDirectory);
            var gpus=observer!=null?await observer():await GpuInventory.Observe(probeRuntime:false);var desktops=await DesktopCards();
            var wanted=gpus.Where(g=>!desktops.Contains(g.Pci)&&(g.Cards?.Length??0)>0&&(g.Displays?.Length??0)>0).ToArray();
            foreach(var pci in recovery.Keys.Where(p=>!wanted.Any(g=>g.Pci==p)).ToArray())recovery.Remove(pci);
            foreach(var unit in await SystemServices.Consoles(runner))
            {
                if(unit.StartsWith("xur-console-")&&!wanted.Any(g=>Unit(g.Pci)==unit))await RunProcess("systemctl",["stop",unit],20);
            }
            foreach(var gpu in wanted)
            {
                var cards=gpu.Cards!;
                var card=cards.FirstOrDefault(c=>(gpu.Displays??[]).Any(d=>d.StartsWith(Path.GetFileName(c)+"-",StringComparison.Ordinal)))??cards[0];
                var fontSize=DisplayFontSize(card,gpu.Displays??[],sysRoot);var outputs=OutputSignature(card,gpu.Displays??[],sysRoot);
                var mode=startupRecovery.Mode(gpu,card,sysRoot);
                var safePower=File.Exists(SafePower(gpu.Pci));
                if(mode.Length>0)fontSize=FontSize([mode]);
                if(await SystemServices.Active(Unit(gpu.Pci),runner))
                {
                    var environment=await SystemServices.EnvironmentOf(Unit(gpu.Pci),runner);
                    var sleeping=File.Exists(Path.Combine(runDirectory,"console-sleep"))
                        || (gpu.Displays??[]).All(d=>File.Exists(DisplayPower.SleepMarker(runDirectory,d)));
                    if(sleeping)recovery.Remove(gpu.Pci);
                    var startup=!sleeping && await startupRecovery.Due(gpu,RunProcess);
                    var recover=(!sleeping && NeedsRecovery(gpu,card))||startup;
                    if(!recover&&environment.Contains("XUR_CONSOLE_BUNDLE="+ApplicationIdentity.Id)&&environment.Contains("XUR_CONSOLE_CARD="+card+" ")&&environment.Contains("XUR_CONSOLE_MODE="+mode+" ")&&environment.Contains("XUR_CONSOLE_FONT="+fontSize+" ")&&environment.Contains("XUR_CONSOLE_OUTPUTS="+outputs+" ")&&environment.Contains("XUR_CONSOLE_FAULT="+Fault(gpu.Pci)+" ")&&environment.Contains("XUR_CONSOLE_NO_DPMS=1")==safePower)continue;
                    if(startup)startupRecovery.Consume(gpu); // Persist before acting, including across agent restarts.
                    var stopped=await RunProcess("systemctl",["stop",Unit(gpu.Pci)],20);
                    if(stopped.ExitCode!=0){Error="Display console did not stop for recovery.";continue;}
                    if(recover)
                    {
                        // Keep the video link alive on future idle cycles after a
                        // failure. Persist for this boot, including agent restarts.
                        File.WriteAllText(SafePower(gpu.Pci),"");safePower=true;
                        lastRecovery=(startup?startupRecovery.LastAttempt:"Restarted display console on "+gpu.Pci)+"; idle will keep the video signal on for the rest of this boot.";
                        Console.Error.WriteLine(lastRecovery);
                    }
                    if(startup)
                    {
                        try{StartupDisplayRecovery.Reprobe(card,gpu.Displays??[],sysRoot);}
                        catch(Exception e) when(e is IOException or UnauthorizedAccessException){Error="HDMI reprobe failed; restarting the display console once.";}
                        fontSize=DisplayFontSize(card,gpu.Displays??[],sysRoot);
                        outputs=OutputSignature(card,gpu.Displays??[],sysRoot);
                        mode=startupRecovery.Mode(gpu,card,sysRoot);
                        if(mode.Length>0)fontSize=FontSize([mode]);
                    }
                }
                File.Delete(Fault(gpu.Pci));
                await RunProcess("systemctl",["reset-failed",Unit(gpu.Pci)],5);
                var r=await RunProcess("systemd-run",[
                    "--unit="+Unit(gpu.Pci),"--collect","--property=Type=exec","--property=KillMode=control-group",
                    "--property=TimeoutStopSec=10","--property=StandardOutput=null","--property=StandardError=journal",
                    "--property=DevicePolicy=closed","--property=DeviceAllow="+card+" rw","--property=DeviceAllow=char-pts rw",
                    "--property=UMask=0077","--setenv=LANG=C.UTF-8","--setenv=LD_LIBRARY_PATH="+root+"/lib",
                    "--setenv=XUR_CONSOLE_FAULT="+Fault(gpu.Pci),..(safePower?new[]{"--setenv=XUR_CONSOLE_NO_DPMS=1"}:Array.Empty<string>()),
                    "--setenv=XUR_CONSOLE_MODE="+mode,"--setenv=XUR_CONSOLE_OUTPUTS="+outputs,"--setenv=XUR_CONSOLE_FONT="+fontSize,"--setenv=XUR_CONSOLE_BUNDLE="+ApplicationIdentity.Id,"--setenv=XUR_CONSOLE_CARD="+card,"--setenv=XUR_CONSOLE_MODULES="+root+"/lib",
                    // Select the monitor's preferred mode instead of inheriting a stale or absent firmware mode.
                    root+"/kmscon","--no-use-original-mode",..(mode.Length>0?new[]{"--mode="+mode}:Array.Empty<string>()),"--vt=/dev/null","--no-libseat","--no-hwaccel","--font-engine=unifont","--font-size="+fontSize,
                    "--no-mouse","--no-blink","--dpms-timeout=0","--multi-monitor=clone","--session-max=1","--no-session-control","--no-issue",
                    "--login","--",root+"/client",Path.Combine(runDirectory,"control.sock")],15);
                if(r.ExitCode!=0)Error="Display console start failed: "+r.Output.Trim();
            }
        }finally{gate.Release();}
    }
    public async Task Run(CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try{await Refresh();}catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException){Error="Display console observation failed.";}
            try{await Task.Delay(3000,stop);}catch(OperationCanceledException){break;}
        }
    }
}
