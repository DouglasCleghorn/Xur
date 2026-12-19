using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Xur.Domain;
namespace Xur.Agent;

public sealed class GpuMonitor(string directory="/var/lib/xur",VictoriaMetrics? metrics=null,
    GpuDiscovery? discovery=null, Func<Task<ProcessResult>>? fallback=null)
{
    readonly GpuDiscovery hardware=discovery??new();
    readonly VictoriaMetrics store=metrics??VictoriaMetrics.Local();
    readonly object gate=new();
    string? storageError;
    readonly Dictionary<string,List<GpuReading>> history=new();
    GpuTelemetrySnapshot snapshot=new(null,[]);
    public GpuTelemetrySnapshot Status(int minutes=15)
    {
        lock(gate)return snapshot with {Gpus=snapshot.Gpus.Select(g=>g with {History=g.History.Where(p=>p.At>=DateTimeOffset.UtcNow.AddMinutes(-Math.Clamp(minutes,1,1440))).ToArray()}).ToArray()};
    }
    public async Task<GpuTelemetrySnapshot> Read(int minutes=15,CancellationToken stop=default)
    {
        var current=Status(minutes);var end=DateTimeOffset.UtcNow;var start=end.AddMinutes(-Math.Clamp(minutes,1,1440));
        try
        {
            var saved=(await store.ReadEntities("gpu",start,end,current.Gpus.Select(g=>g.Device.Pci),stop)).GroupBy(r=>r.Entity).ToDictionary(g=>g.Key,g=>g.Select(VictoriaMetrics.Gpu));
            return current with{Gpus=current.Gpus.Select(g=>g with{History=saved.GetValueOrDefault(g.Device.Pci,[]).Concat(g.History).DistinctBy(p=>p.At.ToUnixTimeMilliseconds()).OrderBy(p=>p.At).ToArray()}).ToArray(),Error=current.Error??storageError};
        }
        catch(Exception e)when(VictoriaMetrics.Unavailable(e)){return current with{Error=current.Error??"Telemetry history storage is unavailable; showing recent memory samples."};}
    }
    public async Task Migrate(CancellationToken stop=default)
    {
        var path=Path.Combine(directory,"gpu-history.json");var marker=path+".victoriametrics-imported";
        if(!File.Exists(path)||File.Exists(marker))return;
        var old=JsonSerializer.Deserialize<Dictionary<string,GpuReading[]>>(await File.ReadAllTextAsync(path,stop))??[];
        await store.ImportGpu(old.SelectMany(p=>p.Value.Select(r=>VictoriaMetrics.Gpu(p.Key,r))),stop:stop);
        await File.WriteAllTextAsync(marker,"Imported and verified; original retained for recovery.\n",stop);
    }
    public GpuTelemetrySnapshot Latest()
    {
        lock (gate) return snapshot with { Topology = null, Gpus = snapshot.Gpus.Select(g => g with { History = [] }).ToArray() };
    }

    // Explicit benchmark samples always query the sensors, even immediately
    // after a scheduled sample. Only device discovery is shared.
    public async Task<GpuTelemetrySnapshot> Sample() => await ReadSensors(await hardware.Devices(display:false));

    async Task<GpuTelemetrySnapshot> ReadSensors(GpuDevice[] devices)
    {
        using var span = RequestTrace.Source.StartActivity("Read GPU sensors");
        var now = DateTimeOffset.UtcNow;
        var readings = new List<GpuTelemetry>();
        Dictionary<string,(GpuReading Reading,string Driver,GpuProcess[] Processes)>? xml = null;
        string? error = null;
        foreach (var device in devices)
        {
            if (device.Vendor == "NVIDIA")
            {
                if (Nvml.Shared.Sample(device, now) is { } native)
                {
                    readings.Add(native);
                    continue;
                }
                // A single all-card fallback also covers a partial installation
                // where only some devices can be queried through NVML.
                if (xml == null)
                {
                    xml = [];
                    try
                    {
                        var result = await (fallback?.Invoke() ?? Processes.Run("nvidia-smi", ["--query","--xml-format"], 8));
                        if (result.ExitCode == 0) xml = ParseNvidia(result.StandardOutput, now, devices);
                    }
                    catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or
                        OperationCanceledException or XmlException or InvalidOperationException) { }
                }
                if (xml.TryGetValue(device.Pci, out var nv))
                {
                    readings.Add(new(device, nv.Driver, nv.Reading, [], nv.Processes));
                    continue;
                }
                error = "NVIDIA telemetry unavailable.";
            }
            readings.Add(new(device, null, ReadSysfs(device, now), [], []));
        }
        return new(now, readings.ToArray(), error);
    }
    public async Task Run(CancellationToken stop)
    {
        try
        {
            var path=Path.Combine(directory,"gpu-history.json");
            if(File.Exists(path))foreach(var pair in JsonSerializer.Deserialize<Dictionary<string,GpuReading[]>>(File.ReadAllText(path)) ?? [])history[pair.Key]=pair.Value.Where(p=>p.At>DateTimeOffset.UtcNow.AddDays(-1)).TakeLast(5760).ToList();
        }catch { /* A partial/unreadable history must not prevent current telemetry. */ }
        var buffer=new TelemetryBuffer(store,"gpu");bool migrated=false;
        while(!stop.IsCancellationRequested)
        {
            try
            {
                using var span = RequestTrace.Source.StartActivity("Refresh GPU monitoring");
                var devices = await hardware.Devices(display:false);
                var sample = await ReadSensors(devices);
                var now = sample.CapturedAt!.Value;
                var result=new List<GpuTelemetry>();
                foreach(var card in sample.Gpus)
                {
                    var device=card.Device;
                    var processes=card.Processes.Concat(Owners(device)).DistinctBy(p=>p.Pid).ToArray();
                    if(!history.TryGetValue(device.Pci,out var points))history[device.Pci]=points=[];
                    points.RemoveAll(p=>p.At<now.AddDays(-1)||p.At>now);points.Add(card.Reading);if(points.Count>5760)points.RemoveRange(0,points.Count-5760);
                    result.Add(card with { History=points.ToArray(), Processes=processes });
                }
                // Make readings available before any slow NVLink probes. Never
                // show a previous topology after a card has been replaced.
                lock(gate)
                {
                    var unchanged = snapshot.Gpus.Select(g=>(g.Device.Pci,g.Device.RuntimeId))
                        .SequenceEqual(devices.Select(g=>(g.Pci,g.RuntimeId)));
                    snapshot=sample with { Gpus=result.ToArray(), Topology=unchanged?snapshot.Topology:null };
                }
                await buffer.Append(result.Select(g=>VictoriaMetrics.Gpu(g.Device.Pci,g.Reading)),stop);
                storageError=buffer.Error;
                var links=await hardware.Topology(devices);
                lock(gate)snapshot=snapshot with { Topology=links };
                if(!migrated)try{await Migrate(stop);migrated=true;}
                catch(Exception e)when(VictoriaMetrics.Unavailable(e)){storageError="Legacy GPU history import is pending; the original is retained.";}
                foreach(var key in history.Where(p=>p.Value.Count==0||p.Value[^1].At<now.AddDays(-1)).Select(p=>p.Key).ToArray())history.Remove(key);
            }
            catch {lock(gate)snapshot=snapshot with {Error="GPU readings are temporarily unavailable."};}
            try{await Task.Delay(TimeSpan.FromSeconds(15),stop);}catch(OperationCanceledException){break;}
        }
    }
    public static double? Number(string? text)
    {
        if(text==null)return null;var match=Regex.Match(text,@"^\s*(-?[0-9]+(?:\.[0-9]+)?)(?:\s|$)");
        return match.Success&&double.TryParse(match.Groups[1].Value,NumberStyles.Float,CultureInfo.InvariantCulture,out var number)&&double.IsFinite(number)?number:null;
    }
    public static string Pci(string text)
    {var parts=text.ToLowerInvariant().Split(':');if(parts.Length!=3)return text;return parts[0].TrimStart('0').PadLeft(4,'0')+":"+parts[1]+":"+parts[2];}
    public static Dictionary<string,(GpuReading Reading,string Driver,GpuProcess[] Processes)> ParseNvidia(string xml,DateTimeOffset at,GpuDevice[]? expected=null)
    {
        using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings{DtdProcessing=DtdProcessing.Ignore,XmlResolver=null});
        var document=XDocument.Load(reader);var result=new Dictionary<string,(GpuReading,string,GpuProcess[])>();
        foreach(var gpu in document.Root!.Elements("gpu"))
        {
            string? Get(params string[] names){XElement? e=gpu;foreach(var name in names)e=e?.Element(name);return e?.Value;}
            var pci=Pci(Get("pci","pci_bus_id")??"");if(pci.Length==0)continue;
            if (Get("uuid") is { } id && expected?.FirstOrDefault(d=>d.Pci==pci)?.RuntimeId is { } known &&
                known.StartsWith("GPU-",StringComparison.Ordinal) && !StringComparer.OrdinalIgnoreCase.Equals(known,id.Trim())) continue;
            var power=gpu.Element("gpu_power_readings")??gpu.Element("power_readings");
            var reading=new GpuReading(at,Number(Get("utilization","gpu_util")),Number(Get("fb_memory_usage","used")),Number(Get("fb_memory_usage","total")),Number(Get("fb_memory_usage","free")),
                Number(power?.Element("power_draw")?.Value)??Number(power?.Element("instant_power_draw")?.Value)??Number(power?.Element("average_power_draw")?.Value),
                Number(power?.Element("power_limit")?.Value)??Number(power?.Element("current_power_limit")?.Value),Number(Get("temperature","gpu_temp")),Number(Get("fan_speed")),null,Number(Get("clocks","graphics_clock")),Number(Get("clocks","mem_clock")),Get("performance_state"));
            var processes=(gpu.Element("processes")?.Elements("process_info")??[]).Where(e=>int.TryParse(e.Element("pid")?.Value,out var pid)&&pid>0).Select(e=>{
                int pid=int.Parse(e.Element("pid")!.Value);return new GpuProcess(pid,ProcessName(pid),Number(e.Element("used_memory")?.Value));
            }).ToArray();
            result[pci]=(reading,document.Root.Element("driver_version")?.Value??"",processes);
        }
        return result;
    }
    static string Read(string path){try{return File.ReadAllText(path).Trim();}catch{return "";}}
    internal static string ProcessName(int pid){var comm=Read("/proc/"+pid+"/comm");return comm.Length==0?"Process "+pid:comm;}
    public static GpuReading ReadSysfs(GpuDevice gpu,DateTimeOffset at,string sysRoot="/sys")
    {
        var device=Regex.IsMatch(gpu.Pci,@"^[0-9a-f]{4}:[0-9a-f]{2}:[0-9a-f]{2}\.[0-7]$")?sysRoot+"/bus/pci/devices/"+gpu.Pci:gpu.Cards?.FirstOrDefault() is {} card?sysRoot+"/class/drm/"+Path.GetFileName(card)+"/device":"";
        if(device.Length==0)return new(at);
        string? sensor=null;try{sensor=Directory.GetDirectories(device+"/hwmon").Order().FirstOrDefault();}catch{}
        double? Value(string file)=>Number(Read(device+"/"+file));double? Sensor(string file)=>sensor==null?null:Number(Read(sensor+"/"+file));
        var total=Value("mem_info_vram_total")/1048576;var used=Value("mem_info_vram_used")/1048576;
        return new(at,Value("gpu_busy_percent"),used,total,total!=null&&used!=null?Math.Max(0,total.Value-used.Value):null,
            (Sensor("power1_average")??Sensor("power1_input"))/1000000,Sensor("power1_cap")/1000000,Sensor("temp1_input")/1000,null,Sensor("fan1_input"));
    }
    static GpuProcess[] Owners(GpuDevice gpu)
    {
        var nodes=gpu.Nodes.Concat(gpu.Cards??[]).ToHashSet();var owners=new List<GpuProcess>();
        if(nodes.Count==0)return [];
        foreach(var process in Directory.EnumerateDirectories("/proc"))
        {
            if(!int.TryParse(Path.GetFileName(process),out var pid))continue;
            try{if(Directory.EnumerateFiles(process+"/fd").Any(fd=>nodes.Contains(new FileInfo(fd).LinkTarget??"")))owners.Add(new(pid,ProcessName(pid),null));}catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return owners.ToArray();
    }
}
