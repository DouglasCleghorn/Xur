using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static partial class StreamingClientTests
{
    static readonly GpuDevice Gpu = new("0000:01:00.0","AMD","Display","amdgpu","",8192,[],[],["/dev/dri/card1"],["card1-HDMI-A-1"]);
    static StationAccount Account(Workload w)
    {
        var user=StationAccounts.Username(w);
        return new(user,1005,w.Recipe.Name,"/var/home/"+user);
    }
    static readonly MoonlightSettings External = new("games.local",48089,"Steam Big Picture","2560x1440",120,45000);
    static bool Direct(string[] args, Workload w, int index=1)
    {
        var steamLink=w.Recipe.Kind=="SteamLink";
        var directory=Account(w).Home+(steamLink?SteamLinkPackage.Directory:MoonlightPackage.Directory);
        return args.Contains("--property=PAMName=login") && args.Contains("--setenv=XDG_SEAT="+StationSeats.Seat(w.Id)) &&
        args.Contains("--setenv=QT_QPA_PLATFORM=eglfs") && args.Contains("--setenv=QT_QPA_EGLFS_INTEGRATION=eglfs_kms") &&
        args.Contains("--setenv=QT_QPA_EGLFS_KMS_CONFIG="+directory+"/eglfs.json") &&
        args.Contains("--setenv=QT_QPA_EGLFS_NO_LIBINPUT=1") && args.Contains("--setenv=SDL_VIDEODRIVER=kmsdrm") &&
        args.Contains("--setenv=SDL_VIDEO_DRIVER=kmsdrm") && args.Contains("--setenv=SDL_KMSDRM_DEVICE_INDEX="+index) &&
        args.Contains(steamLink?"/usr/bin/flatpak":directory+"/current/usr/bin/moonlight");
    }
    static bool NoDesktop(Commands fake, string excludedClient="flatpak") => !fake.Calls
        .Where(args=>!args.Any(a=>a.StartsWith("--unit=xur-console-"))).SelectMany(a=>a).Any(a=>
        a.Contains("kwin",StringComparison.OrdinalIgnoreCase) || a.Contains(excludedClient,StringComparison.OrdinalIgnoreCase) ||
        a.Contains("xur-moonlight-display-") || a.Contains("--setenv=WAYLAND_DISPLAY=") || a.Contains("--setenv=DISPLAY=") ||
        a.Contains("plasma") || a.Contains("xur-station-") || a.Contains("sunshine"));

    public static async Task Run(Action<bool,string> check)
    {
        var root = Path.GetFullPath(".build/evidence/streaming-client-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var catalog = new RecipeCatalog(Path.GetFullPath("catalog"));
            var recipe = catalog.Recipes.Single(r => r.Id == MoonlightSettings.RecipeId);
            var w = new Workload("seat", "TV", recipe, [Gpu.Pci], "tv", Devices:new(true), Moonlight:External);
            void Validate(Workload item) => ProfilePolicy.Validate(new("tv","TV",1,[item]),new("one",[Gpu],[]));
            bool Reject(Workload item) { try { Validate(item); return false; } catch(InvalidOperationException) { return true; } }
            Validate(w);
            check(new[]{"10.3.5.7","172.16.0.3","192.168.5.7","100.110.2.8","fd00::9"}.All(ClusterNode.PrivateAddress) &&
                new[]{"127.0.0.1","192.0.2.3","252.0.0.2","169.254.1.2","::1","fe80::2","localhost"}.All(s=>!ClusterNode.PrivateAddress(s)),
                "Only unambiguous private LAN or tailnet addresses can be cluster endpoints");
            check(Reject(w with {User=new("player",1005)}) && Reject(w with { User = new("temporary",0,true) }) && Reject(w with { Moonlight = null }) &&
                Reject(w with { Recipe = catalog.Recipes.Single(r => r.Id == "gaming-workstation") }), "Standalone Moonlight rejects workstation users and other recipes");
            var workstation=w with {Id="gaming",Recipe=catalog.Recipes.Single(r=>r.Id=="gaming-workstation"),Moonlight=null,Devices=new(false),Gpus=["0000:02:00.0"]};
            var controller="controller:"+new string('c',64);
            var client=w with{Devices=new(true,Controllers:[controller])};
            var devices=StationDevicePolicy.Plan([workstation,client],new([],[
                new("/dev/input/event0","Input",ControllerId:controller),new("/dev/snd/controlC0","Audio",Gpu:Gpu.Pci),
                new("/dev/snd/controlC1","Audio",Gpu:workstation.Gpus[0])],[],[new(controller,"Gamepad","Serial","port",["/dev/input/event0"])]));
            bool Conflict(StationDevices claims)
            {
                try{StationDevicePolicy.Validate([client,workstation with{Devices=claims}]);return false;}
                catch(InvalidOperationException){return true;}
            }
            check(devices.Single(d=>d.WorkloadId==w.Id).Nodes.SequenceEqual(["/dev/input/event0","/dev/snd/controlC0"]) &&
                devices.Single(d=>d.WorkloadId==workstation.Id).Audio.SequenceEqual(["/dev/snd/controlC1"]) &&
                Conflict(new(true)) && Conflict(new(false,Controllers:[controller])) && w.Fingerprint!=client.Fingerprint,
                "Workstations and clients share display audio and controller isolation, primary and conflict checks");
            var account=Account(w);
            StationAccounts.VerifyClientAccount(w,account,account);
            bool RejectAccount(StationAccount? saved)
            {
                try{StationAccounts.VerifyClientAccount(w,account,saved);return false;}
                catch(InvalidOperationException){return true;}
            }
            var passwd=Path.Combine(root,"passwd");
            File.WriteAllText(passwd,$"{account.Username}:x:{account.Uid}:1005:Xur Moonlight:{account.Home}:/usr/sbin/nologin\n");
            check(StationAccounts.Read(passwd,includeTemporary:true).Length==0 && account.Username!=Account(workstation).Username &&
                account.Username==Account(w with{Moonlight=new()}).Username && account.Username!=Account(w with{Id="other"}).Username &&
                RejectAccount(null) && RejectAccount(account with{Uid=2000}) && RejectAccount(account with{Home="/var/home/other"}),
                "Each client retains a hidden, receipt-verified account and never adopts an unrelated user");
            var marker=WorkloadRuntime.SeatMarker(w,"boot-a","first-client");
            check(WorkloadRuntime.ClosedClient(w,marker,"boot-a") is {State:"exited",InstanceId:"first-client",Pid:0} &&
                WorkloadRuntime.ClosedClient(w,marker,"boot-b")==null && WorkloadRuntime.ClosedClient(client,marker,"boot-a")==null,
                "A locally closed client retains its invocation for pending stops until the boot or definition changes");
            check(!WorkloadRuntime.ShouldRestore(w,marker,"boot-a") && WorkloadRuntime.ShouldRestore(w,marker,"boot-b") &&
                !WorkloadRuntime.ShouldRestore(client,marker,"boot-b") && WorkloadRuntime.ShouldRestore(workstation,workstation.Fingerprint,"boot-a"),
                "Restore the selected client at boot without reopening a closed client after an agent restart");
            bool RejectDisplay(GpuDevice gpu)
            {
                try{StreamingClientRuntime.DisplayCard(gpu);return false;}catch(InvalidOperationException){return true;}
            }
            check(RejectDisplay(Gpu with{Displays=[]}) && RejectDisplay(Gpu with{Displays=["card10-HDMI-A-1"]}) &&
                RejectDisplay(Gpu with{Cards=["/tmp/card1"]}) &&
                StreamingClientRuntime.DisplayCard(Gpu with{Cards=["/dev/dri/card0","/dev/dri/card1"]})=="/dev/dri/card1",
                "Only a connected DRM card belonging to the chosen GPU can take the seat");
            check(new[] { "https://example.org", "host:8443", "-other", "two computers", "host/evil", "x\n" }
                .All(host => Reject(w with {Moonlight = External with {Host = host}})) &&
                Reject(w with {Moonlight = External with {App = "--help"}}) && Reject(w with {Moonlight = External with {Fps=0}}) &&
                Reject(w with {Moonlight = External with {NodeId=Guid.NewGuid().ToString("N"), StationId="42"}}),
                "External host, CLI option, quality and mixed cluster settings are validated");
            check((External with {Host="fd00::5"}).Address=="[fd00::5]:48089" && new MoonlightSettings("games.local").Address=="games.local:47989" &&
                External.StreamArguments().SequenceEqual(new[]{"stream","games.local:48089","Steam Big Picture","--display-mode","fullscreen",
                    "--resolution","2560x1440","--fps","120","--no-quit-after","--bitrate","45000"}), "A fullscreen stream uses separate arguments and keeps the host app running");
            check((w with {Name="Bedroom"}).Fingerprint == w.Fingerprint &&
                (w with {Moonlight = External with {Fps=90}}).Fingerprint != w.Fingerprint &&
                (w with {Moonlight = External with {Host="elsewhere"}}).Fingerprint != w.Fingerprint,
                "Moonlight target and quality changes restart the session, renaming preserves it");

            var form = new FormCollection(new Dictionary<string,StringValues>
            {
                ["moonlight-target-2"]="external", ["moonlight-host-2"]="games.local", ["moonlight-port-2"]="48089",
                ["moonlight-app-2"]="Steam Big Picture", ["moonlight-resolution-2"]="2560x1440", ["moonlight-fps-2"]="120",
                ["moonlight-bitrate-2"]="45000"
            });
            check(MoonlightForm.Read(form,2,recipe.Id)==External && MoonlightForm.Read(form,2,"gaming-workstation")==null,
                "Only the requested client row accepts stream settings");
            using (var store = new ProfileStore(root))
            {
                var manager = new ProfileManager(store,new Runtime(),new Gateway(),catalog);
                var profile = await manager.Create();
                var saved = await manager.SaveSelection(profile.Id,profile.Revision,[new(null,recipe.Id,[Gpu.Pci],Devices:new(true),Moonlight:External)]);
                var plan = await manager.Preview(saved.Id);
                var selected=plan.Target.Workloads.Single();
                check(selected is {User:null,Devices.Primary:true,Recipe.Kind:"Moonlight"} && selected.Moonlight==External && plan.Steps.Any(s=>s.Kind=="Start")
                    && (await manager.Stations()).Length==0 && WorkstationView.Build(await manager.State(),[]).Length==0,
                    "Saved client profiles round-trip without a workstation identity or local user");
                var changed=await manager.SaveSelection(saved.Id,saved.Revision,[new(selected.Id,recipe.Id,[Gpu.Pci],Devices:new(true),Moonlight:new())]);
                check(changed.Workloads.Single().Id==selected.Id,"Changing a destination keeps this client's paired computers");
            }
            await ProfileFlow(root,catalog,recipe,check);
            await SteamLink(root,catalog,w,check);
            await Seats(root,catalog,check);
            var fake = new Commands();
            await new StreamingClientRuntime(root,fake.Run).Launch(w,Gpu,account);
            var prepare=fake.Calls.Single(a=>a.Contains(MoonlightPackage.Prepare));
            check(prepare.Contains("--wait") && !prepare.Contains("--property=PAMName=login") &&
                prepare[^2]==account.Home+MoonlightPackage.Directory && prepare[^1]=="""{"device":"/dev/dri/card1"}""" &&
                fake.Calls.Where(a=>a.Contains("--collect")).All(a=>a.Contains("--property=User="+account.Username)&&a.Contains("--property=Slice=user-1005.slice")) &&
                fake.Calls.Last(a=>a.Contains("stream")).Contains("Steam Big Picture"),"Preparation and playback use the same dedicated, restricted account");
            check(Direct(fake.Calls.Single(a=>a.Contains("list")),w) && Direct(fake.Calls.Single(a=>a.Contains("stream")),w) &&
                NoDesktop(fake),"Native app listing and playback use the same card without a compositor or desktop services");
            await NativeCommands(root,w,check);
            await Handoff(root,w,fake,check);
            fake = new Commands { Paired=false };
            await new StreamingClientRuntime(root,fake.Run).Launch(w,Gpu,account);
            check(Direct(fake.Calls.Single(a=>a.Contains(StreamingClientRuntime.ExternalPair)),w) && NoDesktop(fake) && !fake.Calls.Any(a=>a.Contains("--pin")),
                "An external server keeps its interactive pairing prompt");
            fake = new Commands();
            var moved=Gpu with {Cards=["/dev/dri/card0","/dev/dri/card12"], Displays=["card12-DP-1"]};
            await new StreamingClientRuntime(root,fake.Run).Launch(w with {Moonlight=new()},moved,account);
            check(!fake.Calls.Any(a=>a.Contains("list")||a.Contains("stream")) && NoDesktop(fake) &&
                fake.Calls.Single(a=>a.Contains(MoonlightPackage.Prepare))[^1]=="""{"device":"/dev/dri/card12"}""" &&
                Direct(fake.Calls.Single(a=>a.Contains("--unit="+StreamingClientRuntime.Unit(w))),w,12),
                "The picker follows DRM renumbering for Qt and SDL without starting a desktop");
            await Protocol(root,w,check);
        }
        finally { Directory.Delete(root,true); }
    }

    static async Task NativeCommands(string root,Workload w,Action<bool,string> check)
    {
        // Exercise the actual argument passing, exit handling and offline path
        // without touching the host's RPM database, seat or home directories.
        var home=Directory.CreateDirectory(root+"/native").FullName;
        var path=home+MoonlightPackage.Directory;
        var bin=Directory.CreateDirectory(path+"/current/usr/bin").FullName;
        void Script(string name,string body)
        {
            File.WriteAllText(bin+"/"+name,"#!/bin/bash\n"+body+"\n");
            File.SetUnixFileMode(bin+"/"+name,(UnixFileMode)448);
        }
        Script("rpm","case $2 in '%{fedora}') echo 999;; '%{_arch}') echo x86_64;; *) exit 2;; esac");
        Script("dnf5","exit 1");
        Script("moonlight","""
            printf '<%s>' "$@"
            if [[ $1 == list && -e $0.reject ]]; then exit 1; fi
            """);
        File.WriteAllText(path+"/current/fedora-999-x86_64","");
        const string settings="/Moonlight Game Streaming Project/Moonlight.conf";
        var legacy=home+"/.var/app/com.moonlight_stream.Moonlight/config"+settings;
        Directory.CreateDirectory(Path.GetDirectoryName(legacy)!);
        File.WriteAllText(legacy,"synthetic pairing");
        Task<ProcessResult> Prepare(string card)=>Processes.Run("/usr/bin/env",["HOME="+home,"PATH="+bin+":/usr/bin:/bin",
            "/bin/bash","-c",MoonlightPackage.Prepare,"xur",path,JsonSerializer.Serialize(new{device=card})]);
        var first=await Prepare("/dev/dri/card1");
        check(first.ExitCode==0 && File.ReadAllText(home+"/.config"+settings)=="synthetic pairing",
            "An installed native runtime works offline and imports the previous client's settings");
        File.WriteAllText(home+"/.config"+settings,"new pairing");
        check((await Prepare("/dev/dri/card12")).ExitCode==0 && File.ReadAllText(home+"/.config"+settings)=="new pairing" &&
            File.ReadAllText(path+"/eglfs.json").Trim()=="""{"device":"/dev/dri/card12"}""",
            "Changing DRM cards rewrites the EGLFS device and preserves native pairings");
        var client=bin+"/moonlight";
        Task<ProcessResult> ExternalPrompt()=>Processes.Run("/bin/bash",["-c",StreamingClientRuntime.ExternalPair,"xur",client,..w.Moonlight!.StreamArguments()]);
        var external=await ExternalPrompt();
        check(external.ExitCode==0 && external.StandardOutput.StartsWith("<pair><games.local:48089><stream><games.local:48089><Steam Big Picture>"),
            "The external pairing dialog hands the display back before streaming with the original app argument");
        File.WriteAllText(client+".reject","");
        var rejected=await ExternalPrompt();
        check(rejected.ExitCode!=0 && !rejected.StandardOutput.Contains("stream"),"An unconfirmed external pairing cannot start a stream");
    }

    static async Task ProfileFlow(string root,RecipeCatalog catalog,Recipe recipe,Action<bool,string> check)
    {
        using var store=new ProfileStore(Path.Combine(root,"forms-"+recipe.Kind));
        var runtime=new Runtime();
        var manager=new ProfileManager(store,runtime,new Gateway(),catalog);
        var empty=await manager.Create();
        var builder=WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0));
        await using var app=builder.Build();
        var device=new Appliance();
        device.Agent.Dispose(); // Any attempt to fetch a workstation user fails this test.
        app.MapProfiles(device,manager,catalog);
        await app.StartAsync();
        try
        {
            using var http=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false}){BaseAddress=new Uri(app.Urls.Single())};
            using var request=new FormUrlEncodedContent([
                new("id",empty.Id),new("revision",empty.Revision.ToString()),
                new("workloadId",""),new("recipe",recipe.Id),new("gpus-0",Gpu.Pci),new("primary-0","true"),
                new("moonlight-target-0","picker"),new("steam-link-auto-0","true"),new("controller-0","controller:"+new string('f',64)),
                new("workloadId",""),new("recipe","gaming-workstation"),new("gpus-1",Runtime.Other.Pci),
                new("stationId",""),new("stationName","Desk"),new("stationUser","temporary")]);
            using var response=await http.PostAsync("/profiles/save",request);
            check(response.StatusCode==HttpStatusCode.Redirect,"Saving a mixed client profile does not require the workstation account service");
            var profile=(await manager.State()).Profiles.Single();
            check(profile.Workloads is [{User:null,Devices.Primary:true,Devices.Controllers.Length:1} receiver,
                {Recipe.Kind:"Workstation",Name:"Desk",User.Temporary:true}] && (await manager.Stations()).Length==1 &&
                receiver.Recipe.Id==recipe.Id && (recipe.Kind=="SteamLink"
                    ? receiver is {SteamLinkAutoConnect:true,Moonlight:null}
                    : receiver is {SteamLinkAutoConnect:false,Moonlight.Picker:true}),
                recipe.Name+" binds its own settings and devices without a workstation identity");
            async Task Apply(ProfilePlan plan)
            {
                await manager.Apply(new(plan.Id,plan.Digest));await manager.Wait();
                check((await manager.State()).Operation?.Stage=="Complete","Display workload transition completes with verified runtime state");
            }
            await Apply(await manager.Preview(profile.Id));
            var id=profile.Workloads[0].Id;
            var before=runtime.Running[id];
            runtime.Running[id]=before with{State="exited",Pid=0};
            var reload=await manager.Preview(profile.Id);
            check(reload.Steps.Any(s=>s.Kind=="Start" && s.WorkloadId==id) && reload.Steps.Any(s=>s.Kind=="Keep" && s.WorkloadId!=id),
                "Reloading a closed client leaves an unchanged desktop running");
            await Apply(reload);
            check(runtime.Running[id].InstanceId!=before.InstanceId && runtime.Running.Count==2,"Reload starts a fresh "+recipe.Name+" instance");
            await Apply(await manager.PreviewUnload());
            check(runtime.Running.Count==0,"Unloading a mixed profile stops the client and workstation");
        }
        finally{await app.StopAsync();}
    }

    static async Task Handoff(string root,Workload w,Commands fake,Action<bool,string> check)
    {
        var receipts=Directory.CreateDirectory(root+"/receipts").FullName;
        File.WriteAllText(receipts+"/"+w.Id+".json",JsonSerializer.Serialize(w));
        var tools=Directory.CreateDirectory(root+"/tools").FullName;
        File.WriteAllText(tools+"/kmscon","");File.WriteAllText(tools+"/client","");
        var consoles=new DisplayConsoles(receipts,root+"/run",fake.Run,()=>Task.FromResult(new[]{Gpu}),tools,root+"/sys");
        var runtime=new StreamingClientRuntime(root,fake.Run);
        await consoles.FinishHandoff(Gpu.Pci);
        check(!await runtime.Closed(w) && fake.ConsoleStarts==0 && (await runtime.Inspect(w))?.State=="running",
            "A standalone display suppresses the local console while "+w.Recipe.Name+" is running");
        fake.Active.Remove(StreamingClientRuntime.Unit(w));
        check(await runtime.Closed(w),"Closing the native client releases the only display owner");
        await consoles.Release(Gpu.Pci);
        await runtime.StopUnits(w);
        await consoles.FinishHandoff(Gpu.Pci);
        bool DirectOnly(Commands commands)=>w.Recipe.Kind=="SteamLink"?SteamLinkOnly(commands):NoDesktop(commands);
        check(!fake.Active.Contains(StreamingClientRuntime.Unit(w)) && fake.ConsoleStarts==1 && DirectOnly(fake),
            "After the client closes the local console starts once");
        foreach(var stage in w.Recipe.Kind=="SteamLink"?new[]{"prepare","start","exit"}:new[]{"prepare","list","start","exit"})
        {
            fake=new Commands{FailAt=stage};
            var attempt=new DisplayConsoles(receipts,root+"/run",fake.Run,()=>Task.FromResult(new[]{Gpu}),tools,root+"/sys");
            var failed=false;
            await attempt.Release(Gpu.Pci);
            try{await new StreamingClientRuntime(root,fake.Run).Launch(w,Gpu,Account(w));}
            catch(InvalidOperationException e){failed=stage!="list" || e.Message.Contains("KMSDRM on /dev/dri/card1");}
            finally{await attempt.FinishHandoff(Gpu.Pci);}
            check(failed && DirectOnly(fake) && fake.ConsoleStarts==1 &&
                fake.Calls.Count(a=>a.Contains("--unit="+StreamingClientRuntime.Unit(w)))==(stage is "prepare" or "list"?0:1),
                "A "+w.Recipe.Name+" "+stage+" failure returns the console without a fallback or second client");
        }
    }

    static async Task Protocol(string root,Workload workload,Action<bool,string> check)
    {
        var clock = new Clock();
        var ports = new Dictionary<string,int>();
        var servers = new List<WebApplication>();
        var certificates = new List<X509Certificate2>();
        var approvals = new List<ClusterRequest>();
        // Real Kestrel TLS, pinning, credentials and request bodies. Only the
        // test socket route and the local workstation agent are substituted.
        async Task<ClusterRegistry> Machine(int number, string? localAddress=null)
        {
            var address="192.168.2."+number;
            var folder = Directory.CreateDirectory(Path.Combine(root,number.ToString())).FullName;
            var cert=LocalTls.Load(folder);certificates.Add(cert);
            var transport = new ClusterTransport(async (connection,ct) =>
            {
                var socket = new Socket(AddressFamily.InterNetwork,SocketType.Stream,ProtocolType.Tcp);
                socket.Bind(new IPEndPoint(IPAddress.Parse("127.0.0."+number),0));
                await socket.ConnectAsync(IPAddress.Loopback,ports[connection.DnsEndPoint.Host],ct);
                return new NetworkStream(socket,ownsSocket:true);
            });
            var registry = new ClusterRegistry(folder,"Server "+number,cert.GetCertHashString(HashAlgorithmName.SHA256),clock,transport,()=>[localAddress??address]);
            var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k=>k.Listen(IPAddress.Loopback,0,c=>c.UseHttps(cert)));
            var app=builder.Build();servers.Add(app);
            app.Use(async (context,next) =>
            {
                context.Connection.RemoteIpAddress=IPAddress.Parse("192.168.2."+context.Connection.RemoteIpAddress!.GetAddressBytes()[3]);
                await next();
            });
            var agent=new HttpClient(new Agent(approvals)){BaseAddress=new Uri("http://localhost")};
            app.Lifetime.ApplicationStopped.Register(agent.Dispose);
            new ClusterEndpoints(registry,agent).UseProtocol(app,()=>true);
            await app.StartAsync();
            ports[address]=new Uri(app.Urls.Single()).Port;
            return registry;
        }

        try
        {
            var hub=await Machine(1);var seat=await Machine(2);var host=await Machine(3);
            bool wrongAddress=false;
            try { hub.Create("192.168.2.2"); } catch(InvalidOperationException){wrongAddress=true;}
            check(wrongAddress && hub.Current==null,"A coordinator can advertise only its own private address");
            hub.Create("192.168.2.1");
            var translated=await Machine(4,"10.0.0.4");
            bool rejectedNat=false;
            try {await translated.Join(hub.Invite(),default);} catch(InvalidOperationException){rejectedNat=true;}
            check(rejectedNat && translated.Current==null && hub.Current?.Members?.Length==1,"A translated source address rolls back enrollment");
            var stale=hub.Invite();clock.Now=clock.Now.AddMinutes(11);
            async Task<bool> Refused(Func<Task> action)
            {
                try {await action();return false;} catch(HttpRequestException){return true;}
            }
            check(await Refused(()=>seat.Join(stale,default)),"Expired invitations fail");
            var code=hub.Invite();
            await seat.Join(code,default);
            check(await Refused(()=>host.Join(code,default)),"One-time invitations cannot be reused");
            await host.Join(hub.Invite(),default);
            var local=seat.Current!;var remote=host.Current!;
            check(File.GetUnixFileMode(root+"/2/cluster.json")== (UnixFileMode.UserRead|UnixFileMode.UserWrite) &&
                local.Members==null && !File.ReadAllText(root+"/2/cluster.json").Contains(remote.Local.Key),
                "A client keeps only its credentials in private storage");
            var directory=await local.Request<ClusterServer[]>(new("directory"),transport:seat.Transport);
            check(directory.Length==3 && directory.All(s=>s.Online) && !JsonSerializer.Serialize(directory).Contains(local.Local.Key),
                "Members discover every server over pinned HTTPS without administrator secrets");
            check(await Refused(()=>host.Transport.Send<string[]>(local.Coordinator,local.Local.Key,new("members"),default)) &&
                await Refused(()=>seat.Transport.Send<string[]>(local.Coordinator with{Certificate=new string('1',64)},local.Local.Key,new("members"),default)) &&
                await Refused(()=>local.Request<bool>(new("approve"),transport:seat.Transport)), "A wrong address, changed certificate or callback credential fails closed");
            var target=new MoonlightSettings(NodeId:remote.Local.Node.Id,StationId:"7");
            check((await local.Resolve(target,transport:seat.Transport)).Address=="192.168.2.3:48089",
                "Cluster launch resolves the live desktop and its non-default port");
            var fake=new Commands{Paired=false};
            await new StreamingClientRuntime(root+"/2",fake.Run,seat.Transport).Launch(workload with{Moonlight=target},Gpu,Account(workload));
            check(approvals.Count==1 && approvals[0].Address==local.Local.Node.Address && approvals[0].NodeId==local.Local.Node.Id &&
                approvals[0].StationId=="7" && approvals[0].Pin?.Length==4 && fake.Calls.Any(a=>a.Contains("stream")&&a.Contains("192.168.2.3:48089")) &&
                Direct(fake.Calls.Single(a=>a.Contains(StreamingClientRuntime.PairDialog)),workload) && NoDesktop(fake) &&
                fake.Calls.FindIndex(a=>a.Contains("stop")) < fake.Calls.FindLastIndex(a=>a.Contains("list")),
                "A cluster profile pairs automatically and verifies the saved client before streaming");
            fake=new Commands{Paired=false,ClosePairEarly=true};
            bool interrupted=false;
            try {await new StreamingClientRuntime(root+"/2",fake.Run,seat.Transport).Launch(workload with{Moonlight=target},Gpu,Account(workload));}
            catch(InvalidOperationException){interrupted=true;}
            check(interrupted && fake.Calls.Any(a=>a.Contains("stop")) && !fake.Calls.Any(a=>a.Contains("stream")),
                "Closing the native pairing window early cancels the approval and prevents streaming");
            var pending = JsonSerializer.SerializeToElement(new { pairings=new[] { new{id="wrong",address="192.168.2.1"},new{id="right",address="::ffff:192.168.2.2"} } });
            check(ClusterStreaming.Match(pending,"192.168.2.2")=="right" && ClusterStreaming.Match(pending,"192.168.2.3")==null,
                "The host matches the authenticated client IP including mapped IPv4");
            bool ambiguous=false;
            try { ClusterStreaming.Match(JsonSerializer.SerializeToElement(new{pairings=new[]{new{address="192.168.2.2"},new{address="192.168.2.2"}}}),"192.168.2.2"); }
            catch(InvalidOperationException){ambiguous=true;}
            check(ambiguous,"Ambiguous requests fail without approving either client");
            hub.Remove(local.Local.Node.Id);
            check(await Refused(()=>local.Request<ClusterServer[]>(new("directory"),transport:seat.Transport)),
                "A removed member immediately loses discovery");
            var removedId=Guid.NewGuid().ToString();
            var clients=JsonSerializer.SerializeToElement(new { named_certs = new[] {
                new{name="Xur cluster "+local.Local.Node.Id,uuid=removedId},
                new{name="Xur cluster "+remote.Local.Node.Id,uuid=Guid.NewGuid().ToString()},
                new{name="My laptop",uuid=Guid.NewGuid().ToString()} } });
            check(ClusterStreaming.Removed(clients,await remote.Request<string[]>(new("members"),transport:host.Transport)).SequenceEqual([removedId]),
                "Reconciliation only removes the departed member's managed pairing");
            await servers[2].StopAsync();
            var remaining=await hub.Current!.Request<ClusterServer[]>(new("directory"),transport:hub.Transport);
            check(remaining.Length==2 && remaining.Count(s=>s.Online)==1,"One offline peer does not hide the rest of the cluster");
        }
        finally
        {
            foreach(var server in servers){await server.StopAsync();await server.DisposeAsync();}
            foreach(var cert in certificates)cert.Dispose();
        }
    }

    sealed class Agent(List<ClusterRequest> approvals):HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken stop)
        {
            if(request.RequestUri!.AbsolutePath=="/cluster/desktops")
                return new(HttpStatusCode.OK){Content=JsonContent.Create(new[]{new ClusterDesktop("7","Games",48089,"Ready")})};
            approvals.Add((await request.Content!.ReadFromJsonAsync<ClusterRequest>(stop))!);
            return new(HttpStatusCode.OK);
        }
    }
    sealed class Commands
    {
        public bool Paired=true;
        public string? FailAt;
        public int ConsoleStarts;
        public HashSet<string> Active=[];
        public bool ClosePairEarly;
        readonly TaskCompletionSource<ProcessResult> dialog = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<string[]> Calls=[];
        public Task<ProcessResult> Run(string exe,string[] args,int timeout)
        {
            Calls.Add(args);
            if(args.Contains("--unit=xur-moonlight-pair-seat.service") && !ClosePairEarly)return dialog.Task;
            if(exe=="systemd-run" && args.FirstOrDefault(a=>a.StartsWith("--unit=")) is {} unit)
            {
                if(args.Contains(MoonlightPackage.Prepare)||args.Contains(SteamLinkPackage.Prepare))return Task.FromResult(new ProcessResult(FailAt=="prepare"?1:0,""));
                if(unit.Contains("-client-") && FailAt is "start" or "exit")
                    return Task.FromResult(new ProcessResult(FailAt=="start"?1:0,""));
                if(unit.StartsWith("--unit=xur-console-"))ConsoleStarts++;
                Active.Add(unit[7..]);
            }
            if(exe=="systemctl" && args[0]=="stop")Active.Remove(args[1]);
            ProcessResult result = exe switch
            {
                "systemctl" when args[0]=="is-active"=>new(Active.Contains(args[1])?0:3,""),
                "systemctl" when args[0]=="show" && args.Contains("--value")=>new(0,Active.Contains(args[1])?"active":"inactive"),
                "systemctl" when args[0]=="show"=>new(0,Active.Contains(args[1])?"LoadState=loaded\nActiveState=active\nTransient=yes\nMainPID=567\nInvocationID=fixture":"LoadState=not-found"),
                "systemctl" when args[0]=="stop"=>new(0,""),
                _ when args.Contains("list") && FailAt=="list"=>new(134,"Qt Fatal: Could not open DRM device"),
                _ when args.Contains("list")=>Paired?new(0,"Desktop\nSteam Big Picture\n"):new(255,"Computer Games has not been paired."),
                _=>new(0,"")
            };
            if(args.Contains("stop")){Paired=true;dialog.TrySetResult(new(0,""));}
            return Task.FromResult(result);
        }
    }
    sealed class Runtime:IWorkloadRuntime
    {
        public static readonly GpuDevice Other=Gpu with{Pci="0000:02:00.0",Cards=["/dev/dri/card2"]};
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string,RuntimeInstance> Running=new();
        public Task<RuntimeObservation> Observe()=>Task.FromResult(new RuntimeObservation("local",[Gpu,Other],Running.Values.ToArray()));
        public Task<RuntimeInstance> Start(Workload w)=>Task.FromResult(Running[w.Id]=new(w.Id,w.Fingerprint,Guid.NewGuid().ToString("N"),120,"boot","","running",w.Gpus));
        public Task Stop(RuntimeStop request)
        {
            if(!Running.TryRemove(request.Id,out var instance) || instance.InstanceId!=request.InstanceId)
                throw new InvalidOperationException("Unexpected instance");
            return Task.CompletedTask;
        }
    }
    sealed class Gateway:IWorkloadGateway
    {
        public Task Drain(string id)=>Task.CompletedTask;
        public Task Publish(BackendRoute[] routes)=>routes.Length==0?Task.CompletedTask:throw new InvalidOperationException("Display workloads have no routes");
    }
}
