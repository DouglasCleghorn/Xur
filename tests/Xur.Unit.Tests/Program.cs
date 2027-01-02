using Xur.Control;
using Xur.Domain;
if(args is ["--terminal-probe",var terminal])
{
    string Tty() => File.ReadAllText("/proc/self/stat").Split(") ",2)[1].Split(' ')[4];
    if(Tty()!="0")throw new Exception("Probe must start without a controlling terminal");
    using(var output=LocalConsole.OpenDevice(terminal,FileAccess.Write))
    using(var input=LocalConsole.OpenDevice(terminal,FileAccess.Read))
    {
        LocalConsole.ConfigureInput(output);
        if(Tty()!="0")throw new Exception("Opening console acquired a controlling terminal");
    }
    Console.WriteLine("Console daemon remains detached from the terminal");return;
}
if(args is ["--password-probe",var expected]) { Console.WriteLine("Ready");var value=ConsolePassword.Read();if(value!=(expected=="cancel"?"/cancel":"  correct horse "))throw new Exception("Password input mismatch");Console.WriteLine("Matched");return; }
if(args is ["--updates-fixture"]) { await UpdatesRender.Run();return; }
if(args is ["--workload-settings-smoke"]) { await WorkloadSettingsSmoke.Run();return; }
if(args is ["--station-timezone"]) { Console.WriteLine(Xur.Agent.TimezoneSettings.StationEnvironment);return; }
if(args is ["--station-units-smoke"]) { await StationUnitsTests.Smoke();return; }
if(args is ["--cancellation-render",var cancelOutput]) { await CancellationRender.Run(cancelOutput);return; }
if(args is ["--control-panel-render",var homeOutput]) { await ControlPanelRender.Run(homeOutput);return; }
if(args is ["--website-render",var websiteOutput]) { await ControlPanelRender.Run(websiteOutput, documentation:true);return; }
if(args is ["--console-overlay-render",var overlayOutput]) { ConsoleKeyboardOverlayTests.Capture(overlayOutput);return; }
var results = new List<string>();
void Check(bool value,string name) { if(!value) throw new Exception(name); results.Add(name); }
if(args is ["--thin-clients"]){await StreamingClientTests.ThinClientTests(Check);Console.WriteLine(string.Join("\n",results));return;}
if(args is ["--moonlight-web"]){await MoonlightWebTests.Run(Check);Console.WriteLine(string.Join("\n",results));return;}
if(args is ["--moonlight" or "--streaming-clients"]){await StreamingClientTests.Run(Check);Console.WriteLine(string.Join("\n",results));return;}
if(args is ["--nvml",var fixture]){await NvmlTests.Driver(fixture,Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="NVML",passed=results}));return;}
if(args is ["--cuda",var driver]){GpuChecksTests.Driver(driver,Check);Console.WriteLine(string.Join("\n",results));return;}
if(args is ["--gpu-checks"]){await GpuChecksTests.Run(Check);Console.WriteLine(string.Join("\n",results));return;}
if(args is ["--video-lab"]){await VideoLabTests.Run(Check);Console.WriteLine(string.Join("\n",results));return;}
if(args is ["--files"]){await FileEndpointTests.Run(Check);await FolderSizeCacheTests.Run(Check);ClientLibraryTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="Files",passed=results}));return;}
if(args is ["--update-schedule"]){await UpdateScheduleTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="UpdateSchedule",passed=results}));return;}
if(args is ["--telemetry"]){await TelemetryTests.Run(Check);await ModelLabTests.Run(Check);await ModelLabApiTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="Telemetry",passed=results}));return;}
if(args is ["--telemetry-server",var telemetrySocket]){using var metricsHttp=Xur.IO.HttpClients.Unix(telemetrySocket,TimeSpan.FromSeconds(30));var store=new VictoriaMetrics(metricsHttp);await TelemetryTests.Run(Check,store);await ModelLabTests.Run(Check,store);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="VictoriaMetrics",passed=results}));return;}
if(args is ["--manager-account"]){AccountTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="ManagerAccount",passed=results}));return;}
if(args is ["--robotics"]){await RoboticsTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="Robotics",passed=results}));return;}
if(args is ["--installer-progress",var installerOutput]){InstallationDiagnosticsTests.Run(Check);await ConsoleSetupTests.Run(Check,installerOutput);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="InstallerProgressLayout",passed=results}));return;}
if(args is ["--profile-access"]){await ProfileAccessTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="ProfileAccess",passed=results}));return;}
if(args is ["--console-gamepad"]){await ConsoleGamepadTests.Run(Check);ConsoleStickKeyboardTests.Run(Check);ConsoleKeyboardOverlayTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="ConsoleGamepad",passed=results}));return;}
if(args is ["--display-power"]){await DisplayPowerTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="DisplayPower",passed=results}));return;}
if(args is ["--gpu-power"]){await GpuPowerTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="GpuPower",passed=results}));return;}
if(args is ["--audio-cpp"]){await AudioCppTests.Run(Check);await ModelImageUpdaterTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="AudioCpp",passed=results}));return;}
if(args is ["--model-catalog"]){await ModelCatalogTests.Run(Check);await MiniMaxH3Tests.Run(Check);await CheckpointFormatTests.Run(Check);await ModelGpuTests.Run(Check);await QEngineTests.Run(Check);await EngineStartupTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="ModelCatalog",passed=results}));return;}
if(args is ["--diagnostic-access"]){await DiagnosticAccessTests.Run(Check,validateOpenSsh:true);ApiKeyTests.Run(Check);await InstallerDiagnosticSshTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="DiagnosticAccess",passed=results}));return;}
if(args is ["--station-controllers"]){StationControllerTests.Run(Check);await StationIdentityTests.Run(Check);await ParallelLoadTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="StationControllers",passed=results}));return;}
if(args is ["--profile-gpus"]){await RecipeGpuSelectionTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="ProfileGpus",passed=results}));return;}
if(args is ["--network-shares"]){await NetworkSharesTests.Run(Check);await NetworkShareMcpTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="NetworkShares",passed=results}));return;}
if(args is ["--data-storage"]){await DataStorageTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="DataStorage",passed=results}));return;}
if(args is ["--container-storage-smoke"] or ["--container-storage-smoke","ext4" or "xfs"]){await DataStorageTests.ContainerSmoke(Check,args.ElementAtOrDefault(1)??"ext4");Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="ContainerStorage",passed=results}));return;}
if(args is ["--model-deletion"]){await ModelDeletionTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="ModelDeletion",passed=results}));return;}
if(args is ["--model-avatars"]){await ModelAvatarTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="ModelAvatars",passed=results}));return;}
if(args is ["--unsloth"]){await UnslothTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="Unsloth",passed=results}));return;}
if(args is ["--t3-mcp"]){await T3McpTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="T3Mcp",passed=results}));return;}
if(args is ["--t3-code"]){await T3CodeTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="T3Code",passed=results}));return;}
if(args is ["--t3os"]){await T3OsTests.Run(Check);Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{suite="t3os",passed=results}));return;}
await AudioCppTests.Run(Check);
await DataStorageTests.Run(Check);
await NetworkSharesTests.Run(Check);
await NetworkShareMcpTests.Run(Check);
await ModelDeletionTests.Run(Check);
await ModelAvatarTests.Run(Check);
await UnslothTests.Run(Check);
await RecipeGpuSelectionTests.Run(Check);
await TelemetryTests.Run(Check);
await T3McpTests.Run(Check);
await T3CodeTests.Run(Check);
await T3OsTests.Run(Check);
await DiagnosticAccessTests.Run(Check);
await RoboticsTests.Run(Check);
StationControllerTests.Run(Check);
await DisplayPowerTests.Run(Check);
await InstallerDiagnosticsTests.Run(Check);
await InstallerDiagnosticSshTests.Run(Check);
await ApplicationLogTests.Run(Check);
await BrowserErrorTests.Run(Check);
await RebootTests.Run(Check);
await RebootAvailabilityTests.Run(Check);
await FileEndpointTests.Run(Check);
await FolderSizeCacheTests.Run(Check);
await StationIdentityTests.Run(Check);
await ParallelLoadTests.Run(Check);
await ProfileAccessTests.Run(Check);
await AgentRuntimeErrorsTests.Run(Check);
FileCleanupTests.Run(Check);
HuggingFaceTests.Run(Check);
AccountTests.Run(Check);
WorkstationUpdateTests.Run(Check);
await NvidiaDeviceTests.Run(Check);
await NvLinkTopologyTests.Run(Check);
StationStreamingTests.Run(Check);
await MoonlightWebTests.Run(Check);
await StreamingClientTests.Run(Check);
await StreamingClientTests.ThinClientTests(Check);
Check(Xur.Agent.ServerPower.Configuration.Contains("--what=sleep ")&&!Xur.Agent.ServerPower.Configuration.Contains("--what=shutdown"),"Server sleep protection leaves reboot and shutdown available");
Check(LocalConsole.WebAddresses([]).Contains("Waiting for network"),"Console explains network address acquisition instead of showing an empty list");
Check(LocalConsole.WebAddresses(["https://192.0.2.1:8443/"]).Contains("192.0.2.1"),"Console shows acquired addresses immediately");
await StationGraphicsTests.Run(Check);
await StationScreenshotTests.Run(Check);
await WorkstationPreviewEndpointTests.Run(Check);
await StationUnitsTests.Run(Check);
await SeatSessionTests.Run(Check);
await HeadlessStationTests.Run(Check);
await ModelLabTests.Run(Check);
await ModelLabApiTests.Run(Check);
await VideoLabTests.Run(Check);
ApiKeyTests.Run(Check);
await StationDeviceAccessTests.Run(Check);
await StationRecoveryTests.Run(Check);
await EngineStartupTests.Run(Check);
await HostObservationTests.Run(Check);
ClientLibraryTests.Run(Check);
await ModelImageUpdaterTests.Run(Check);
await CachedEngineImagesTests.Run(Check);
await ModelGpuTests.Run(Check);
await QEngineTests.Run(Check);
await ModelCatalogTests.Run(Check);
await MiniMaxH3Tests.Run(Check);
await CheckpointFormatTests.Run(Check);
await OmniXpuImageTests.Run(Check);
AmdGpuTargetTests.Run(Check);
await NativeAmdImageTests.Run(Check);
await AutomaticModelsTests.Run(Check);
await EngineRestartPolicyTests.Run(Check);
await ParallelStopGateTests.Run(Check);
await StationNetworkPolicyTests.Run(Check);
await TimezoneTests.Run(Check);
await NtpTests.Run(Check);
await PrepSettingsTests.Run(Check);
await RecoveryBackupTests.Run(Check);
await StationDeviceTests.Run(Check);
ContainerTests.Run(Check);
BootMediaTests.Run(Check);
await HostFilesystemTests.Run(Check);
await SteamStorageTests.Run(Check);
var clock = new Clock(); var auth = new Bootstrap(clock); var code=auth.DisplayCode;
Check(code.Length == 7 && code[3] == '-' && code.Replace("-", "").All(c => "0123456789ABCDEFGHJKMNPQRSTVWXYZ".Contains(c)),"Bootstrap code uses six Crockford Base32 characters in 3-3 format (30 bits)");
Check(auth.Login("xur","wrong").Status == 401,"Wrong bootstrap code rejected");
var valid=auth.Login("xur",code.ToLowerInvariant());
Check(valid.Status==200 && auth.CanSetup(valid.Session),"Valid code creates authenticated session");
Check(auth.Login("xur",code).Status==200 && auth.DisplayCode==code,"Setup code can be reused and remains displayed after login");
var key=System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
var firstBoot=new Bootstrap(clock,signingKey:key);var session=firstBoot.Login("xur",firstBoot.DisplayCode).Session!;
Check(session.Split('.').Length==3 && new Bootstrap(clock,signingKey:key).CanSetup(session),"Signed JWT session survives a new host instance with the persisted key");
Check(!new Bootstrap(clock).CanSetup(session),"Another machine's signing key cannot authorize the JWT");
clock.Now=clock.Now.AddHours(-6);
Check(firstBoot.CanSetup(session),"Anaconda resetting the clock backward does not invalidate an active session");
Check(new Bootstrap(clock,signingKey:key).CanSetup(session),"Session remains valid after a clock correction and installed-host restart");
clock.Now=clock.Now.AddHours(6);
clock.Now=clock.Now.AddHours(9); Check(!auth.CanSetup(valid.Session),"Session expiration enforced");
auth=new Bootstrap(clock); code=auth.DisplayCode; clock.Now=clock.Now.AddMinutes(31);
Check(auth.DisplayCode==code && auth.Login("xur",code).Status==200,"Generated access code remains displayed and usable after 30 minutes");
clock.Now=clock.Now.AddDays(365);
var delayedSetup=auth.Login("xur",code);
Check(auth.DisplayCode==code && delayedSetup.Status==200 && auth.CanSetup(delayedSetup.Session),"Generated access code remains usable after a large forward clock change");
auth=new Bootstrap(clock); for(var i=0;i<5;i++) auth.Login("xur","wrong");
Check(auth.Login("xur",auth.DisplayCode).Status==429,"Global login rate limit enforced even with correct code");
clock.Now=clock.Now.AddSeconds(31); Check(auth.Login("xur",auth.DisplayCode).Status==200,"Rate-limit window resets");
var pending=new Bootstrap(clock);
var initialSession=pending.Login("xur",pending.DisplayCode).Session;
Check(initialSession!=null && !pending.Configured,"Local access code works immediately before storage discovery completes");
clock.Now=clock.Now.AddMinutes(31);
pending.Initialize("A7K-2M9");
Check(pending.DisplayCode=="A7K-2M9" && pending.Login("xur","a7k2m9").Status==200,"Answer token accepts 3-3 or compact input after delayed activation");
Check(pending.CanSetup(initialSession),"Answer token handoff preserves existing browser sessions");
pending.Initialize("B7K2M9");
Check(pending.DisplayCode=="A7K-2M9","Answer token is applied only once per boot");
clock.Now=clock.Now.AddMinutes(31);
Check(pending.DisplayCode=="A7K-2M9" && pending.Login("xur","a7k2m9").Status==200,"Answer-supplied access code remains displayed and usable after 30 minutes");
clock.Now=clock.Now.AddDays(365);
var delayedAnswerSetup=pending.Login("xur","a7k2m9");
Check(pending.DisplayCode=="A7K-2M9" && delayedAnswerSetup.Status==200 && pending.CanSetup(delayedAnswerSetup.Session),"Answer-supplied access code remains usable after a large forward clock change");
Check(pending.CreateAccount(delayedAnswerSetup.Session,"owner","a long test password").Status==200,"Delayed account setup succeeds with the non-expiring access code");
Check(pending.DisplayCode=="" && pending.Login("xur","a7k2m9").Status==401 && !pending.CanSetup(delayedAnswerSetup.Session),"Account creation disables the non-expiring code and its setup session");
Check(!new Xur.Agent.Storage().CanPlan,"Immediate console login cannot bypass pending storage discovery");
Check(Xur.Agent.Storage.ReadBootstrapToken("schemaVersion: 1\nbootstrapToken: A7K2M9\n")=="A7K2M9","Typed bootstrap answer is parsed by YamlDotNet");
bool invalid=false;try { Xur.Agent.Storage.ReadBootstrapToken("bootstrapToken: A7K2M9\ndisk: /dev/vda\n"); } catch { invalid=true; }
Check(invalid,"Answer token cannot silently authorize additional provisioning fields");
var redacted=Redaction.Logs("One-time code: fixture-code\nhttps://login.tailscale.com/a/fixture\ntoken=fixture-token\n▄▀▄▀\nInstallation stage completed");
Check(!redacted.Contains("fixture-code") && !redacted.Contains("login.tailscale.com") && !redacted.Contains("fixture-token") && !redacted.Contains('▄'),"Support log redacts code, claim, token and QR payload");
Check(redacted.Contains("Installation stage completed"),"Redacted log retains operational evidence");
Check(LocalConsole.Command("\x1b[?6c")==null && LocalConsole.Command("\x1b[7;1R")==null && LocalConsole.Command("67")==null,"Terminal replies and multi-character input cannot trigger reboot or shutdown");
Check(LocalConsole.Command(" 6 ")=='6' && LocalConsole.Command("P")=='p',"Only complete menu option lines are accepted");
var keys=new ConsoleKeyReader();
Check("\x1b[?6c\x1b[7;1R".Select(keys.Read).All(k=>k==ConsoleKeyAction.None),"Raw terminal replies cannot become power actions");
Check("\x1b[B".Select(keys.Read).ToArray().Last()==ConsoleKeyAction.Down && "\x1b[A".Select(keys.Read).ToArray().Last()==ConsoleKeyAction.Up && keys.Read('\r')==ConsoleKeyAction.Enter,"Arrow keys and Enter navigate the console");
keys.Read('\x1b');
Check(keys.AwaitingEscape && keys.FlushEscape()==ConsoleKeyAction.Back && !keys.AwaitingEscape,"Standalone Escape returns to the menu without interpreting arrow sequences");
LocalConsole.OpenQr(false);
Check(LocalConsole.Navigate(ConsoleKeyAction.Enter)=='0' && LocalConsole.Navigate(ConsoleKeyAction.Back)=='0',"Enter and Escape leave the QR instead of reopening enrollment");
Check(Appliance.LoginUrl("  https://login.tailscale.com/a/test-only-fixture  ")!=null && Appliance.LoginUrl("https://login.tailscale.com.evil.invalid/a/test")==null && Appliance.LoginUrl("http://login.tailscale.com/a/test")==null,"Browser authorization links require the real Tailscale HTTPS host");
Check(Xur.Agent.SystemMonitor.Managed("xur-workload-example.service") && !Xur.Agent.SystemMonitor.Managed("xur-control.service") && !Xur.Agent.SystemMonitor.Managed("sshd.service"),"Workload actions cannot stop the control service or arbitrary system services");
var longOutput=string.Join('\n',Enumerable.Range(0,1000).Select(n=>$"Log line {n}"));
var frame=LocalConsole.Frame("Status",longOutput,80,25);
Check(frame.Contains('╭') && frame.Contains('╰'),"Spectre.Console renders the bounded menu panels");
Check(frame.Contains("4 System") && frame.Contains("5 Power") && !frame.Contains('\n'),"Long output cannot scroll the fixed menu off screen");
Check(LocalConsole.Frame("Status",longOutput,80,25,1)!=frame,"Console content supports bounded pagination");
var highlighted=LocalConsole.Frame("Status","Access code: ABC-DEF",80,25,selectedOption:2);
Check(highlighted.Contains("\x1b[7m") && System.Text.RegularExpressions.Regex.IsMatch(highlighted,@"\x1b\[7m[^\x1b]*> 3 Network & login[^\x1b]*\x1b\[0m"),"Entire selected row is highlighted");
var terminalRows=System.Text.RegularExpressions.Regex.Split(highlighted,@"\x1b\[\d+;1H").Skip(1).Select(LocalConsole.Clean).ToArray();
Check(terminalRows.Length==25 && terminalRows.All(row=>row.Length==80 && row.StartsWith("    ") && row.EndsWith("    ")) && terminalRows.Take(2).Concat(terminalRows.TakeLast(2)).All(row=>string.IsNullOrWhiteSpace(row)),"Console content leaves five-percent margins on all four edges");
Check(LocalConsole.Clean("safe\x1b[2J\x1b[Htext")=="safetext","Log control sequences cannot erase the console window");
Check(LocalConsole.Frame("QR",longOutput,80,25,qrView:true).Contains("Enlarge this terminal"),"Small terminals never silently crop a QR");
Check(System.Text.RegularExpressions.Regex.IsMatch(LocalConsole.Frame("QR","Scan this QR",80,25,qrView:true),@"\x1b\[7m[^\x1b]*> Back to menu[^\x1b]*\x1b\[0m"),"QR screen has a highlighted Back to menu option");
Check(Xur.Agent.OsUpdates.Allowed("stage") && !Xur.Agent.OsUpdates.Allowed("switch") && !Xur.Agent.OsUpdates.Allowed("stage;reboot"),"OS actions accept a fixed command set only");
var updateCalls=new List<string>();
var updateState=new OsUpdateStatus(new("1","sha256:old","upstream",false),null,new("0","sha256:previous","upstream",false),null,false,true,false,null,"");
var updater=new Xur.Agent.OsUpdates((action,_,_)=> {
    Check(action=="status","Manual changes recheck live deployment state in process");
    return Task.FromResult(System.Text.Json.JsonSerializer.SerializeToNode(updateState,System.Text.Json.JsonSerializerOptions.Web)?.AsObject());
}, (exe,arguments,timeout,_)=> {
    updateCalls.Add(exe+" "+string.Join(' ',arguments));
    return Task.FromResult(new ProcessResult(0,"inactive"));
});
await updater.Start("stage");
Check(updateCalls.Last().Contains("systemd-run --unit=xur-os-manual --collect --no-block") && updateCalls.Last().EndsWith("/xurutil os-update stage"),"OS staging runs independently under systemd without blocking the manager");
updateState=updateState with {Pending=new("2","sha256:new","upstream",false)};
bool updateBlocked=false;try{await updater.Start("stage");}catch(InvalidOperationException){updateBlocked=true;}
Check(updateBlocked,"A queued OS deployment cannot be silently replaced");
updateState=updateState with {Pending=null,Previous=null};updateBlocked=false;
try{await updater.Start("rollback");}catch(InvalidOperationException){updateBlocked=true;}
Check(updateBlocked,"Rollback requires an observed previous deployment");
updateState=updateState with {Current=null,Problem="Unverified deployment",ReleaseVersion="44"};
updateBlocked=false;
try{await updater.Start("stage");}catch(InvalidOperationException){updateBlocked=true;}
Check(updateBlocked && updateState.InstalledVersion=="44" && updateCalls.Count(x=>x.StartsWith("systemd-run"))==1,
    "An OS release label can be displayed but never authorizes a deployment");
await ConsoleMaintenanceTests.Run(Check);
await UpdateScheduleTests.Run(Check);
await LiveFeedTests.Run(Check);
await NetworkSettingsTests.Run(Check);
await WifiTests.Run(Check);
await NetworkPersistenceTests.Run(Check);
await ConsoleBootTests.Run(Check);
await ConsoleSetupTests.Run(Check);
InstallationDiagnosticsTests.Run(Check);
await UsbLogExportTests.Run(Check);
await StorageDiscoveryTests.Run(Check);
await DisplayRecoveryTests.Run(Check);
ConsoleIdleTests.Run(Check);
await ConsoleGamepadTests.Run(Check);
ConsoleStickKeyboardTests.Run(Check);
ConsoleKeyboardOverlayTests.Run(Check);
await NetworkEndpointTests.Run(Check);
var desktopRecipe=new Recipe("gaming-workstation","Gaming workstation","host:plasma",[],0,"","Display",1,0,"Desktop",Kind:"Workstation",Engine:"Plasma");
var displayGpu=new GpuDevice("0000:01:00.0","NVIDIA","Display GPU","nvidia","GPU-test",24576,["/dev/dri/renderD128"],["Compute runtime unavailable"],["/dev/dri/card0"],["card0-HDMI-A-1"]);
var desktopWorkload=new Workload("41","Desktop",desktopRecipe,[displayGpu.Pci],"workload-41");
ProfilePolicy.Validate(new("42","Profile 42",1,[desktopWorkload]),new("display",[displayGpu],[]));
Check(true,"A connected graphics GPU can run a workstation without requiring a compute backend");
bool stationConflict=false;try{ProfilePolicy.Validate(new("42","Profile 42",1,[desktopWorkload,desktopWorkload with{Id="43",Route="workload-43"}]),new("display",[displayGpu],[]));}catch(InvalidOperationException){stationConflict=true;}
Check(stationConflict,"Two stations cannot silently take the single local seat");
Check(desktopWorkload.Fingerprint==(desktopWorkload with{Name="Renamed",Recipe=desktopRecipe with{Name="New label",Description="Updated catalog text"}}).Fingerprint,"Workstation catalog labels do not restart its session");
var namedDesktop=desktopWorkload with {User=new("xuruserone",1001)};
Check(desktopWorkload.Fingerprint==Canonical.Hash(new{desktopRecipe.Kind,desktopRecipe.Image,Gpus=desktopWorkload.Gpus}),"Legacy workstation fingerprint is unchanged by user-picker upgrade");
Check(namedDesktop.Fingerprint!=(namedDesktop with{User=new("xurusertwo",1002)}).Fingerprint,"Changing workstation account changes the runtime fingerprint");
Check(namedDesktop.Fingerprint!=(namedDesktop with{User=new("xuruserone",1002)}).Fingerprint,"Reused account name with a different UID is a different runtime");
Check(Xur.Agent.StationAccounts.Username(desktopWorkload).StartsWith("xurws") && Xur.Agent.StationAccounts.Username(desktopWorkload with{User=new("temporary",0,true)}).StartsWith("xurtmp"),"Temporary homes never reuse or erase a legacy user's home");
bool privilegedUser=false;try{ProfilePolicy.Validate(new("42","Profile 42",1,[namedDesktop with{User=new("root",0)}]),new("display",[displayGpu],[]));}catch(InvalidOperationException){privilegedUser=true;}
Check(privilegedUser,"Root is not a workstation account selection");
var passwd=Path.GetTempFileName();
try{
 File.WriteAllText(passwd,"root:x:0:0:Root:/root:/bin/bash\nxuruserone:x:1001:1001:Alex:/var/home/xuruserone:/bin/bash\nxurtmpabc:x:1002:1002:Temporary:/var/home/xurtmpabc:/bin/bash\nservice:x:1003:1003:Service:/var/home/service:/usr/sbin/nologin\n");
 Check(Xur.Agent.StationAccounts.Read(passwd) is [{Username:"xuruserone",Uid:1001,Name:"Alex"}],"User inventory excludes root, services and disposable temporary users");
}finally{File.Delete(passwd);}
var filesystemJson="""
{"filesystems":[{"source":"/dev/vda3[/ostree/var]","target":"/var","fstype":"btrfs","size":1000,"used":400,"avail":500},{"source":"/dev/vda3","target":"/sysroot","fstype":"btrfs","size":1000,"used":400,"avail":500},{"source":"tmpfs","target":"/run","fstype":"tmpfs","size":800,"used":200,"avail":600},{"source":"/dev/vdb1","target":"/mnt/data","fstype":"xfs","size":2000,"used":800,"avail":1200}]}
""";
await StorageUsageTests.Run(Check);
var storageFilesystems=Xur.Agent.StorageUsage.Filesystems(filesystemJson);
Check(storageFilesystems.Length==2 && storageFilesystems[0].Source=="/dev/vda3" && storageFilesystems[0].Mounts.Length==2 && storageFilesystems.Sum(f=>f.Bytes)==3000,"Storage deduplicates bind-mounted system filesystems and excludes RAM disks");
Check(storageFilesystems[0].Used==400 && storageFilesystems[0].Available==500,"Available space remains observed rather than pretending reserved blocks are free");
var usageRoot=Path.Combine(Path.GetTempPath(),"xur-usage-"+Guid.NewGuid());
try {
 var cache=usageRoot+"/volumes/xur-cache-1/_data";Directory.CreateDirectory(cache);Directory.CreateDirectory(usageRoot+"/overlay");
 File.WriteAllBytes(cache+"/weights",new byte[1024*1024]);File.WriteAllBytes(usageRoot+"/overlay/engine",new byte[32768]);
 Directory.CreateSymbolicLink(usageRoot+"/volumes/xur-cache-link",usageRoot+"/volumes/xur-cache-1");
 var caches=Xur.Agent.StorageUsage.ModelCaches(usageRoot+"/volumes");
 var modelsUsage=await Xur.Agent.StorageUsage.Measure("Models",caches);
 var engineUsage=await Xur.Agent.StorageUsage.Measure("Engines",[usageRoot],caches);
 var totalUsage=await Xur.Agent.StorageUsage.Measure("Total",[usageRoot]);
 Check(caches.SequenceEqual(new[]{cache})&&modelsUsage.Bytes>=1024*1024,"Model usage discovers persistent caches without following links");
 Check(modelsUsage.Bytes+engineUsage.Bytes==totalUsage.Bytes,"Model caches are excluded from engine totals without double counting");
}finally{Directory.Delete(usageRoot,true);}
var labelsRoot=Path.Combine(Path.GetTempPath(),"xur-gpu-labels-"+Guid.NewGuid());
try {
 var a=new GpuDevice("0000:01:00.0","NVIDIA","3090","nvidia","GPU-a",24576,[],[]);var b=a with{Pci="0000:41:00.0",RuntimeId="GPU-b"};
 var labels=new Xur.Agent.GpuLabels(labelsRoot).Assign([b,a]);
 Check(labels.Select(g=>g.ShortId).Distinct().Count()==2,"Identical GPU models receive unique short labels");
 var moved=new Xur.Agent.GpuLabels(labelsRoot).Assign([b with{Pci=a.Pci},a with{Pci=b.Pci}]);
 Check(moved.All(g=>g.ShortId==labels.Single(p=>p.RuntimeId==g.RuntimeId).ShortId),"GPU labels follow hardware UUIDs across PCI changes and restarts");
 var unavailable=new Xur.Agent.GpuLabels(labelsRoot).Assign([a with{Pci=b.Pci,RuntimeId=""}]);
 Check(unavailable[0].ShortId==labels.Single(g=>g.RuntimeId==a.RuntimeId).ShortId,"GPU labels survive a temporary unavailable driver");
 var replaced=new Xur.Agent.GpuLabels(labelsRoot).Assign([a with{Pci=b.Pci,RuntimeId="GPU-new"}]);
 Check(!labels.Any(g=>g.ShortId==replaced[0].ShortId),"Replacement cards do not inherit another hardware UUID's label");
 Check(Xur.Agent.ServerPower.Configuration.Contains("--what=sleep ")&&!Xur.Agent.ServerPower.Configuration.Contains("sleep:idle"),"Server sleep protection does not block display idle");
}finally{Directory.Delete(labelsRoot,true);}
var modelFile=new ModelFile("model.gguf",new("https://huggingface.co/a/b/resolve/"+new string('a',40)+"/model.gguf",new string('a',64),100,"apache-2.0","a/b",new string('a',40)));
var importedRecipe=new Recipe("model-test","Model","registry.example/model@sha256:"+new string('a',64),[],8080,"/health","CPU",0,0,"",Files:[modelFile],SettingsSource:"revision-a");
var importedWorkload=new Workload("44","Model",importedRecipe,[],"workload-44");
Check(importedWorkload.Fingerprint==(importedWorkload with{Recipe=importedRecipe with{Name="Renamed",SettingsSource="revision-b"}}).Fingerprint,"Refreshing unchanged upstream model settings preserves the runtime fingerprint");
Check(importedWorkload.Fingerprint!=(importedWorkload with{Recipe=importedRecipe with{Files=[modelFile with{Asset=modelFile.Asset with{Sha256=new string('b',64)}}]}}).Fingerprint,"Changing actual model weights changes the runtime fingerprint");
await GpuPowerTests.Run(Check);
await GpuChecksTests.Run(Check);
await NvmlTests.Discovery(Check);
GpuTelemetryTests.Run(Check);
await GpuInventoryTests.Run(Check);
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new { suite="Unit", passed=results }));
sealed class Clock : TimeProvider { public DateTimeOffset Now = new(2026,9,12,0,0,0,TimeSpan.Zero); public override DateTimeOffset GetUtcNow()=>Now; }
