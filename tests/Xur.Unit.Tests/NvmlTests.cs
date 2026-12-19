using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;
using Xur.IO;

static class NvmlTests
{
    static readonly GpuDevice first = new("0000:01:00.0","NVIDIA","Mock GPU","nvidia","GPU-1",8192,[],[]);
    static readonly GpuDevice second = first with { Pci="0000:02:00.0", RuntimeId="GPU-2", MemoryMiB=4096 };

    // Keep the resolver in a separate test process so it cannot replace a real
    // driver in any other test, even on a host with physical GPUs.
    public static async Task Driver(string path, Action<bool,string> check)
    {
        var library = NativeLibrary.Load(Path.GetFullPath(path));
        bool available = false;
        NativeLibrary.SetDllImportResolver(typeof(GpuMonitor).Assembly,
            (name, _, _) => name != "libnvidia-ml.so.1" ? 0 :
                available ? library : throw new DllNotFoundException());
        using (var missing = new Nvml())
            check(missing.Identify(first.Pci)==null && !missing.HasHandle(first.Pci),
                "An absent NVML driver leaves the CLI fallback available");
        available = true;
        using var capture = new RequestTrace();
        var id = Guid.NewGuid();
        capture.Start(id);
        var nvml = Nvml.Shared;
        check(nvml.Identify(first.Pci) is { Uuid:"GPU-1", Name:"Mock GPU", MemoryMiB:8192 } &&
            nvml.Identify(second.Pci) is { Uuid:"GPU-2", MemoryMiB:4096 } && nvml.MinorNumber(first)=="5",
            "Native inventory binds by PCI, reads the device minor and supports both memory API versions");
        var monitor = new GpuMonitor(discovery:new(()=>Task.FromResult<GpuDevice[]>([first])),
            fallback:()=>throw new Exception("Unexpected nvidia-smi fallback"));
        var one = (await monitor.Sample()).Gpus.Single();
        var two = (await monitor.Sample()).Gpus.Single();
        check(one.DriverVersion=="test-driver" && one.Reading is { Utilization:37, MemoryTotalMiB:8192,
            MemoryFreeMiB:5120, MemoryUsedMiB:2048, PowerWatts:103.125, PowerLimitWatts:180, TemperatureC:57,
            FanPercent:null, GraphicsClockMHz:1500, MemoryClockMHz:3800, PerformanceState:"P2" } &&
            two.Reading.PowerWatts==103.126, "Benchmark sensors are fresh, preserve precision and tolerate unsupported metrics");
        check(one.Processes is [{Pid:999999, MemoryMiB:1.5},{Pid:999998, MemoryMiB:null}] &&
            nvml.ComputePids(first) is [999999], "Process reads retry growing lists, merge duplicate PIDs and preserve unavailable memory");
        check(nvml.PowerLimits(first) is { Uuid:"GPU-1", Current:180, Default:190, Min:80, Max:210 } &&
            nvml.Topology([first,second])?.Links is [{ State:"PCIe", Connection:"PXB" }],
            "Native power constraints and PCIe topology match driver values");
        check(nvml.HasHandle(first.Pci) && nvml.HasHandle(second.Pci), "NVML reuses both handles");
        await SharedSample(Path.GetDirectoryName(path)!,check);
        check(nvml.Sample(first with {RuntimeId="GPU-replaced"},DateTimeOffset.UtcNow)==null &&
            !nvml.HasHandle(first.Pci) && !nvml.HasHandle(second.Pci), "An identity change invalidates stale handles");
        await Fallback(check);
        nvml.Dispose();
        var spans = capture.Finish(id)!.Spans;
        check(spans.Count(s=>s.Name=="nvmlInit_v2")==1 && spans.Count(s=>s.Name=="nvmlShutdown")==1 &&
            spans.Count(s=>s.Name=="nvmlDeviceGetHandleByPciBusId_v2")==2 &&
            spans.Count(s=>s.Name=="nvmlDeviceGetPowerUsage" && spans.Any(parent=>
                parent.SpanId==s.ParentSpanId && parent.Name=="Read GPU sensors"))==3 &&
            spans.Any(s=>s.Name=="nvmlDeviceGetFanSpeed" && s.Failed) &&
            !spans.Any(s=>s.Source==PlatformTrace.Commands),
            "One session, one lookup per card and native spans for each sample without a subprocess");
    }

    static async Task SharedSample(string directory, Action<bool,string> check)
    {
        var links = new TaskCompletionSource<GpuTopology>(TaskCreationOptions.RunContinuationsAsynchronously);
        var probing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new GpuDiscovery(()=>Task.FromResult<GpuDevice[]>([first]), _=>
        {
            probing.SetResult();
            return links.Task;
        });
        using var http = new HttpClient(new TelemetryTests.Handler()){BaseAddress=new Uri("http://metrics")};
        var monitor = new GpuMonitor(Path.Combine(directory,"test-monitor"),new VictoriaMetrics(http),discovery,
            ()=>throw new Exception("Unexpected nvidia-smi fallback"));
        using var stop = new CancellationTokenSource();
        var worker = monitor.Run(stop.Token);
        await probing.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var reading = monitor.Latest();
        check(reading.Gpus is [{History.Length:0, Reading.PowerWatts:103.127}] &&
            reading.CapturedAt==monitor.Latest().CapturedAt && monitor.Status().Gpus[0].History.Length==1,
            "Pages share one sample without history or waiting for topology");
        links.SetResult(new(DateTimeOffset.UtcNow, []));
        stop.Cancel();
        await worker;
    }

    sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    sealed class RuntimeHandler : HttpMessageHandler
    {
        public readonly List<string?> Modes = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Modes.Add(request.Headers.TryGetValues("X-Xur-GPU-Inventory",out var values) ? values.Single() : null);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = JsonContent.Create(new RuntimeObservation("test",[],[])) });
        }
    }

    public static async Task Discovery(Action<bool,string> check)
    {
        var clock = new Clock();
        int reads = 0, links = 0;
        var pending = new TaskCompletionSource<GpuDevice[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var discovery = new GpuDiscovery(()=>{reads++;return pending.Task;}, _=>
        {
            links++;
            return Task.FromResult(new GpuTopology(DateTimeOffset.UtcNow, []));
        },clock);
        var pages = Enumerable.Range(0,10).Select(_=>discovery.Devices()).ToArray();
        pending.SetResult([first,second]);
        var devices = (await Task.WhenAll(pages))[0];
        check(reads==1, "Concurrent pages share one cold inventory probe");
        await discovery.Topology(devices);
        clock.Seconds = 61;
        await discovery.Devices();
        check(reads==1,"Pages continue serving inventory while a refresh is due");
        await discovery.Devices(display:false);
        await discovery.Topology([second,first]);
        check(reads==2 && links==1, "Periodic inventory refresh leaves unchanged topology cached");
        clock.Seconds = 301;
        await discovery.Devices();
        await discovery.Topology(devices);
        await discovery.Topology([first,second with {RuntimeId="GPU-replaced"}]);
        check(reads==3 && links==3, "Inventory expires for pages and topology refreshes on age or identity change");

        using var handler = new RuntimeHandler();
        using var http = new HttpClient(handler){BaseAddress=new Uri("http://agent")};
        var runtime = new AgentWorkloadRuntime(http);
        await runtime.ObserveForDisplay(default);
        await runtime.Observe();
        check(handler.Modes is ["snapshot",null], "Workload display alone opts into cached inventory");
        const string node = "/dev/nvidia5";
        var self = new GpuOwner(Environment.ProcessId,"test",null,[node],true,"Device handle");
        check(GpuOwnership.IsMonitor(self,node,[]) && !GpuOwnership.IsMonitor(self,null,[]) &&
            !GpuOwnership.IsMonitor(self,node,[self.Pid]) && !GpuOwnership.IsMonitor(self with{Pid=self.Pid+1},node,[]) &&
            !GpuOwnership.IsMonitor(self with{Devices=[node,"/dev/dri/card0"]},node,[]),
            "Only the agent's isolated monitoring descriptor can bypass a release check");
    }

    static async Task Fallback(Action<bool,string> check)
    {
        int calls=0;
        var monitor = new GpuMonitor(discovery:new(()=>Task.FromResult<GpuDevice[]>([first,second])),fallback:()=>
        {
            calls++;
            return Task.FromResult(new ProcessResult(0,"""
                <nvidia_smi_log>
                  <gpu><pci><pci_bus_id>00000000:01:00.0</pci_bus_id></pci><uuid>GPU-1</uuid>
                       <utilization><gpu_util>48 %</gpu_util></utilization></gpu>
                  <gpu><pci><pci_bus_id>00000000:02:00.0</pci_bus_id></pci><uuid>GPU-new</uuid>
                       <utilization><gpu_util>71 %</gpu_util></utilization></gpu>
                </nvidia_smi_log>
                """));
        });
        var snapshot = await monitor.Sample();
        check(calls==1 && snapshot.Gpus[0].Reading.Utilization==48 && snapshot.Gpus[1].Reading.Utilization!=71 &&
            snapshot.Error!=null, "One XML fallback covers all cards and rejects a changed identity");
    }
}
