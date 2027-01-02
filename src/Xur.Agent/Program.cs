using Xur.Agent;
using Xur.Domain;
using System.Text.Json;

// Run before service startup. A diagnostic child must never touch agent.sock,
// start hosted services or change any host settings.
if (args is ["--gpu-checks", .. var addresses])
{
    Console.WriteLine(JsonSerializer.Serialize(CudaProbe.Measure(addresses)));
    return;
}

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders();
var applicationLog = new ApplicationLog("xur-agent");
builder.Logging.AddProvider(applicationLog);
applicationLog.Write("Startup", Microsoft.Extensions.Logging.LogLevel.Information, "Agent starting. Bundle: " + ApplicationIdentity.Id);
var run = Environment.GetEnvironmentVariable("XUR_RUN") ?? "/run/xur";
Directory.CreateDirectory(run);
File.SetUnixFileMode(run, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
var socket = Path.Combine(run, "agent.sock"); File.Delete(socket);
builder.WebHost.ConfigureKestrel(k => {
    k.AddServerHeader = false;
    k.ListenUnixSocket(socket);
});
bool installer = File.ReadAllText("/proc/cmdline").Split(' ').Contains("xur.installer=1");
var metrics=VictoriaMetrics.Local();
if(!installer)builder.Services.AddHostedService(_=>new HttpRequestMetrics("agent",metrics,applicationLog));
var updates=new OsUpdates();
var appUpdates=new ApplicationUpdates();
var updateAll=new UpdateAll();
var osStatus=new UpdateStatusCache<OsUpdateStatus>("OS update",updates.Status,s=>s.Busy,applicationLog,"/var/lib/xur/updates");
var appStatus=new UpdateStatusCache<ApplicationUpdateStatus>("Application update",appUpdates.Status,s=>s.Busy,applicationLog,"/var/lib/xur/app");
var allStatus=new UpdateStatusCache<UpdateAllStatus>("Update All",updateAll.Status,s=>s.Busy,applicationLog,"/var/lib/xur/update-all");
if(!installer)
{
    builder.Services.AddHostedService(_=>osStatus);
    builder.Services.AddHostedService(_=>appStatus);
    builder.Services.AddHostedService(_=>allStatus);
}
var app = builder.Build();
var gpuDiscovery = new GpuDiscovery();
app.Lifetime.ApplicationStopped.Register(Nvml.Shared.Dispose);
if (!installer) RequestTrace.MapPrivateEndpoints(app, _ => true);
_=ApplicationIdentity.Id;
var storage = new Storage();
var bootDisplayHistory=new BootDisplayHistory();
app.MapGet("/diagnostics/display-history",()=>Results.Json(bootDisplayHistory.Read()));
if(!installer && File.Exists("/var/lib/xur/installed"))await HostFilesystem.RequireBtrfs();
// New agent startup is reached by the previous updater on the first upgrade.
// Keep this repair before health readiness; do not rely on a new updater hook.
const string hostUtility="/var/lib/xur/app/current/host/xurutil";
if(!installer && File.Exists(hostUtility))
{
    var migrated=await Processes.Run(hostUtility,["host","migrate"],90);
    applicationLog.Write("HostServiceMigration",migrated.ExitCode==0?Microsoft.Extensions.Logging.LogLevel.Information:Microsoft.Extensions.Logging.LogLevel.Error,Redaction.Logs(migrated.Output).Trim());
    if(migrated.ExitCode!=0)throw new InvalidOperationException("Installed agent startup dependency migration failed; application health is withheld for update recovery.");
}

if(!installer && File.Exists(hostUtility))
{
    // Startup also covers the first upgrade performed by an older updater.
    // A logging configuration failure must not prevent management or recovery.
    try
    {
        var compressed=await Processes.Run(hostUtility,["logs","configure"],45);
        if(compressed.ExitCode!=0)applicationLog.Write("JournalCompression",Microsoft.Extensions.Logging.LogLevel.Warning,"Journal compression setup failed; retrying on next agent start: "+Redaction.Logs(compressed.Output).Trim());
    }
    catch(Exception e){applicationLog.Write("JournalCompression",Microsoft.Extensions.Logging.LogLevel.Warning,"Journal compression setup failed; retrying on next agent start: "+Redaction.Logs(e.Message));}
}

if (!installer && File.Exists("/var/lib/xur/installed"))
{
    try
    {
        var result = await Processes.Run("/var/lib/xur/app/current/host/storage-maintenance", ["configure"], 60);
        if (result.ExitCode != 0) throw new IOException(result.Output);
    }
    catch (Exception e)
    {
        applicationLog.Write("StorageMaintenance", Microsoft.Extensions.Logging.LogLevel.Warning, Redaction.Logs(e.Message));
    }
}

var stateDir = installer ? run : "/var/lib/xur";
var systemDiagnostics=new SystemDiagnostics();
app.MapGet("/diagnostics/system",async Task<IResult>()=>{
    if(installer)return Results.Conflict(new{error="Use installer diagnostics while installing."});
    try{return Results.Json(await systemDiagnostics.Collect());}
    catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
if (!installer) _ = Task.Run(async () =>
{
    try
    {
        if ((await Processes.Run("systemctl", ["is-active", "firewalld"], 5)).ExitCode != 0) return;
        var ports = await Processes.Run("firewall-cmd",
            ["--add-port=8443/tcp", "--add-port=8443/udp", "--add-port=3773/tcp"], 10);
        if (ports.ExitCode != 0)
            applicationLog.Write("Firewall", Microsoft.Extensions.Logging.LogLevel.Warning,
                "Could not open all manager ports. Check TCP 8443, UDP 8443 and TCP 3773.");
        // Serve handles TCP in tailscaled. Only tailnet-to-tailnet QUIC needs a host rule.
        string[] tailnetRules =
            ["--add-rich-rule=rule family=ipv4 source address=100.64.0.0/10 destination address=100.64.0.0/10 port port=443 protocol=udp accept",
             "--add-rich-rule=rule family=ipv6 source address=fd7a:115c:a1e0::/48 destination address=fd7a:115c:a1e0::/48 port port=443 protocol=udp accept"];
        var tailnet = await Processes.Run("firewall-cmd", tailnetRules, 10);
        if (tailnet.ExitCode != 0)
            applicationLog.Write("Firewall", Microsoft.Extensions.Logging.LogLevel.Warning,
                "Could not allow Tailscale HTTP/3 on UDP 443. HTTPS through Serve remains available.");
        // Older installations predate the installer's permanent QUIC rules.
        // Persist only these additions, without reloading or saving unrelated runtime rules.
        var savedPort = await Processes.Run("firewall-cmd", ["--permanent", "--add-port=8443/udp"], 10);
        var savedTailnet = await Processes.Run("firewall-cmd", ["--permanent", .. tailnetRules], 10);
        if (savedPort.ExitCode != 0 || savedTailnet.ExitCode != 0)
            applicationLog.Write("Firewall", Microsoft.Extensions.Logging.LogLevel.Warning,
                "Could not persist HTTP/3 rules. Check UDP access after a firewall reload.");
    }
    catch (Exception error)
    {
        applicationLog.Write("Firewall", Microsoft.Extensions.Logging.LogLevel.Warning, Redaction.Logs(error.Message));
    }
});
Directory.CreateDirectory(stateDir);
RegistryMirror.Ensure();
var displayConsoles=new DisplayConsoles(Path.Combine(stateDir,"workloads"),run);
var displayPower=new DisplayPower(stateDir,run);
app.MapGet("/displays",async(string? workstation,bool? consoleOnly)=>Results.Json(await displayPower.Status(workstation,consoleOnly==true)));
app.MapPost("/displays/power",async Task<IResult>(DisplayPowerRequest request)=>{
    try{return Results.Json(await displayPower.Set(request));}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
app.MapPost("/displays/wake",async(DisplayWakeRequest request)=>Results.Json(await displayPower.Wake(request)));
app.MapPost("/displays/adapter",async Task<IResult>(DisplayAdapterRequest request)=>{
    try{await displayPower.Assign(request);return Results.Ok();}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
var operationFile = Path.Combine(stateDir,"install-operation.json");
Operation? operation = File.Exists(operationFile) ? JsonSerializer.Deserialize<Operation>(File.ReadAllText(operationFile)) : null;
var gate = new SemaphoreSlim(1, 1);
string logExport="";
var diagnosticsStatus=new InstallerDiagnosticsStatus();
var diagnosticSsh=new DiagnosticSsh(run);
var installedDiagnosticSsh=new InstalledDiagnosticSsh(diagnosticSsh);
if(!installer)
{
    await installedDiagnosticSsh.Initialize();
    var sshStatus=await installedDiagnosticSsh.Read();
    if(sshStatus.Error!=null)applicationLog.Write("DiagnosticSsh",Microsoft.Extensions.Logging.LogLevel.Error,sshStatus.Error);
}
app.MapGet("/diagnostics/ssh",async()=>Results.Json(await installedDiagnosticSsh.Read()));
app.MapPost("/diagnostics/ssh",async Task<IResult>(DiagnosticSshRequest request)=>{
    if(installer)return Results.Conflict(new{error="Use installer diagnostics while installing."});
    try{
        var status=await installedDiagnosticSsh.Set(request);
        applicationLog.Write("DiagnosticSsh",Microsoft.Extensions.Logging.LogLevel.Warning,status.Enabled?"Diagnostic root SSH enabled on port 22 for this agent session.":"Diagnostic SSH disabled.");
        return Results.Json(status);
    }
    catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException)
    {
        applicationLog.Write("DiagnosticSsh",Microsoft.Extensions.Logging.LogLevel.Error,Redaction.Logs(e.Message));
        return Results.Conflict(new{error=Redaction.Logs(e.Message)});
    }
});
void PublishDiagnosticsStatus()
{
    var path=Path.Combine(run,"diagnostics-status.json");
    File.WriteAllText(path+".tmp",JsonSerializer.Serialize(diagnosticsStatus));
    File.Move(path+".tmp",path,true);
}
if(installer)PublishDiagnosticsStatus();
var plans = new Dictionary<string, InstallPlan>();
var layout = new PlainRootLayout();
void SaveOperation(Operation value)
{
    operation = value;
    var temp = operationFile + ".tmp";
    using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
    { JsonSerializer.Serialize(stream, value); stream.Flush(true); }
    File.Move(temp, operationFile, true);
}
if (!installer && operation != null && File.Exists(Path.Combine(stateDir, "installed")))
    SaveOperation(operation with { Stage = "Complete", Message = "Installed deployment booted", Updated = DateTimeOffset.UtcNow });
var serverPower=new ServerPower();
if(!installer)_=Task.Run(()=>serverPower.Run(app.Lifetime.ApplicationStopping));
app.MapGet("/power/status",async()=>Results.Json(await serverPower.Status()));
var hfCredentials=new HuggingFaceCredentials(stateDir);
app.MapGet("/huggingface",()=>new {configured=hfCredentials.Configured});
app.MapPost("/huggingface",IResult(HuggingFaceTokenRequest request)=>{try{hfCredentials.Save(request.Token);return Results.Ok(new{configured=hfCredentials.Configured});}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}});
var computerName=new ComputerNameSettings(updateTailscale:!installer);
app.MapGet("/computer-name",()=>computerName.Read());
app.MapPost("/computer-name",async Task<IResult>(ComputerNameRequest request)=>{try{return Results.Json(await computerName.Set(request.Name));}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}});
var networkSettings=new NetworkSettings(run);
app.MapGet("/network/settings",async Task<IResult>()=>{try{return Results.Json(await networkSettings.Read());}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}});
app.MapPost("/network/settings",async Task<IResult>(NetworkConfiguration request)=>{if(installer && (storage.Scan.State=="Starting" || storage.Scan.State=="AnswerFound" && !storage.NetworkReady))return Results.Conflict(new{error="Wait for answer-file discovery and networking to finish."});try{return Results.Accepted(value:await networkSettings.Apply(request));}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}});
foreach(var action in new[]{"keep","revert"})
    app.MapPost("/network/"+action,async Task<IResult>(NetworkChangeRequest request)=>{try{return Results.Json(await networkSettings.Finish(request.Id,action=="keep"));}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}});
app.MapGet("/network/wifi",async Task<IResult>()=>{try{return Results.Json(await networkSettings.ReadWifi());}catch(InvalidOperationException){return Results.Conflict(new{error="Could not read Wi-Fi adapters. Check NetworkManager and refresh."});}});
app.MapPost("/network/wifi/scan",async Task<IResult>(WifiScanRequest request)=>{try{return Results.Json(await networkSettings.ScanWifi(request));}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}});
app.MapPost("/network/wifi/enable",async Task<IResult>()=>{try{await networkSettings.EnableWifi();return Results.Ok();}catch(InvalidOperationException){return Results.Conflict(new{error="Could not enable Wi-Fi. Check the adapter or airplane-mode switch."});}});
app.MapPost("/network/wifi/connect",async Task<IResult>(WifiConnectRequest request)=>{
    if(installer && (storage.Scan.State=="Starting" || storage.Scan.State=="AnswerFound" && !storage.NetworkReady))return Results.Conflict(new{error="Wait for answer-file discovery and networking to finish."});
    try{return Results.Json(await networkSettings.ConnectWifi(request));}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}
});
var ntpSettings=new NtpSettings();
app.MapGet("/ntp",async Task<IResult>()=> {try{return Results.Json(await ntpSettings.Read());}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}});
app.MapPost("/ntp",async Task<IResult>(NtpRequest request)=> {try{return Results.Json(await ntpSettings.Set(request));}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}});
var timezoneSettings=new TimezoneSettings(stateDir,zoneChanged:osStatus.Invalidate);
if(!installer){_=Task.Run(async()=>{try{await ntpSettings.Initialize();}catch(Exception e){Console.Error.WriteLine("NTP default setup: "+e.Message);}});_=Task.Run(()=>timezoneSettings.Initialize(app.Lifetime.ApplicationStopping));}
app.MapPost("/timezone/refresh",async Task<IResult>()=>{try{return Results.Json(await timezoneSettings.Refresh());}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}});
app.MapGet("/timezone",async Task<IResult>()=> {try{return Results.Json(await timezoneSettings.Read());}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}});
app.MapPost("/timezone",async Task<IResult>(TimezoneRequest request)=> {try{return Results.Json(await timezoneSettings.Set(request));}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}});
app.MapGet("/configuration/export",async Task<IResult>()=>{
    try{var zone=await timezoneSettings.Read();var ntp=await ntpSettings.Read();return Results.Json(new{timezone=new{zone.Current,zone.Automatic},ntp=new{ntp.Enabled,ntp.Servers},files=ConfigExport.Read(stateDir),workstationUsers=StationAccounts.Read(includeTemporary:true)});}
    catch(Exception e) when(e is InvalidOperationException or IOException or JsonException){return Results.Conflict(new{error="Configuration export could not read all settings. Retry after resolving the settings error."});}
});
app.MapGet("/status", () => Results.Json(new { installer, scan = storage.Scan, operation, logExport, diagnostics=diagnosticsStatus }));
// Root-private Unix socket only; the token never appears in public status or logs.
app.MapGet("/bootstrap-config", () => Results.Json(new { state=storage.Scan.State, token=storage.BootstrapToken }));
app.MapGet("/disks", async () => await storage.Observe());
app.MapGet("/logs",async()=> {
    var output = "=== Agent (current process) ===\n" + applicationLog.Read() + "\n\n=== Current boot service journal ===\n";
    try {
        var logs=await Processes.Run("journalctl",["--boot","--no-pager","-n","800","-u","xur-control.service","-u","xur-agent.service","-u","xur-gateway.service","-u","xur-install.service","-u","xur-installer-app-prepare.service","-u","xur-installer-app-verify.service","-u","xur-installer-app-check.service","-u","xur-network.service"],10);
        output += logs.Output;
        if(logs.ExitCode != 0) output += "\nJournal read failed (exit " + logs.ExitCode + ").";
    } catch(Exception e) when(e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException) {
        output += "Journal unavailable: " + e.Message;
    }
    if (installer) output += InstallationDiagnostics.FileLogs(lines:400);
    return Results.Text(Redaction.Logs(output));
});
var usbLogs=new UsbLogExport(run);
async Task<string> InstallationReport()
{
    var report=$"Xur installation diagnostics\nBundle: {ApplicationIdentity.Id}\nCaptured: {DateTimeOffset.UtcNow:O}\n"+
        JsonSerializer.Serialize(operation)+"\n"+await InstallationDiagnostics.Read(400);
    if(storage.Diagnostics!=null)report+="\n=== Boot display history ===\n"+JsonSerializer.Serialize(bootDisplayHistory.Read());
    report+="\n=== Display diagnostics ===\n"+(await DisplayDiagnostics.Collect(runCommands:false)).ToJsonString();
    foreach(var (title,args) in new[]{("Kernel journal",new[]{"--boot","--no-pager","--dmesg","-n","200"}),("Display-console journal",new[]{"--boot","--no-pager","-n","200","-u","xur-console-*.service"})})
    {
        try{report+="\n=== "+title+" ===\n"+(await Processes.Run("journalctl",args,10)).Output;}
        catch(Exception e) when(e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException){report+="\n"+title+" unavailable: "+e.Message;}
    }
    return Redaction.Logs(report);
}
app.MapGet("/installation-logs/usb",async Task<IResult>()=>installer?Results.Json(await usbLogs.List()):Results.Conflict());
app.MapPost("/installation-logs/usb",async Task<IResult>(UsbLogRequest request)=> {
    await gate.WaitAsync();
    try
    {
        if(!installer||operation?.Stage is "Installing" or "Approved")return Results.Conflict(new{error="USB export is available when installation has stopped."});
        var receipt=await usbLogs.Save(request.Id,await InstallationReport());logExport=receipt.Message;return Results.Json(receipt);
    }
    catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or JsonException or System.ComponentModel.Win32Exception){return Results.Conflict(new{error=Redaction.Logs(e.Message)});}
    finally{gate.Release();}
});
app.MapGet("/diagnostics/boot-logs",async()=> {
    var result=await Processes.Run("journalctl",["--boot","--no-pager","-o","short-monotonic","-n","2000"],10);
    return Results.Text(Redaction.Logs(result.Output));
});
app.MapGet("/installation-logs",async()=>Results.Text(await InstallationDiagnostics.Read()));
app.MapGet("/console-logs",async()=> {
    if(installer)return Results.Text(await InstallationDiagnostics.Read());
    var result=await Processes.Run("journalctl",["--boot","--no-pager","-n","100"],10);
    return Results.Text(Redaction.Logs(result.Output));
});
app.MapGet("/diagnostics/display",async()=>{var report=await DisplayDiagnostics.Collect();report["displayConsoleError"]=displayConsoles.Error;report["displayRecovery"]=displayConsoles.LastRecovery;report["stationAllocations"]=JsonSerializer.SerializeToNode(StationSeats.Status(),new JsonSerializerOptions(JsonSerializerDefaults.Web));
    var gpus=await GpuInventory.Observe();var owners=new Dictionary<string,object>();
    foreach(var gpu in gpus)try{owners[gpu.Pci]=await GpuOwnership.Observe(gpu,includeIdentity:true);}catch(Exception e){owners[gpu.Pci]=new{error=e.Message};}
    report["owners"]=JsonSerializer.SerializeToNode(owners,new JsonSerializerOptions(JsonSerializerDefaults.Web));
    report["topology"]=JsonSerializer.SerializeToNode(await NvLinkTopology.Observe(gpus),new JsonSerializerOptions(JsonSerializerDefaults.Web));return Results.Json(report);});
app.MapGet("/hardware", async () => {
    var pci = await Processes.Run("lspci", ["-Dnnk"]);
    return Results.Json(new { pci = pci.Output });
});
app.MapPost("/plan", async (PlanRequest request) => {
    await gate.WaitAsync();
    try
    {
        if (!installer || !storage.CanPlan || operation != null)
            return Results.Conflict(new { error = "Installer is locked or an operation already exists" });
        var inventory = await storage.Observe();
        var disk = inventory.Disks.SingleOrDefault(d => d.Path == request.Path);
        if (disk == null || disk.Blocked.Length != 0) return Results.BadRequest(new { error = "Whole disk is blocked or absent" });
        var plan = new InstallPlan(Guid.NewGuid().ToString("N"), "", inventory.Generation, disk,
            inventory.Disks.Where(d => d.Path != disk.Path).ToArray(), layout.Actions, DateTimeOffset.UtcNow.AddMinutes(5));
        plan = plan with { Digest = Canonical.Hash(plan) };
        plans.Clear(); plans.Add(plan.Id, plan);
        return Results.Ok(plan);
    }
    finally { gate.Release(); }
});
app.MapPost("/approve", async (Approval approval) => {
    await gate.WaitAsync();
    try
    {
        if (!installer || !storage.CanPlan || operation != null)
            return Results.Conflict(new { error = "Installer is locked" });
        if (!plans.TryGetValue(approval.Id, out var plan) || plan.Digest != approval.Digest || plan.Expires <= DateTimeOffset.UtcNow)
            return Results.Conflict(new { error = "Plan is absent, changed or expired; review again" });
        if(Directory.Exists("/run/xur/app") && !File.Exists("/run/xur/installer-app-ready"))
            return Results.Conflict(new {error="Installer app health check is still running. Retry shortly."});
        if((await networkSettings.Read()).Pending?.Stage is "Applying" or "Confirm")return Results.Conflict(new{error="Keep or revert the network change before approving installation."});
        var template = File.ReadAllText("/usr/share/xur/install-template.ks");
        if (template.Contains("clearpart") || template.Contains("ignoredisk") || template.Contains("part /") || template.Contains("btrfs /"))
            return Results.Conflict(new { error = "Unsafe installer template" });
        var inventory = await storage.Observe();
        if (plan.Expires <= DateTimeOffset.UtcNow || inventory.Generation != plan.Generation || inventory.Disks.SingleOrDefault(d => d.Path == plan.Target.Path) is not { Blocked.Length: 0 })
            return Results.Conflict(new { error = "Storage identity, layout or inventory changed; review again" });
        // Only this approval path can emit partition instructions or start Anaconda.
        var fragment = template + "\n" + layout.Kickstart(plan.Target);
        using (var file = new FileStream(Path.Combine(run,"approved.ks.tmp"), FileMode.CreateNew, FileAccess.Write))
        { file.Write(System.Text.Encoding.UTF8.GetBytes(fragment)); file.Flush(true); }
        File.Move(Path.Combine(run,"approved.ks.tmp"), Path.Combine(run,"approved.ks"));
        SaveOperation(new(plan.Id,"Approved","Exact disk identity revalidated; releasing Anaconda",DateTimeOffset.UtcNow));
        plans.Clear();
        try
        {
            await storage.RestoreReadOnlyStates();
            var start = await Processes.Run("systemctl", ["start", "--no-block", "xur-install.service"]);
            if (start.ExitCode != 0) throw new IOException();
            SaveOperation(operation! with { Stage = "Installing", Message = "Anaconda is installing the approved disk", Updated = DateTimeOffset.UtcNow });
        }
        catch { SaveOperation(operation! with { Stage = "Failed", Message = "Installer release failed; manual review required", Updated = DateTimeOffset.UtcNow }); }
        return Results.Ok(operation);
    }
    finally { gate.Release(); }
});
app.MapGet("/display-consoles",()=>Results.Json(new{error=displayConsoles.Error}));
var dataStorage=new DataStorage(stateDir);
if(!installer)await dataStorage.RestoreLocalMounts();
var recipeCatalog=new RecipeCatalog(Environment.GetEnvironmentVariable("XUR_CATALOG") ?? "/usr/share/xur/catalog",Path.Combine(stateDir,"catalog-selected"));
var workloads=new WorkloadRuntime(Path.Combine(stateDir,"workloads"),recipeCatalog,displayConsoles,dataStorage){IndependentT3=true};
if(!installer)LinkStreaming.Map(app,workloads,stateDir);
if(!installer)
{
    workloads.NetworkShares.CleanInterruptedPassword();
    try{await workloads.NetworkShares.UpgradeMountUnits();}
    catch(Exception e){applicationLog.Write("NetworkShares",Microsoft.Extensions.Logging.LogLevel.Warning,"Could not refresh SMB mount settings. "+Redaction.Logs(e.Message));}
}
app.MapNetworkShares(workloads,installer);
var persisted=new PersistedCompute(stateDir,new PersistedRuntime(workloads),workloads.StartPersisted);
workloads.Compute=persisted;
if(!installer)
{
    try{await workloads.InitializeRoboticsSetup();}
    catch(Exception error)
    {
        applicationLog.Write("RoboticsContainerSetup",Microsoft.Extensions.Logging.LogLevel.Error,
            "Robotics container setup requires inspection; gamepads remain reserved. "+Redaction.Logs(error.Message));
    }
}
var storageUsage=new StorageUsage(metrics,storage:dataStorage);
var modelAvatars=new ModelAvatarCache(stateDir);
var modelLibrary=new ModelLibrary(stateDir,dataStorage,avatars:modelAvatars);
app.MapGet("/storage/move",()=>installer?Results.Conflict():Results.Json(workloads.StorageMove()));
app.MapPost("/storage/estimate",async Task<IResult>(DataStorageRequest request)=>{
    if(installer)return Results.Conflict();
    try{return Results.Json(await dataStorage.Estimate(request));}
    catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException){return Results.Conflict(new{error=e.Message});}
});
app.MapPost("/storage/protect-container-drive",async Task<IResult>(ProtectDriveRequest request)=>{
    if(installer||workloads.StorageMoveBusy)return Results.Conflict(new{error="Drive protection is unavailable while storage is busy."});
    try{await dataStorage.ProtectContainerDrive(request);return Results.Json(true);}
    catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException){return Results.Conflict(new{error=e.Message});}
});
app.MapGet("/storage/locations",async Task<IResult>(CancellationToken cancellation)=>{
    if(installer)return Results.Conflict();
    try{return Results.Json(workloads.StorageStatus(await dataStorage.Status(cancellation)));}
    catch(Exception e)when(e is InvalidOperationException or IOException){return Results.Conflict(new{error=e.Message});}
});
// Only the control service's reviewed path can carry permission to stop services.
app.MapPost("/storage/locations",(DataStorageRequest request)=>StartStorageMove(request,[]));
app.MapPost("/storage/move",(StorageExecution move)=>StartStorageMove(move.Request,move.Services));
async Task<IResult> StartStorageMove(DataStorageRequest request,StorageService[] services)
{
    if(installer)return Results.Conflict();
    try
    {
        var id=await workloads.MoveStorage(request,()=>{StationFiles.InvalidateSizes();storageUsage.Invalidate();modelLibrary.Invalidate();},services);
        return Results.Accepted(value:new {id});
    }
    catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
}
app.MapGet("/unsloth/status",async()=>installer?Results.Conflict():Results.Json(await workloads.UnslothStatus()));
app.MapPost("/unsloth/password",async Task<IResult>()=>{
    if(installer)return Results.Conflict();
    try{return Results.Json(await workloads.UnslothPassword());}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
var containers=new ContainerLibrary(stateDir){StorageBusy=()=>workloads.StorageMoveBusy||dataStorage.Busy};
var t3Os=new T3OsService(()=>installer||workloads.StorageMoveBusy||dataStorage.Busy||
    File.Exists(Path.Combine(stateDir,"app","maintenance")),app.Lifetime.ApplicationStopping);
dataStorage.ContainerJobsBusy=()=>containers.Busy||t3Os.UsesStorage;
if(!installer)_=Task.Run(t3Os.Watch);
app.MapGet("/t3os/status",()=>installer?Results.Conflict():Results.Json(t3Os.Status()));
app.MapPost("/t3os/models", async Task<IResult> (T3OpenCodeSetup catalog) =>
{
    if (installer) return Results.Conflict();
    try { return Results.Json(await t3Os.SyncModels(catalog)); }
    catch (T3OsException e) { return Results.Conflict(new { error = e.Message }); }
});
app.MapPost("/t3os/screens", async Task<IResult> (T3OsScreenRequest request, CancellationToken stop) =>
{
    if (installer || !request.Valid()) return Results.BadRequest();
    try { return Results.Json(await t3Os.Screens(request, stop)); }
    catch (T3OsException e) { return Results.Conflict(new { error = e.Message }); }
});
app.MapPost("/t3os/{action}",async Task<IResult>(string action)=>{
    if(installer)return Results.Conflict();
    try
    {
        if(action=="pair")return Results.Json(await t3Os.Pair());
        _=t3Os.Begin(action);
        return Results.Accepted(value:t3Os.Status());
    }
    catch(T3OsException e){return Results.Conflict(new{error=e.Message});}
});
var t3Service=new T3PersistedService(persisted,recipeCatalog,workloads,containers);
var t3Runtime=new T3RuntimeMode(stateDir,async mode=>{
    var service=persisted.Services().Single(s=>s.Id==T3PersistedService.Id);
    await workloads.NativeT3.Home(service.Workload);
    if(service.Enabled)await workloads.PrepareT3Runtime(service.Workload,mode);
},async()=>{
    persisted.Retry(T3PersistedService.Id);
    await persisted.Reconcile();
    var service=persisted.Services().Single(s=>s.Id==T3PersistedService.Id);
    if(service.Error!=null)throw new InvalidOperationException(service.Error);
});
workloads.T3Runtime=t3Runtime;
if(!installer)
{
    t3Service.Discover();
    _=Task.Run(async()=>{
        var token=app.Lifetime.ApplicationStopping;
        try
        {
            while(!token.IsCancellationRequested)
            {
                if(!File.Exists(Path.Combine(stateDir,"app","maintenance")))
                {
                    t3Service.Discover();
                    t3Runtime.Resume();
                    try{await persisted.Reconcile(token);}
                    catch(Exception e) when(e is not OperationCanceledException){applicationLog.Write("PersistedCompute",Microsoft.Extensions.Logging.LogLevel.Error,Redaction.Logs(e.Message));}
                }
                await Task.Delay(2000,token);
            }
        }
        catch(OperationCanceledException) when(token.IsCancellationRequested){}
    });
}
app.MapGet("/persisted-compute",()=>installer?Results.Conflict():Results.Json(persisted.Services()));
app.MapPost("/persisted-compute/{id}/enabled",(string id,PersistedServiceEnabled request)=>{
    if(installer)return Results.Conflict();
    try{return Results.Json(persisted.SetEnabled(id,request.Enabled));}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
app.MapPost("/persisted-compute/{id}",(string id,PersistedServiceSelection request)=>{
    if(installer)return Results.Conflict();
    try
    {
        var recipe=recipeCatalog.Recipes.SingleOrDefault(r=>r.Id==request.RecipeId)??throw new InvalidOperationException("Select a prepared container.");
        if(T3CodeWorkload.Is(recipe)&&id!=T3PersistedService.Id)throw new InvalidOperationException("T3 Code uses its existing service identity.");
        var existing=workloads.SavedWorkloads().SingleOrDefault(w=>w.Recipe.Id==recipe.Id);
        if(existing!=null&&!T3CodeWorkload.Is(recipe))throw new InvalidOperationException("Conversion of active profile containers is not available yet.");
        return Results.Json(persisted.Register(id,existing??new("persisted-"+id,recipe.Name,recipe,[],id)));
    }
    catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
app.MapPost("/t3-code/enabled",(T3CodeEnabled request)=>{
    if(installer)return Results.Conflict();
    try{
        if(request.Enabled)t3Runtime.AcknowledgeFailure();
        return Results.Json(t3Service.Enable(request.Enabled));
    }catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
using var t3Setup=new T3Setup(workloads);
app.MapPost("/t3-code/setup",async Task<IResult>(T3SetupRequest request)=>{
    if(installer)return Results.Conflict();
    try{return request.Action=="statuses"?Results.Json(await t3Setup.Statuses(request)):Results.Json(await t3Setup.Execute(request));}
    catch(Exception e)when(e is InvalidOperationException or IOException or TimeoutException){return Results.Conflict(new{error=e is InvalidOperationException?e.Message:"T3 setup is unavailable. Check the workload and retry."});}
});
app.MapGet("/t3-code/status",async()=>installer?Results.Conflict():Results.Json(await t3Service.Status()));
app.MapGet("/t3-code/runtime",()=>installer?Results.Conflict():Results.Json(t3Runtime.Read()));
app.MapPost("/t3-code/runtime",(T3RuntimeRequest request)=>{
    if(installer||File.Exists("/var/lib/xur/app/maintenance"))return Results.Conflict();
    try
    {
        if(!persisted.Services().Any(s=>s.Id==T3PersistedService.Id))throw new InvalidOperationException("Install T3 Code first.");
        return Results.Json(t3Runtime.Change(request.Mode));
    }
    catch(Exception e)when(e is InvalidOperationException or IOException){return Results.Conflict(new{error=Redaction.Logs(e.Message)});}
});
app.MapGet("/t3-code/storage",()=>installer?Results.Conflict():Results.Json(workloads.T3Storage.Read()));
app.MapPost("/t3-code/storage",async Task<IResult>(T3StorageConfig request)=>{
    if(installer||File.Exists("/var/lib/xur/app/maintenance"))return Results.Conflict();
    try
    {
        var service=persisted.Services().SingleOrDefault(s=>s.Id==T3PersistedService.Id);
        if(service==null)return Results.Conflict(new{error="Install T3 Code first."});
        return await t3Runtime.ChangeSettings(async()=>{
            var config=await workloads.SetT3Storage(request);
            // Reconcile the same home and enabled intent in either runtime.
            persisted.Retry(T3PersistedService.Id);
            return Results.Json(config);
        });
    }
    catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException)
    {return Results.Conflict(new{error=Redaction.Logs(e.Message)});}
});
app.MapPost("/t3-code/pair",async Task<IResult>()=>{
    if(installer)return Results.Conflict();
    try{return Results.Json(await workloads.PairT3Code());}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
app.MapPost("/t3-code/prepare",(T3CodePrepareRequest request)=>{
    if(installer || File.Exists("/var/lib/xur/app/maintenance"))return Results.Conflict(new{error="Container preparation is unavailable during setup or an app update."});
    try
    {
        // A stale install tab must not create a second home after installation.
        if(request.Volume==null&&recipeCatalog.Recipes.Any(T3CodeWorkload.Is))return Results.Json(new{stage="Ready"});
        return Results.Json(containers.Prepare(T3CodeWorkload.Prepare(request.Volume)));
    }
    catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
app.MapGet("/container-jobs",(string? id)=>installer?Results.Conflict():Results.Json(containers.Jobs(id)));
app.MapJobs(installer,()=>workloads.FileTransfer,containers.Summaries);
app.MapGet("/container-volumes",async()=>installer?Results.Conflict():Results.Json(await ContainerLibrary.Volumes()));
app.MapPost("/container-jobs",(ContainerPrepareRequest request)=> {
    if(installer || File.Exists("/var/lib/xur/app/maintenance"))return Results.Conflict(new {error="Container preparation is unavailable during setup or an app update."});
    try {return Results.Json(containers.Prepare(request));}catch(InvalidOperationException e){return Results.Conflict(new {error=e.Message});}
});
var modelCatalog=new ModelCatalog(stateDir,discovery:gpuDiscovery);
app.MapGet("/workstations/{id}/graphics",async Task<IResult>(string id)=>{if(installer)return Results.Conflict();try{return Results.Json(await workloads.Graphics(id));}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}});
app.MapGet("/workstations/{id}/screenshot",async Task<IResult>(HttpContext context,string id)=>{
    context.Response.Headers.CacheControl="no-store";context.Response.Headers["X-Content-Type-Options"]="nosniff";
    if(installer)return Results.Conflict();
    try{return Results.File(await workloads.Screenshot(id,context.RequestAborted),"image/png");}
    catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
    catch(Exception e) when(e is IOException or System.ComponentModel.Win32Exception or OperationCanceledException&&!context.RequestAborted.IsCancellationRequested){return Results.Conflict(new{error="Desktop capture is unavailable. Refresh the preview shortly."});}
});
app.MapGet("/workstations/{id}/display",async Task<IResult>(string id)=>{try{return Results.Json(await workloads.Display(id,null));}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}});
app.MapPost("/workstations/{id}/display",async Task<IResult>(string id,StationDisplayRequest request)=>{if(installer)return Results.Conflict();try{return Results.Json(await workloads.Display(id,request));}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}});
app.MapGet("/workstations",async Task<IResult>()=>installer?Results.Conflict():Results.Json(await workloads.StreamingStatus()));
app.MapPost("/workstations/{id}/desktop", async Task<IResult> (string id, CancellationToken stop) =>
{
    if (installer) return Results.Conflict();
    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
    timeout.CancelAfter(TimeSpan.FromSeconds(165));
    try { return Results.Json(await workloads.OpenDesktop(id, timeout.Token)); }
    catch (Exception e) when (e is IOException or HttpRequestException or InvalidOperationException or
        JsonException or KeyNotFoundException or OperationCanceledException)
    {
        return Results.Conflict(new { error = e is InvalidOperationException ? e.Message :
            "Could not connect to Moonlight Web. Check that streaming is ready and try again." });
    }
});
app.MapGet("/workstations/{id}/pairings",async Task<IResult>(string id)=>{try{return Results.Json(await workloads.Pairings(id));}catch(Exception e) when(e is InvalidOperationException or HttpRequestException or IOException or JsonException or TaskCanceledException){return Results.Conflict(new{error="Load the workstation and start streaming before pairing."});}});
app.MapPost("/workstations/{id}/pair",async Task<IResult>(string id,StationPairRequest request)=>{if(installer)return Results.Conflict();try{await workloads.Pair(id,request);return Results.Ok();}catch(Exception e) when(e is InvalidOperationException or HttpRequestException or IOException or JsonException or TaskCanceledException){return Results.Conflict(new{error=e is InvalidOperationException?e.Message:"Pairing service is unavailable."});}});
app.MapPost("/workstations/{id}/stream",async Task<IResult>(string id)=>{if(installer)return Results.Conflict();try{await workloads.StartStreaming(id);return Results.Ok();}catch(Exception e) when(e is InvalidOperationException or IOException){return Results.Conflict(new{error=e.Message});}});
app.MapPost("/workstations/{id}/stream/restart",async Task<IResult>(string id)=>{if(installer)return Results.Conflict();try{await workloads.StartStreaming(id,restart:true);return Results.Ok();}catch(Exception e) when(e is InvalidOperationException or IOException){return Results.Conflict(new{error=e.Message});}});
app.MapGet("/station-allocations",()=>Results.Json(StationSeats.Status()));
app.MapGet("/profile-switcher/session/{uid:int}",async Task<IResult>(int uid)=> {
    var session=installer?null:StationSeats.SwitcherSession(uid);
    if(session==null || (await Processes.Run("systemctl",["is-active","xur-station-"+session.WorkloadId+".service"],5)).ExitCode!=0)return Results.NotFound();
    return Results.Json(session);
});
app.MapGet("/station-devices",async Task<IResult>()=>installer?Results.Conflict():Results.Json(StationDeviceInventoryReader.Read(await gpuDiscovery.Devices())));
StationFiles.Map(app,installer,workloads);
var steamStorage=new SteamStorage(Path.Combine(stateDir,"steam-storage"));
app.MapGet("/steam-storage",()=>installer?Results.Conflict():Results.Json(steamStorage.Status()));
if(!installer)_=Task.Run(()=>steamStorage.Run(app.Lifetime.ApplicationStopping));
var stationAccounts=new StationAccounts();
app.MapGet("/station-users",()=>installer?Results.Conflict():Results.Json(StationAccounts.Read()));
app.MapPost("/station-users",async Task<IResult>(StationUserCreate request)=>{
    if(installer)return Results.Conflict();
    try{return Results.Json(await stationAccounts.Create(request.Name));}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
if(!installer){_=Task.Run(workloads.RestoreStations);_=Task.Run(()=>workloads.WatchClients(app.Lifetime.ApplicationStopping));_=Task.Run(()=>StationSeats.Watch(app.Lifetime.ApplicationStopping));}
if(!installer)
{
    app.MapGet("/thin-clients",async()=>Results.Json(await workloads.ThinClientStatus()));
    app.MapPost("/thin-clients/start",async Task<IResult>(ThinClientLaunch request)=>{
        try{await workloads.LaunchThinClient(request);return Results.Accepted();}
        catch(InvalidOperationException e){return Results.Conflict(new{error=Redaction.Logs(e.Message)});}
    });
}
async Task<IResult> CatalogCall(Func<Task<object>> action)
{
    if(installer)return Results.Conflict();
    try{return Results.Json(await action());}
    catch(Exception e) when(e is InvalidOperationException or HttpRequestException or JsonException){return Results.Conflict(new{error=Redaction.Logs(e.Message)});}
}
app.MapGet("/catalog/search",(string? q,string? engine)=>CatalogCall(async()=>await modelCatalog.Search(q,engine??"llama.cpp")));
app.MapGet("/catalog/options",(string model,string? engine,string? revision)=>CatalogCall(async()=>await modelCatalog.Options(model,engine??"llama.cpp",revision)));
app.MapPost("/catalog/resolve",(ModelSelection selection)=>CatalogCall(async()=>await modelCatalog.Resolve(selection)));
app.MapGet("/workloads",async (HttpRequest request)=>Results.Json(
    request.Headers["X-Xur-GPU-Inventory"] == "snapshot"
        ? await workloads.ObserveForDisplay(await gpuDiscovery.Devices())
        : await workloads.Observe()));
app.MapGet("/workloads/{id}/logs",async(string id)=>Results.Text(await workloads.Logs(id)));
app.MapPost("/workloads/prepare",async (Workload[] request)=>{if(installer)return Results.Conflict();try{await workloads.Prepare(request);return Results.Ok();}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}});
app.MapPost("/workloads/start",async(RuntimeStart request)=> {
    if(installer)return Results.Conflict();
    try {return Results.Json(await workloads.Start(request.Workload));}catch(InvalidOperationException e){return Results.Conflict(new {error=e.Message});}
});
app.MapPost("/workloads/stop",async(RuntimeStop request)=> {
    if(installer)return Results.Conflict();
    try {await workloads.Stop(request);return Results.Ok();}catch(InvalidOperationException e){return Results.Conflict(new {error=e.Message});}
    catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException)
    {
        app.Logger.LogError(e,"Workstation or container stop failed for {WorkloadId}",request.Id);
        return Results.Json(new {error="The agent could not finish stopping the workload. Open Diagnostics for the stop failure. Device ownership is retained until release is verified."},statusCode:500);
    }
});
app.MapGet("/application-health",()=>Results.Json(new {id=ApplicationIdentity.Id,busy=containers.Busy||workloads.StorageMoveBusy||t3Os.Busy}));
app.MapGet("/application-updates",async Task<IResult>(CancellationToken ct)=> {
    if(installer)return Results.Conflict();
    try{return Results.Json(await appStatus.Read(ct));}
    catch(InvalidOperationException e){return Results.Json(new{error=e.Message},statusCode:503);}
});
app.MapPost("/application-updates",async Task<IResult>(ApplicationUpdateRequest request)=> {
    if(installer)return Results.Conflict();
    try{await appUpdates.Act(request);appStatus.Invalidate();return Results.Accepted();}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
var gpuChecks = new GpuChecks(() => gpuDiscovery.Devices());
app.MapGet("/gpu-checks", async Task<IResult> () =>
    installer ? Results.Conflict() : Results.Json(await gpuChecks.Inventory()));
app.MapPost("/gpu-checks", async Task<IResult> (CancellationToken token) =>
    installer ? Results.Conflict() : Results.Json(await gpuChecks.Run(token)));
var gpuPower=new GpuPower(stateDir);
if(!installer)_=Task.Run(()=>gpuPower.Run(app.Lifetime.ApplicationStopping));
app.MapGet("/gpu-power",async Task<IResult>()=>installer?Results.Conflict():Results.Json(await gpuPower.Status(await gpuDiscovery.Devices())));
app.MapPost("/gpu-power",async Task<IResult>(GpuPowerRequest request)=> {
    if(installer)return Results.Conflict();
    try{await gpuPower.Set(request);return Results.Ok();}
    catch(Exception e) when(e is InvalidOperationException or IOException or UnauthorizedAccessException){return Results.Conflict(new {error=e is InvalidOperationException?e.Message:"Could not save the GPU power setting."});}
});
if(!installer)try{await TelemetryService.Ensure();}
catch(Exception e){applicationLog.Write("TelemetryStorage",Microsoft.Extensions.Logging.LogLevel.Error,Redaction.Logs(e.Message));}
var gpuMonitor=new GpuMonitor(stateDir,metrics,gpuDiscovery);
if(!installer)_=Task.Run(()=>gpuMonitor.Run(app.Lifetime.ApplicationStopping));
app.MapGet("/gpu-telemetry/sample",async()=>installer?Results.Conflict():Results.Json(await gpuMonitor.Sample()));
app.MapGet("/gpu-telemetry/latest",IResult ()=>installer?Results.Conflict():Results.Json(gpuMonitor.Latest()));
app.MapGet("/gpu-telemetry",async(int? minutes,CancellationToken ct)=>installer?Results.Conflict():Results.Json(await gpuMonitor.Read(minutes??15,ct)));
new StorageExplorer().Map(app,installer);
var storageTrim=new StorageTrim(stateDir);
app.MapGet("/storage/trim",async Task<IResult>(CancellationToken cancellation)=>{if(installer)return Results.Conflict();try{return Results.Json(await storageTrim.Read(cancellation));}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}});
app.MapPost("/storage/trim",async Task<IResult>(TrimRequest request)=>{if(installer)return Results.Conflict();try{return Results.Json(await storageTrim.Start(request.Id),statusCode:202);}catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}});

if(!installer)_=Task.Run(()=>storageUsage.Run(app.Lifetime.ApplicationStopping));
app.MapGet("/storage-usage",()=>installer?Results.Conflict():Results.Json(storageUsage.Status()));
app.MapPost("/storage-usage/refresh",async Task<IResult>()=>{
    if(installer)return Results.Conflict();
    await dataStorage.RestoreLocalMounts();
    return Results.Json(storageUsage.Status(true));
});

if(!installer)modelLibrary.Load();
app.MapGet("/models",()=>installer?Results.Conflict():Results.Json(modelLibrary.Status()));
app.MapGet("/models/avatars/{publisher}",IResult(string publisher)=>
    !installer&&modelAvatars.Read(publisher) is {} image?Results.File(image.Bytes,image.Type):Results.NotFound());
app.MapPost("/models/scan",()=>{if(installer)return Results.Conflict();modelLibrary.Start(true);return Results.Accepted();});
app.MapModelStorage(modelLibrary,workloads,installer,()=>{StationFiles.InvalidateSizes();storageUsage.Invalidate();});
var networkUsage=new NetworkUsage(metrics);if(!installer)_=Task.Run(()=>networkUsage.Run(app.Lifetime.ApplicationStopping));
app.MapGet("/network-usage",async(int? minutes,CancellationToken ct)=>Results.Json(await networkUsage.Read(minutes??15,ct)));
var monitor=new SystemMonitor();
if(!installer)_=Task.Run(async()=>{try{await updates.Initialize(app.Lifetime.ApplicationStopping);}catch(Exception e){applicationLog.Write("UpdateSchedule",Microsoft.Extensions.Logging.LogLevel.Error,Redaction.Logs(e.Message));}});
app.MapGet("/update-all",async Task<IResult>(CancellationToken ct)=> {
    if(installer)return Results.Conflict();
    try{return Results.Json(await allStatus.Read(ct));}
    catch(InvalidOperationException e){return Results.Json(new{error=e.Message},statusCode:503);}
});
app.MapPost("/update-all",async Task<IResult>()=> {
    if(installer)return Results.Conflict();
    try{await updateAll.Start();allStatus.Invalidate();osStatus.Invalidate();appStatus.Invalidate();return Results.Accepted();}catch(InvalidOperationException e){return Results.Conflict(new{error=e.Message});}
});
var toolUpdates=new ToolUpdateInventory();
app.MapGet("/tool-updates",async Task<IResult>()=>installer?Results.Conflict():Results.Json(await toolUpdates.Read()));
app.MapGet("/updates",async Task<IResult>(CancellationToken ct)=> {
    if(installer)return Results.Conflict();
    try{return Results.Json(await osStatus.Read(ct));}
    catch(InvalidOperationException e){return Results.Json(new{error=e.Message},statusCode:503);}
});
app.MapGet("/updates/window",IResult ()=> {
    if(installer)return Results.Conflict();
    // Page rendering never waits for a deployment probe, even on cold start.
    var current=osStatus.Current;
    return Results.Json(new UpdateNotice(current?.Window,current!=null));
});
app.MapGet("/updates/progress",IResult ()=> {
    if(installer)return Results.Conflict();
    return Results.Json(UpdateProgress.From(osStatus.Current,appStatus.Current,allStatus.Current));
});
app.MapPost("/updates",async Task<IResult>(OsUpdateAction request)=> {
    if(installer)return Results.Conflict();
    try{await updates.Start(request);osStatus.Invalidate();return Results.Accepted();}
    catch(InvalidOperationException e){return Results.Conflict(new {error=e.Message});}
});
app.MapGet("/system",async()=>Results.Json(await monitor.Observe()));
app.MapPost("/runtime/action",async(ServiceAction request)=> {
    if(installer || !SystemMonitor.Managed(request.Name) || request.Action is not ("start" or "stop" or "restart"))return Results.BadRequest();
    var observed=await monitor.Observe();
    if(!observed.Services.Any(s=>s.Name==request.Name && s.Managed))return Results.NotFound();
    var result=await Processes.Run("systemctl",[request.Action,request.Name],60);
    return result.ExitCode==0 ? Results.Ok() : Results.Problem("Service action failed. Check the system logs.");
});
app.MapPower(()=>operation?.Stage=="Installing",()=>installer?Task.FromResult(false):updates.PowerBlocked());
await app.StartAsync();
_=Task.Run(()=>displayConsoles.Run(app.Lifetime.ApplicationStopping));
File.SetUnixFileMode(socket, UnixFileMode.UserRead | UnixFileMode.UserWrite);
WebApplication? diagnosticsApi=null;
using var diagnosticAgent=LocalClient.Create(socket);
using var diagnosticConsole=LocalClient.Create(Path.Combine(run,"control.sock"));
diagnosticAgent.Timeout=TimeSpan.FromSeconds(90);diagnosticConsole.Timeout=TimeSpan.FromSeconds(90);
diagnosticAgent.MaxResponseContentBufferSize=2*1024*1024;diagnosticConsole.MaxResponseContentBufferSize=2*1024*1024;
System.Security.Cryptography.X509Certificates.X509Certificate2? diagnosticCertificate=null;
if (installer)
{
    await storage.DiscoverAnswers();
    diagnosticsStatus=diagnosticsStatus with{AllowControl=storage.Diagnostics?.AllowControl==true};
    try
    {
        await diagnosticSsh.Configure(storage.Diagnostics);
        if(diagnosticSsh.Enabled)Console.Error.WriteLine("Installer diagnostic SSH enabled on port 22 for root with configured public keys only.");
        diagnosticsStatus=diagnosticsStatus with{SshEnabled=diagnosticSsh.Enabled};
        PublishDiagnosticsStatus();
    }
    catch(Exception e){diagnosticsStatus=diagnosticsStatus with{SshError="Diagnostic SSH could not start: "+e.GetType().Name};Console.Error.WriteLine(diagnosticsStatus.SshError);}
    if(storage.DiagnosticError.Length>0)Console.Error.WriteLine(storage.DiagnosticError);
    if(storage.Diagnostics is {} diagnosticConfiguration)
    {
        _=Task.Run(()=>bootDisplayHistory.Run(app.Lifetime.ApplicationStopping));
        try
        {
            diagnosticCertificate=InstallerDiagnosticsApi.Certificate(run);
            diagnosticsApi=InstallerDiagnosticsApi.Create(diagnosticConfiguration,diagnosticCertificate,diagnosticAgent,diagnosticConsole);
            await diagnosticsApi.StartAsync(app.Lifetime.ApplicationStopping);
            diagnosticsStatus=diagnosticsStatus with{ApiEnabled=true,AllowControl=diagnosticConfiguration.AllowControl};
            PublishDiagnosticsStatus();
            Console.Error.WriteLine("Installer diagnostics HTTPS port 9443 enabled; certificate SHA256: "+diagnosticCertificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256));
            if((await Processes.Run("systemctl",["is-active","firewalld"],5)).ExitCode==0)
            {
                var firewall=await Processes.Run("firewall-cmd",["--add-port=9443/tcp"],10);
                if(firewall.ExitCode!=0)Console.Error.WriteLine("Diagnostic firewall port could not be opened.");
            }
        }
        catch(Exception e){Console.Error.WriteLine("Installer diagnostic API could not start: "+e.GetType().Name);}
    }
    PublishDiagnosticsStatus();
    if(storage.BootstrapToken is { } bootstrapToken)
    {
        using var tokenFile=new FileStream(Path.Combine(run,"bootstrap-token"),new FileStreamOptions {Mode=FileMode.Create,Access=FileAccess.Write,UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite});
        using var writer=new StreamWriter(tokenFile);await writer.WriteAsync(bootstrapToken);
    }
    if(storage.Answer is {Network.Length:>0} answer)
    {
        try
        {
            var devices=await networkSettings.Devices();
            var targets=answer.Network.Select(n=>NetworkSettings.Resolve(n,devices).Interface).ToArray();
            if(targets.Distinct().Count()!=targets.Length)throw new InvalidOperationException("The answer selects one network adapter more than once.");
            foreach(var configuration in answer.Network)await networkSettings.Apply(configuration,answer:true);
            storage.NetworkConfigured();
        }
        catch(Exception e){storage.AnswerFailed("Answer networking failed: "+Redaction.Logs(e.Message));}
    }
}
_ = Task.Run(async () => {
    while (!app.Lifetime.ApplicationStopping.IsCancellationRequested)
    {
        await Task.Delay(2000);
        if (!installer || operation?.Stage != "Installing") continue;
        try
        {
            var result = await Processes.Run("systemctl", ["show", "xur-install.service", "--property=ActiveState,Result"]);
            var observed=InstallationDiagnostics.Observe(operation,run,result.Output);
            if(observed!=operation)
            {
                SaveOperation(observed);
                if(observed.Stage=="Failed")
                {
                    logExport="Saving diagnostic logs to the installer USB…";
                    _=Task.Run(async()=> {
                        try
                        {
                            var media=(await usbLogs.List()).Where(v=>v.InstallerMedia).ToArray();
                            logExport=media.Length==1?(await usbLogs.Save(media[0].Id,await InstallationReport())).Message:
                                "Automatic log export unavailable: no single writable installer USB volume. Use Save logs to USB with another flash drive.";
                        }
                        catch(Exception e) when(e is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException or JsonException or System.ComponentModel.Win32Exception){logExport="Automatic USB log export failed: "+Redaction.Logs(e.Message)+" Use Save logs to USB to retry.";}
                    });
                }
            }
        }
        catch { /* Poll failure is not installation success. */ }
    }
});
await app.WaitForShutdownAsync();
if(diagnosticsApi!=null){await diagnosticsApi.StopAsync();await diagnosticsApi.DisposeAsync();}
if(installer)
{
    await diagnosticSsh.Stop();
    diagnosticsStatus=diagnosticsStatus with{ApiEnabled=false,SshEnabled=false};
    PublishDiagnosticsStatus();
}
else await installedDiagnosticSsh.Set(new(false));
diagnosticCertificate?.Dispose();
record PlanRequest(string Path);

record PersistedServiceSelection(string RecipeId);
record PersistedServiceEnabled(bool Enabled);
