using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static partial class StreamingClientTests
{
    static readonly ThinClientDisplay Tv = new(Gpu.Pci, "HDMI-A-1 · TV", null);
    static readonly ThinClientDisplay Desk = new(Runtime.Other.Pci, "DP-1 · Desk", null);

    static void ControllerExit(Workload moon, Workload steam, Action<bool,string> check)
    {
        const string pad="/dev/input/event12";
        var inventory=new StationDeviceInventory([], [
            new(pad,"Input",ControllerId:"controller:unidentified"),
            new("/dev/input/event4","Input"),
            new("/dev/input/event6","Input",Station:"other",ControllerId:"virtual"),
            new("/dev/input/js0","Input",ControllerId:"pad"),
            new("/dev/hidraw0","Hidraw",ControllerId:"pad"),
            new("/dev/input/event8","Input",ControllerId:"unassigned")], []);
        MoonlightPad[] Pads(Workload w,string identity)=>MoonlightPad.Assigned(w,inventory,
            inventory.Devices.Take(5).Select(d=>d.Node).ToArray(),[identity,"2","3","4","5"]).ToArray();
        var before=Pads(moon,"d:4c:100");
        var after=Pads(moon,"d:4c:101");
        check(before is [{Node:pad}] && before[0].Client==moon.Id && after.Length==1 &&
            !before.Contains(after[0]) && Pads(steam,"steam").Length==0 && Pads(moon with {Id="profile"},"profile").Length==0,
            "Only an assigned physical console Moonlight gamepad qualifies and a reused event number gets a fresh reader");

        var hold=new MoonlightExitHold();
        bool Sample(int t, bool left=true, bool right=true)=>hold.Update(t,left,right);
        check(!Enumerable.Range(0,40).Any(i=>Sample(i*100)) && !Sample(4000,false,false) &&
            !Enumerable.Range(0,30).Any(i=>Sample(4100+i*100)) && !Sample(7099) && Sample(7100) &&
            !Enumerable.Range(0,40).Any(i=>Sample(7200+i*100)),
            "Both sticks must be released after reconnect, then held for three seconds to quit once");
        hold=new MoonlightExitHold();
        check(!Sample(0,false,false) && !Enumerable.Range(1,29).Any(i=>Sample(i*100)) &&
            !Sample(3000,false) && !Enumerable.Range(0,30).Any(i=>Sample(3100+i*100)) &&
            !Sample(6800) && !Enumerable.Range(1,35).Any(i=>Sample(6800+i*100)),
            "Releasing one stick or missing samples cannot complete an earlier hold");

        // Use a harmless descriptor for the real statx check and supply the
        // Linux button bitmaps without reading any developer input devices.
        byte buttons=0;
        using var controller=new MoonlightController(Xur.Util.Linux.OpenRead("/dev/null"),moon,"current",
            (_,request,bits)=>{
                if(request==0x80284521) { bits[38]=1; bits[39]=0x60; }
                else if(request==0x80284518) bits[39]=buttons;
                else return -1;
                return bits.Length;
            });
        var live=new RuntimeInstance(moon.Id,moon.Fingerprint,"current",42,"boot","","running",moon.Gpus);
        check(!controller.Matches(before[0]) && controller.Matches(Pads(moon,StationDeviceAccess.Identity("/dev/null"))[0]) &&
            !controller.Poll(0),"Controller attachment checks the opened device identity and its evdev capabilities");
        buttons=0x60;
        check(!Enumerable.Range(1,30).Any(i=>controller.Poll(i*100)) && controller.Poll(3100) &&
            controller.StillHeld(live) && !controller.StillHeld(live with {InstanceId="replacement"}) &&
            !controller.StillHeld(live with {Id=steam.Id}) && !controller.StillHeld(live with {State="exited"}),
            "The exit chord applies only to the same running Moonlight invocation");
        buttons=0x20;
        check(!controller.StillHeld(live),"Letting go during the final ownership check cancels exit");
    }

    sealed class PlayClock : TimeProvider
    {
        public long Seconds;
        public override long GetTimestamp() => Seconds;
        public override long TimestampFrequency => 1;
    }

    sealed class ClientAgent : HttpMessageHandler
    {
        public ThinClientInventory Inventory = new([Tv], null, null);
        public readonly List<ThinClientLaunch> Requests = [];
        public TaskCompletionSource? ReadInventory;
        public TaskCompletionSource? Started;
        public int Expected = 1;
        public bool ShowProgress = true;
        public int Reads;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/thin-clients")
            {
                Reads++;
                ReadInventory?.TrySetResult();
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(Inventory) };
            }
            if (request.Method == HttpMethod.Post && request.RequestUri!.AbsolutePath == "/thin-clients/start")
            {
                Requests.Add((await request.Content!.ReadFromJsonAsync<ThinClientLaunch>(stop))!);
                if (ShowProgress) Inventory = new([Tv], "Preparing the client", null);
                if (Requests.Count >= Expected) Started?.TrySetResult();
                return new(HttpStatusCode.Accepted);
            }
            throw new Exception("Unexpected thin client request.");
        }
    }

    public static async Task ThinClientTests(Action<bool,string> check)
    {
        var catalog = new RecipeCatalog(Path.GetFullPath("catalog"));
        var moon = ThinClients.Build(new("Moonlight", Gpu.Pci, null), catalog);
        var steam = ThinClients.Build(new("SteamLink", Gpu.Pci, null), catalog);
        ControllerExit(moon,steam,check);
        var seat = new SeatDefinition("lounge", "Lounge", 1, Gpu.Pci, [], []);
        var seated = ThinClients.Build(new("Moonlight", Gpu.Pci, seat), catalog);
        check(moon.Moonlight?.Picker == true && steam.Moonlight == null && !steam.SteamLinkAutoConnect &&
            ThinClients.Reserved(moon.Id) && ThinClients.Reserved(steam.Id) && Account(moon) != Account(steam),
            "Console clients use native pickers and dedicated private accounts");
        check(Account(moon) == Account(ThinClients.Build(new("Moonlight", Gpu.Pci, null), catalog)) &&
            Account(moon) != Account(seated) && Account(seated) == Account(ThinClients.Build(
                new("Moonlight", Gpu.Pci, seat with { Name = "TV", Revision = 2 }), catalog)),
            "A console client reuses pairing keys after relaunch and seat rename without borrowing another seat's keys");
        bool Denied(Action action)
        {
            try { action(); return false; } catch (InvalidOperationException) { return true; }
        }
        var now = new RuntimeObservation("fixture", [Gpu, Runtime.Other], []);
        var profile = new Profile("test", "Test", 1, [moon]);
        check(Denied(() => ThinClients.Build(new("Workstation", Gpu.Pci, null), catalog)) &&
            Denied(() => ThinClients.Build(new("Moonlight", Runtime.Other.Pci, seat), catalog)) &&
            Denied(() => ProfilePolicy.Validate(profile, now)),
            "Arbitrary recipes, mismatched seat hardware and profile use of console identities are rejected");
        var active = moon with { Devices = new(true) };
        var workstation = new Workload("desktop", "Office", catalog.Recipes.Single(r=>r.Kind=="Workstation"), [Runtime.Other.Pci], "office");
        var robot = new Workload("robot", "XLeRobot", catalog.Recipes.Single(r=>r.Kind=="Robotics"), [], "robot");
        var displays = WorkloadRuntime.ClientDisplays([Gpu, Runtime.Other with { Displays = ["card2-DP-1"] },
            Gpu with { Pci = "disconnected", Displays = [] }], [robot,workstation]);
        check(displays is [{ Owner: null }, { Owner: "Office" }] && displays[0].Name.Contains("HDMI-A-1"),
            "Robotics cannot claim a free display or mask a GPU owner in the connected display list");
        var recovery = new RoboticsReservation(WorkloadName:null);
        var robotOwner = new RoboticsReservation(robot.Name);
        check(Denied(()=>ThinClients.CheckAvailable(robotOwner,null)) &&
            Denied(()=>ThinClients.CheckAvailable(recovery,null)) && Denied(()=>ThinClients.CheckProfile([robot],[active])),
            "Gamepads remain exclusive to robotics on launch, recovery and profile changes");
        var devices = new StationDeviceInventory([], [new("/dev/input/event0","Input"),new("/dev/snd/controlC0","Audio",Gpu:Gpu.Pci)], []);
        StationSeats.CheckClientDevices([], active, devices);
        check(StationDevicePolicy.Plan([active], devices) is [{Primary:true,Nodes.Length:2,Audio.Length:1}] &&
            Denied(() => StationSeats.CheckClientDevices([workstation], moon, devices)) &&
            Denied(() => StationSeats.CheckClientDevices([active], steam, devices)),
            "A lone client gets unassigned input and audio, while another seat keeps its primary devices");
        var pad = "controller:" + new string('b',64);
        var assigned = seated with {Devices = new(false, [], [pad])};
        var pads = new StationDeviceInventory([], [new("/dev/input/event1","Input",ControllerId:pad)], [],
            [new(pad,"Gamepad","Serial","path",["/dev/input/event1"])]);
        check(Denied(() => StationSeats.CheckClientDevices([workstation], assigned, pads)),
            "Selecting a named seat cannot take a controller away from a running primary");
        var gameRoom = StationSeats.AssignClientDevices([], assigned, pads, seatOnly:true);
        var office = StationSeats.AssignClientDevices([gameRoom],
            ThinClients.Build(new("SteamLink",Runtime.Other.Pci,null),catalog), pads, seatOnly:false);
        var both = StationDevicePolicy.Plan([gameRoom,office], pads);
        check(both.Single(a=>a.WorkloadId==gameRoom.Id) is {Primary:false,Nodes.Length:1} &&
            both.Single(a=>a.WorkloadId==office.Id) is {Primary:true,Nodes.Length:0} &&
            Denied(()=>StationSeats.AssignClientDevices([],moon,pads,seatOnly:true)),
            "Two boot clients retain separate controllers by starting the dedicated seat first");
        var usb = "usb:" + new string('a',64);
        var receiver = gameRoom with { Devices = new(false,[usb],[]) };
        var hub = pads with { Usb = [new(usb,"Receiver","Serial","port",false,false,[],[])],
            Devices = [new("/dev/input/event1","Input",UsbId:usb,ControllerId:pad)] };
        var otherSeat = workstation with {Devices=new(true,Controllers:[pad])};
        check(Denied(()=>ThinClients.CheckHandoff([receiver],[receiver,otherSeat],hub,protectClientsOnly:true)) &&
            Denied(()=>ThinClients.CheckHandoff([receiver],[receiver,otherSeat],hub with {Errors=["unavailable"]},protectClientsOnly:true)),
            "A later profile cannot claim a thin client's gamepad through an overlapping USB receiver or incomplete inventory");
        var observation = now with {ConsoleClients = [active]};
        var other = steam with { Id="managed",Route="managed" };
        var empty = profile with { Workloads = [] };
        check(Denied(() => ProfilePolicy.Steps(profile with { Workloads = [other] }, observation)) &&
            ProfilePolicy.Steps(empty, observation).All(s=>s.WorkloadId!=moon.Id),
            "Profile previews reject conflicting starts and never plan a stop for a console client");
        foreach (var client in new[] { moon, steam })
        {
            var fake = new Commands { FailAt = "prepare" };
            var handoffs = 0;
            async Task Handoff()
            {
                check(fake.Calls.Last().Contains("--property=DevicePolicy=closed") && fake.Active.Count == 0,
                    client.Name+" finishes private installation before display handoff");
                handoffs++;
                await Task.CompletedTask;
            }
            var runtime = new StreamingClientRuntime(fake.Run);
            try { await runtime.Launch(client, Gpu, Account(client), Handoff); throw new Exception("Unexpected launch"); }
            catch (InvalidOperationException) { }
            check(handoffs==0, client.Name+" leaves the TUI visible on a failed install");
            fake.FailAt = null;
            await runtime.Launch(client, Gpu, Account(client), Handoff);
            check(handoffs==1 && fake.Active.Contains(StreamingClientRuntime.Unit(client)),client.Name+" retries and launches only after installation");
        }

        var relative = ".build/evidence/thin-clients-" + Guid.NewGuid().ToString("N")[..8];
        var root = Path.GetFullPath(relative);
        var socket = "/proc/self/cwd/"+relative+"/control.sock";
        Directory.CreateDirectory(root);
        try
        {
            using var store = new ProfileStore(root);
            var runtime = new Runtime();
            var manager = new ProfileManager(store, runtime, new Gateway(), catalog);
            var access = new ProfileAccessSettings(root+"/access.json");
            using var fake = new ClientAgent();
            using var agent = new HttpClient(fake){ BaseAddress = new Uri("http://fixture") };
            var builder = WebApplication.CreateBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.ListenUnixSocket(socket));
            await using var app = builder.Build();
            app.MapGet("/local/status", () => new { installer = false });
            app.MapGet("/local/console-home", () => "Server: tv-box");
            LinkedServer[] peers = [];
            var discovery = 0;
            string? requestedPeer = null;
            bool disableDuringDiscovery = false;
            app.MapThinClients(false,agent,manager,access,(_,id) =>
            {
                discovery++;
                requestedPeer = id;
                if (disableDuringDiscovery) access.Save(ProfileAccessSettings.Web);
                return Task.FromResult(peers.Where(p => id == null || p.Id == id).ToArray());
            });
            app.MapConsoleProfiles(new Appliance(),manager,access);
            await app.StartAsync();
            try
            {
                using var local = LocalClient.Create(socket);
                var menu = new ConsoleMaintenance(agent, setupClient:local);
                var index = Array.IndexOf(LocalConsole.RootOptions(),"Thin clients");
                check(index == 0 && ConsoleMaintenance.RootView(LocalConsole.RootKey(index))=="thin-clients" &&
                    LocalConsole.RootOptions()[index+1] == "Switch profile" && !LocalConsole.RootOptions(true).Contains("Thin clients"),
                    "The installed menu puts Thin clients beside Switch profile and omits it from the installer");
                var installer = new ConsoleMaintenance(local, installer:true);
                await installer.Open("thin-clients");
                check(installer.Closed && fake.Reads == 0,"Installer console cannot open the client launcher");
                await LinkedChoices();
                peers = [];
                fake.Requests.Clear();
                fake.Inventory = new([Tv], null, null);
                await menu.Open("thin-clients");
                LocalConsole.OpenMaintenance(menu.Screen);
                var gamepad = new ConsoleGamepadReader();
                var button = LocalConsole.Navigate(gamepad.Read(1,ConsoleGamepadReader.South,1));
                check(button=='m' && LocalConsole.ExportFrame(80,25).Contains("Steam Link") &&
                    LocalConsole.ExportFrame(48,20).Contains("L3 + R3") &&
                    LocalConsole.ExportFrame(48,20).Contains("Moonlight"),"The compact terminal shows both clients and A selects Moonlight");
                var clock = new PlayClock();
                using (LocalConsole.UseIdleClock(clock))
                {
                    clock.Seconds=3600;
                    LocalConsole.ExportFrame(80,25,out var asleep);
                    using var closed=await local.PostAsync("/local/thin-clients/closed",null);
                    check(asleep && closed.IsSuccessStatusCode && LocalConsole.ExportFrame(80,25).Contains("Moonlight"),
                        "Quitting after a long game wakes the TUI without sending it a keystroke");
                }
                await menu.Select(button!.Value);
                check(fake.Requests is [{ Kind:"Moonlight", Seat:null }] && fake.Requests[0].Gpu==Gpu.Pci &&
                    menu.StartingClient && menu.Screen.Body.Contains("Preparing") && (await manager.State()) is { Profiles.Length:0, Active:null },
                    "One free GPU launches immediately and shows progress with no profile or active revision");
                await menu.Select('m');
                check(fake.Requests.Count==1,"Repeated input cannot launch another client while installing");
                fake.Inventory = new([Tv], null, "Download failed");
                await menu.Refresh();
                check(menu.Screen.Body.Contains("Download failed") && menu.Screen.Options[0].Enabled,"A failed install is visible and the client can be retried");
                fake.Inventory = new([Tv,Desk],null,null);
                store.Put("seat",seat.Id,seat);
                await menu.Refresh();
                await menu.Select('s');
                LocalConsole.OpenMaintenance(menu.Screen);
                check(menu.Screen.Id=="thin-client-display" && menu.Screen.Options[0].Label.Contains("Lounge") &&
                    menu.Screen.Options[1].Label.Contains("DP-1") && fake.Requests.Count==1,"Multiple GPUs prompt with seat names and connectors before launch");
                await menu.Select(LocalConsole.Navigate(ConsoleKeyAction.Back)!.Value);
                check(menu.Screen.Id=="thin-clients" && fake.Requests.Count==1,"Back cancels display selection");
                await menu.Select('s');
                store.Put("seat",seat.Id,seat with {Revision=2});
                await menu.Select(menu.Screen.Options[0].Key);
                check(fake.Requests.Count==1 && menu.Screen.Body.Contains("changed"),"The local service rejects a stale seat selection");
                await menu.Select('v');
                await menu.Select('s');
                fake.Inventory = new([Tv with {Owner="Office"},Desk],null,null);
                await menu.Select(menu.Screen.Options[0].Key);
                check(fake.Requests.Count==1 && menu.Screen.Body.Contains("Office"),"A newly occupied GPU cannot redirect the choice or stop its owner");
                fake.Inventory = new([Tv,Desk with {Owner="Running model"}],null,null);
                await menu.Select('v');
                check(menu.Screen.Body.Contains("Running model"),"The launcher names the GPU owner");
                await menu.Select('s');
                check(fake.Requests is [_,{ Kind:"SteamLink",Seat.Name:"Lounge",Seat.Revision:2 }],
                    "Only the free display is selected and the service resolves the named seat");
                fake.Inventory = new([Tv],null,null);
                await menu.Refresh();
                await menu.Select('b');
                await menu.Select('m');
                var saved = (await manager.ClientMenu(agent)).Boot.Single();
                check(saved.Kind=="Moonlight" && menu.Screen.Options[0].Label.Contains("Disable") &&
                    !await manager.RestoreThinClients(agent,access,default) && fake.Requests.Count==2,
                    "Start on boot persists without launching on a same-boot manager restart");
                await menu.Select('s');
                check(menu.Screen.Body.Contains("Turn off") && (await manager.ClientMenu(agent)).Boot.Length==1,
                    "The two boot preferences cannot claim the same display");
                store.Put("thin-client-boot",saved.Kind,new {Choice=saved,Boot="previous"});
                fake.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
                check(await manager.RestoreThinClients(agent,access,default),"A new boot starts the chosen client");
                await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                check(!await manager.RestoreThinClients(agent,access,default) &&
                    fake.Requests is [_,_,{ Kind:"Moonlight",Seat.Name:"Lounge" }],"Restarting the service cannot reopen a client on this boot");
                fake.Inventory = new([],null,null);
                await menu.Refresh();
                await menu.Select('m');
                check((await manager.ClientMenu(agent)).Boot.Length==0,"A disconnected display does not prevent disabling startup");
                fake.Inventory = new([Tv],null,null);
                await menu.Select('0');
                access.Save(ProfileAccessSettings.Web);
                await menu.Select('m');
                check(menu.Screen.Body.Contains("disabled") && fake.Requests.Count==3,"Access revocation also blocks an open console menu");
                access.Save(ProfileAccessSettings.Console);
                using var bad = await local.PostAsJsonAsync("/local/thin-clients/start",new ThinClientChoice("Workstation",Tv.Gpu));
                check(bad.StatusCode==HttpStatusCode.Conflict && fake.Requests.Count==3,"Local callers cannot request arbitrary workloads");
                var activeProfile = profile with { Workloads=[workstation] };
                store.Put("active","current",activeProfile);
                fake.Inventory = new([Tv, Desk],null,null);
                var process = new ProcessStartInfo(Environment.GetEnvironmentVariable("XUR_DOTNET") ?? "dotnet")
                {
                    UseShellExecute=false, RedirectStandardInput=true, RedirectStandardOutput=true,
                    ArgumentList={Path.Combine(AppContext.BaseDirectory,"Xur.Control.dll")}
                };
                process.Environment["XUR_RUN"]=Path.GetDirectoryName(socket);
                process.Environment["XUR_STATE"]=root;
                using var cli=Process.Start(process)!;
                var transcript=cli.StandardOutput.ReadToEndAsync();
                await cli.StandardInput.WriteAsync($"{index+1}\n1\n0\n0\n");
                cli.StandardInput.Close();
                try { await cli.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
                finally { if (!cli.HasExited) cli.Kill(entireProcessTree:true); }
                check(cli.ExitCode==0 && (await transcript).Contains("Preparing the client") &&
                    fake.Requests.Count==4 && fake.Requests.Last().Gpu==Tv.Gpu &&
                    Canonical.Hash(store.Get<Profile>("active","current"))==Canonical.Hash(activeProfile) &&
                    store.List<Profile>("profile").Length==0 && store.List<ProfilePlan>("plan").Length==0,
                    "The interactive terminal respects active reservations without mutating any profile or creating a plan");
                store.Remove("active","current");
                fake.Inventory = new([Tv,Desk],null,null);
                fake.ShowProgress=false;
                store.Put("seat",seat.Id,seat with {Revision=3,Controllers=[pad]});
                var named = new ThinClientChoice("SteamLink",Tv.Gpu,seat.Id,3);
                var otherClient = new ThinClientChoice("Moonlight",Desk.Gpu);
                store.Put("thin-client-boot",named.Kind,new {Choice=named,Boot="previous"});
                store.Put("thin-client-boot",otherClient.Kind,new {Choice=otherClient,Boot="previous"});
                fake.Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
                fake.Expected=6;
                await manager.RestoreThinClients(agent,access,default);
                await fake.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                check(!await manager.RestoreThinClients(agent,access,default) &&
                    fake.Requests.TakeLast(2).ToArray() is [{Kind:"SteamLink",SeatOnly:true},{Kind:"Moonlight",SeatOnly:false}],
                    "Boot restoration starts the seat with assigned input before the primary client, once per boot");
                store.Put("thin-client-boot",named.Kind,new {Choice=named,Boot="previous"});
                access.Save(ProfileAccessSettings.Web);
                check(!await manager.RestoreThinClients(agent,access,default),"Web-only access disables boot launches");
                access.Save(ProfileAccessSettings.Console);
                check(!await manager.RestoreThinClients(agent,access,default) && fake.Requests.Count==6,
                    "Changing access later in the boot does not launch a player");

                fake.Inventory = new([Tv],null,null);
                await menu.Open("thin-clients");
                store.Put("active","current",profile with { Name="Workshop", Workloads=[robot] });
                await menu.Refresh();
                check(menu.Screen.Options.Single(o=>o.Key=='m').Enabled && !menu.Screen.Body.Contains("XLeRobot"),
                    "A profile snapshot alone cannot claim gamepads that the agent reports free");
                fake.Inventory = new([Tv],null,null,robotOwner);
                await menu.Select('m');
                LocalConsole.OpenMaintenance(menu.Screen);
                var frame = LocalConsole.ExportFrame(80,25);
                check(frame.Contains("XLeRobot reserves all gamepads") && frame.Contains("Switch profile") &&
                    menu.Screen.Body.Split("XLeRobot").Length==2 &&
                    !frame.Contains("In use by XLeRobot") && menu.Screen.Options.Where(o=>o.Key is 'm' or 's').All(o=>!o.Enabled) &&
                    fake.Requests.Count==6, "A stale launch shows the gamepad conflict and keeps the TV separate from XLeRobot");
                await menu.Select('b');
                await menu.Select('s');
                using var blocked = await local.PostAsJsonAsync("/local/thin-clients/boot",named);
                check(blocked.StatusCode==HttpStatusCode.Conflict && (await manager.ClientMenu(agent)).Boot is [{Kind:"Moonlight"}],
                    "A robotics reservation blocks enabling startup but still allows turning it off");
                await menu.Select('0');
                await menu.Select('f');
                check(menu.Screen.Id=="profiles" && menu.Screen.Options.Any(o=>o.Label=="Back to Thin clients") &&
                    store.List<ProfilePlan>("plan").Length==0, "Switch profile opens the existing console picker without unloading anything");
                await menu.Select('u');
                check(menu.Screen.Title=="Review unload all" && menu.Screen.Body.Contains("Workshop") &&
                    menu.Screen.Options[0].Key=='0', "A loaded robotics profile with no running instance still offers a clear unload review");
                await menu.Select('0');
                await menu.Select('0');
                check(menu.Screen.Id=="thin-clients" && !menu.Closed && (await manager.State()).Active?.Name=="Workshop",
                    "Cancelling unload returns to Thin clients with the profile intact");
                await runtime.Start(robot);
                await menu.Select('f');
                await menu.Select('u');
                check(menu.Screen.Body.Contains("Stop: XLeRobot") && runtime.Running.ContainsKey(robot.Id),
                    "Reviewing a running robot leaves its workload and controllers alone");
                await menu.Select('y');
                await manager.Wait();
                fake.Inventory = new([Tv],null,null,recovery);
                await menu.Select('0');
                check(menu.Screen.Body.Contains("Check the robotics service") && !menu.Screen.Options.Any(o=>o.Key=='f') &&
                    !menu.Screen.Options.Single(o=>o.Key=='s').Enabled && (await manager.State()).Active==null && runtime.Running.IsEmpty,
                    "An outstanding gamepad reservation after unload still blocks playback without blaming the display or another profile");
                fake.ReadInventory = new(TaskCreationOptions.RunContinuationsAsynchronously);
                fake.Inventory = new([Tv,Desk],null,null,robotOwner);
                store.Put("thin-client-boot",otherClient.Kind,new {Choice=otherClient,Boot="previous"});
                await manager.RestoreThinClients(agent,access,default);
                await fake.ReadInventory.Task.WaitAsync(TimeSpan.FromSeconds(5));
                check((await manager.ClientMenu(agent)).Error?.Contains("Gamepads were unavailable at startup (XLeRobot)")==true &&
                    !await manager.RestoreThinClients(agent,access,default) && fake.Requests.Count==6,
                    "A runtime robotics reservation blocks automatic startup on every display for this boot");
                // A cancelled unload can leave a pending row with no active
                // profile, process, controller marker or Podman container.
                var pending = new RuntimeInstance(robot.Id,robot.Fingerprint,"pending:"+robot.Fingerprint,0,"boot","","pending",[]);
                runtime.Running[robot.Id]=pending;
                var container = new RoboticsWebContainer(root, (executable,arguments,_,_) =>
                    executable=="podman" && arguments.SequenceEqual(["container","exists",RoboticsWebContainer.Name])
                        ? Task.FromResult(new ProcessResult(1,""))
                        : throw new Exception("Unexpected command while checking a missing robot container"));
                fake.Inventory = new([Tv],null,null,await container.ControllerReservation([robot]));
                await menu.Select('v');
                check(menu.Screen.Options.Where(o=>o.Key is 'm' or 's').All(o=>o.Enabled) && fake.Requests.Count==6 &&
                    !menu.Screen.Body.Contains("reserves all gamepads") && !menu.Screen.Options.Any(o=>o.Key=='f') &&
                    (await manager.State()).Active==null,
                    "A pending XLeRobot receipt with no container leaves both thin clients available");
                await menu.Select('s');
                check(fake.Requests.Count==7 && fake.Requests.Last().Kind=="SteamLink" && (await manager.State()).Active==null &&
                    runtime.Running[robot.Id]==pending, "Launching after a cancelled unload neither changes the pending receipt nor creates a profile");

                async Task LinkedChoices()
                {
                    var node = Guid.NewGuid().ToString("N");
                    var target = new LinkedWorkstation(node,"7");
                    var server = new LinkedServer(node,"Studio","192.168.1.123","Online",
                        [new("6","Desk",47989,"Stopped"),new("7","Gaming",48089,"Ready")]);
                    peers = [server,new(Guid.NewGuid().ToString("N"),"Vault","192.168.1.125","Private",[])];
                    await menu.Open("thin-clients");
                    await menu.Refresh();
                    check(discovery == 0,"Console refresh never polls linked peers");
                    await menu.Select('m');
                    var screen = menu.Screen;
                    LocalConsole.OpenMaintenance(screen);
                    var play = LocalConsole.Navigate(ConsoleKeyAction.Enter)!.Value;
                    check(screen.Id=="thin-client-desktops" && screen.Options[0].Label=="Studio · Gaming" &&
                        LocalConsole.ExportFrame(48,20).Contains("Studio · Gaming") && screen.Body.Contains("L3 + R3") &&
                        !screen.Options[1].Enabled && screen.Options[1].Label.Contains("Stopped") &&
                        screen.Options.Any(o=>o.Label=="Open Moonlight picker") && fake.Requests.Count==0,
                        "Moonlight offers ready and stopped linked workstations before the native picker");
                    var directory = await local.GetStringAsync("/local/thin-clients/desktops");
                    check(!directory.Contains("Vault") && !directory.Contains(server.Address) && !directory.Contains("48089"),
                        "The console directory omits private servers, addresses and stream ports");
                    await menu.Select(screen.Options[1].Key);
                    check(fake.Requests.Count==0 && menu.Screen.Id==screen.Id,"Stopped desktops cannot be started remotely");
                    peers = [server with { Desktops=[new("6","Desk",47989,"Ready")] }];
                    await menu.Refresh();
                    check(menu.Screen.Options[0].Label=="Studio · Gaming","A background refresh cannot retarget the selected workstation");
                    await menu.Select(play);
                    check(fake.Requests.Count==0 && menu.Screen.Body.Contains("unavailable") && requestedPeer==node,
                        "Selection checks only the chosen server and rejects a withdrawn workstation before display handoff");

                    peers = [server];
                    fake.Inventory = new([Tv,Desk],null,null);
                    await menu.Select('v');
                    await menu.Select('m');
                    await menu.Select(play);
                    check(menu.Screen.Id=="thin-client-display" && fake.Requests.Count==0,"A linked desktop still needs a display when several are free");
                    await menu.Select('0');
                    check(menu.Screen.Id==screen.Id,"Back from display selection returns to the Moonlight destinations");
                    await menu.Select(play);
                    await menu.Select(menu.Screen.Options[0].Key);
                    var request = fake.Requests.Single();
                    var linked = ThinClients.Build(request,catalog);
                    check(request.Desktop==target && request.Gpu==Tv.Gpu && linked.Moonlight==new MoonlightSettings(NodeId:node,StationId:"7")
                        && Account(linked)!=Account(moon) && Account(linked)==Account(ThinClients.Build(request,catalog)) &&
                        (await manager.State()) is { Profiles.Length:0, Active:null } && (await manager.ClientMenu(agent)).Boot.Length==0,
                        "A linked console launch reuses its private pairing without creating a profile or a boot preference");
                    check(Denied(()=>ThinClients.Build(request with {Kind="SteamLink"},catalog)) &&
                        Denied(()=>ThinClients.Build(request with {Desktop=new("host.local","7")},catalog)) &&
                        Denied(()=>ThinClients.Build(request with {Desktop=new(node,"--help/")},catalog)),
                        "The agent accepts only Moonlight and validated link and workstation IDs");

                    fake.Inventory = new([Tv],null,null);
                    await menu.Select('v');
                    peers = [server with { Desktops=[] }];
                    await menu.Select('m');
                    check(!menu.Screen.Options[0].Enabled && menu.Screen.Body.Contains("Load the workstation profile on its server"),
                        "A linked server without a workstation explains where to load it");
                    peers = [server with { State="Unreachable", Desktops=[] }];
                    await menu.Select('v');
                    check(menu.Screen.Options[0] is {Enabled:false} offline && offline.Label.Contains("Unreachable"),
                        "An explicit refresh shows an offline server without offering an old address");
                    await menu.Select('m');
                    check(fake.Requests.Count==2 && fake.Requests.Last().Desktop==null &&
                        ThinClients.Build(fake.Requests.Last(),catalog).Moonlight?.Picker==true,
                        "The native picker remains available independently of linked servers");
                    peers = [server];
                    using var boot = await local.PostAsJsonAsync("/local/thin-clients/boot",new ThinClientChoice("Moonlight",Tv.Gpu,Desktop:target));
                    using var steam = await local.PostAsJsonAsync("/local/thin-clients/start",new ThinClientChoice("SteamLink",Tv.Gpu,Desktop:target));
                    check(boot.StatusCode==HttpStatusCode.Conflict && steam.StatusCode==HttpStatusCode.Conflict &&
                        (await manager.ClientMenu(agent)).Boot.Length==0,"Only interactive Moonlight can use a link");
                    disableDuringDiscovery = true;
                    using var revoked = await local.GetAsync("/local/thin-clients/desktops");
                    check(revoked.StatusCode==HttpStatusCode.Forbidden,"Console access revoked during discovery hides the reply");
                    disableDuringDiscovery = false;
                    var previous = discovery;
                    using var denied = await local.GetAsync("/local/thin-clients/desktops");
                    check(denied.StatusCode==HttpStatusCode.Forbidden && previous==discovery,"Web-only access prevents linked inventory reads");
                    access.Save(ProfileAccessSettings.Console);
                }
            }
            finally { await app.StopAsync(); }
        }
        finally { Directory.Delete(root,true); }
    }
}
