using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xur.Control;
using Xur.Domain;
static class ControlPanelRender
{
    public static async Task Run(string output, bool documentation = false)
    {
        var root=Path.GetFullPath(Path.Combine(".build/evidence","h-"+Guid.NewGuid().ToString("N")[..12]));Directory.CreateDirectory(root);Directory.CreateDirectory(output);
        var previousState=Environment.GetEnvironmentVariable("XUR_STATE");
        var previous=Environment.GetEnvironmentVariable("XUR_RUN");var mode=Environment.GetEnvironmentVariable("XUR_MODE");
        Environment.SetEnvironmentVariable("XUR_RUN",root);Environment.SetEnvironmentVariable("XUR_MODE","Installed");
        var builder=WebApplication.CreateBuilder();builder.Logging.ClearProviders();builder.WebHost.ConfigureKestrel(k=>k.ListenUnixSocket(root+"/agent.sock"));
        await using var agent=builder.Build();
        agent.MapGet("/system",()=>new SystemSnapshot(12,32L<<30,128L<<30,400L<<30,1000L<<30,1234,[]));
        var gpu=new GpuDevice("0000:01:00.0","NVIDIA","NVIDIA GeForce RTX 3090","nvidia","",24576,[],[]);
        GpuTelemetrySnapshot Gpus()=>new(DateTimeOffset.UtcNow,Enumerable.Range(1,4).Select(n=>new GpuTelemetry(gpu with{Pci=$"0000:0{n}:00.0"},"test",new(DateTimeOffset.UtcNow,MemoryUsedMiB:n==4?null:n*4096,MemoryTotalMiB:24576),[],[])).ToArray());
        agent.MapGet("/gpu-telemetry",Gpus);
        agent.MapGet("/gpu-telemetry/latest",Gpus);
        bool storageUnavailable=false,modelsOnShare=false;
        agent.MapGet("/storage-usage",()=>new StorageUsageSnapshot(DateTimeOffset.UtcNow,false,
            [new("/dev/nvme0n1p2","btrfs",["/","/var","/sysroot","/etc/ostree/deploy/default/"+new string('a',64)],500L<<30,(modelsOnShare?400L:476L)<<30,(modelsOnShare?100L:24L)<<30),
             new("/dev/nvme2n1p1","ext4",["/projects"],1L<<40,890L<<30,128L<<30),
             new("/dev/sdb1","ext4",["/archive"],2L<<40,1580L<<30,468L<<30),
             new("/dev/sdc1","btrfs",["/scratch"],500L<<30,292L<<30,208L<<30),
             new("/dev/mapper/data","xfs",["/data"],1L<<40,200L<<30,824L<<30)],
            [new("/dev/nvme0n1","System SSD",500L<<30,["/dev/nvme0n1p2"],["/","/var"],new(80)),
             new("/dev/nvme1n1","Data SSD",1L<<40,["/dev/dm-0"],["/data"],new(100)),
             new("/dev/nvme2n1","Project NVMe",1L<<40,["/dev/nvme2n1p1"],["/projects"],new(93)),
             new("/dev/sdb","Archive HDD",2L<<40,["/dev/sdb1"],["/archive"]),
             new("/dev/sdc","Scratch SSD",500L<<30,["/dev/sdc1"],["/scratch"],new(87)),
             new("/dev/sda","USB archive",2L<<40,[],[],new(UnavailableReason:"Write endurance not reported"))],
            [new("Models",["/var/lib/xur/models","/var/lib/xur/model-sets"],156L<<30),new("User files",["/var/home"],62L<<30),
             new("Containers & engines",["/var/lib/containers/storage"],38L<<30),new("Unsloth data",["/data/training"],25L<<30),
             new("System logs",["/var/log"],1320L<<20)],
            Inventory:new([
                new(new string('1',64),"Qwen/Qwen4-32B","Hugging Face","system",["models/huggingface/hub/models--Qwen--Qwen4-32B"],["/var/lib/xur/models/huggingface/hub/models--Qwen--Qwen4-32B"],62L<<30,18,["/var/lib/xur/models/huggingface/hub/models--Qwen--Qwen4-32B"]),
                new(new string('2',64),"Studio training set","Workspace","a111-b222",["workspace/Studio training set"],["/data/training/Studio training set"],25L<<30,2814),
                new(new string('3',64),"Aurora-22B-Q5_K_M.gguf","GGUF set","system",["model-sets/"+new string('e',64)],["/var/lib/xur/model-sets/"+new string('e',64)],15L<<30,3),
                new(new string('4',64),"Studio export <April>.zip","Workspace","system",["workspace/Studio export <April>.zip"],["/var/lib/containers/storage/volumes/example/_data/Studio export <April>.zip"],6L<<30,1)
            ],[])));
        var datasetsId="smb-"+new string('a',32);
        var modelsId="smb-"+new string('b',32);
        var shares=new NetworkSharesStatus(new("192.0.2.10",false),
            [new("smb-"+new string('c',32),"datasets","/srv/datasets","reader",1000,1000,true,"fixture-uuid")],
            [new(new(modelsId,"NAS models","nas.example","models","writer","",1000,1000,ReadOnly:false),"/var/mnt/xur-smb/"+modelsId,true,null),
             new(new(datasetsId,"NAS datasets","nas.example","datasets","reader","",1000,1000),"/var/mnt/xur-smb/"+datasetsId,false,"Not mounted. Connect or start an assigned workload.")],
            false,true,false,null);
        StorageMount[] mounts=[
            new("remote","/var/mnt/xur-smb/"+modelsId,"//nas.example/models","cifs",8L<<40,5L<<40,3L<<40,false,false,false),
            new("local","/srv","/dev/sda1","ext4",500L<<30,465L<<30,30L<<30,true,true,false,"fixture-uuid")];
        agent.MapGet("/storage/network",()=>storageUnavailable
            ?shares with{Connections=[shares.Connections[0] with{NeedsReconnect=true},shares.Connections[1]]}
            :shares);
        agent.MapGet("/storage/mounts",IResult()=>storageUnavailable?Results.BadRequest():Results.Json(mounts));
        agent.MapGet("/timezone",()=>new TimezoneStatus("America/Denver",["UTC","America/Denver"],true));
        agent.MapGet("/network/settings",()=>new NetworkSettingsStatus([new("eno1","02:00:00:00:00:10","Connected",["192.0.2.10/24"],"uuid",new("manual",["192.0.2.10/24"],"192.0.2.1",["192.0.2.53"]),new("auto"),true)],null));
        WifiStatus? wifi=new(true,true,[new("wlan0","02:00:00:00:00:30","disconnected",null,"/device/1","Example Wi-Fi adapter","example_wifi","1.0"),new("wlan1","02:00:00:00:00:31","disconnected",null,"/device/2","USB Wi-Fi adapter","example_usb","1.0")]);
        agent.MapGet("/network/wifi",IResult()=>wifi==null?Results.Conflict(new{error="Unavailable"}):Results.Json(wifi));
        agent.MapGet("/ntp",()=>new NtpStatus(true,true,true,["time.cloudflare.com"],""));
        DiagnosticSshStatus diagnosticSsh=new();
        agent.MapGet("/diagnostics/ssh",()=>diagnosticSsh);
        agent.MapGet("/storage/locations",IResult()=>{
            if(storageUnavailable)return Results.Conflict();
            var models=modelsOnShare?new DataStorageGroup("models","Xur model library",modelsId,[mounts[0].Path+"/xur/models",mounts[0].Path+"/xur/model-sets"],mounts[0].Available,null)
                :new DataStorageGroup("models","Xur model library","inherit",["/var/lib/xur/models","/var/lib/xur/model-sets"],24L<<30,null);
            return Results.Json(new DataStorageStatus("system",[new("data","/data","/dev/mapper/data","xfs",1L<<40,200L<<30,824L<<30,true,true,false,"a111-b222"),
                new("projects","/projects","/dev/nvme2n1p1","ext4",1L<<40,890L<<30,128L<<30,true,true,false,"a222-c333")],
                [models,new("unsloth","Unsloth workspace and Studio","inherit",["/var/lib/containers/storage/volumes/example/_data"],24L<<30,null),
                 new("containers","Container storage","system",["/var/lib/containers/storage"],24L<<30,null)],
                false,null,shares.Connections,modelsOnShare?100L<<30:24L<<30,ShareUsage:StorageShare.Build(shares,mounts)));
        });
        agent.MapGet("/models",()=>new ModelScanStatus(DateTimeOffset.UtcNow,false,[
            new("Qwen/Qwen4-32B","/var/lib/xur/models/huggingface/hub/models--Qwen--Qwen4-32B/snapshots/example","Safetensors",62L<<30,18,"Xur model storage","/var/lib/xur/models/huggingface/hub/models--Qwen--Qwen4-32B",AvatarPublisher:"Qwen"),
            new("GGUF fixture <safe>","/var/lib/xur/models/fixture.gguf","GGUF",1L<<30,1,"Xur model storage","/var/lib/xur/models/fixture.gguf"),
            new("owner/fixture","/var/lib/containers/storage/volumes/xur-cache-fixture/_data/huggingface/hub/models--owner--fixture/snapshots/revision","Safetensors",2L<<30,1,"Persistent engine cache","/var/lib/containers/storage/volumes/xur-cache-fixture/_data/huggingface/hub/models--owner--fixture",AvatarPublisher:"owner"),
            new("External fixture","/mnt/archive/external.gguf","GGUF",3L<<30,1,"Attached storage","/mnt/archive/external.gguf",External:true),
            new("External weights","/mnt/archive/weights","Safetensors",2L<<30,2,"Attached storage","/mnt/archive/weights",External:true),
            new("External repository","/mnt/hub/models--example--cache/snapshots/main","Safetensors",1L<<30,1,"Attached storage","/mnt/hub/models--example--cache",External:true),
            new("Unmounted fixture","/dev/sdb1:/data/other","Safetensors",1L<<30,1,"Attached storage",DeleteUnavailableReason:"Mount this drive with write access and scan storage again.")
        ],[],[],AvatarsPending:true));
        agent.MapGet("/storage/trim",()=>new TrimStatus(false,"ActiveState=active\nNextElapseUSecRealtime=Mon 2026-12-14 00:30:00 MST","Result=success\nExecMainExitTimestamp=Mon 2026-12-07 00:31:16 MST",[new("ssd","/etc","/dev/nvme0n1p2[/ostree/deploy/default/deploy/"+new string('a',64)+".0/etc]","btrfs",1000,400,500,true,true,false),new("readonly","/boot","/dev/nvme1n1p1","ext4",1000,400,500,true,false,true)],[]));
        agent.MapGet("/updates/window",()=>new UpdateNotice(null));
        agent.MapGet("/updates",()=>new OsUpdateStatus(null,new("new","digest","image",false),null,null,false,true,false,null,""));
        agent.MapGet("/application-updates",()=>new ApplicationUpdateStatus("http://192.0.2.10:8088",new("current","1"),null,null,null,false,true,"local","-----BEGIN PUBLIC KEY-----\nfixture\n-----END PUBLIC KEY-----","http://192.0.2.10:8088"));
        agent.MapGet("/station-devices",()=>new StationDeviceInventory([new("usb:"+new string('a',64),"Desk hub","Serial","/usb/hub",true,false,[],[],Serial:"hub-serial"),new("usb:"+new string('b',64),"Keyboard","Port","/usb/keyboard",false,false,[],[]),new("usb:"+new string('c',64),"Second hub","Serial","/usb/hub2",true,false,[],[],Serial:"hub-serial")],[],[],[
            new("controller:"+new string('a',64),"Xbox controller","Serial","/usb/receiver/gip0",[],Serial:"fixture-pad-a"),
            new("controller:"+new string('b',64),"Xbox controller","Serial","/usb/receiver/gip1",[],Serial:"fixture-pad-b"),
            new(null,"Xbox controller without serial","Unavailable","/usb/receiver/gip2",[],Problem:"The driver does not report a stable controller identity. Assign the whole receiver or hub instead.")
        ]));
        StationStreamStatus[] streams=[];
        agent.MapGet("/workstations",()=>streams);
        agent.MapGet("/station-allocations",()=>Array.Empty<StationDeviceAllocation>());
        var stationAccount = new StationAccount("example-user", 1000, "Example user", "/var/home/example-user");
        agent.MapGet("/station-users", () => new[] { stationAccount });
        agent.MapGet("/update-all",()=>new UpdateAllStatus(false,null));
        agent.MapGet("/displays",()=>new DisplayPowerStatus([
            new("display-console","card0-HDMI-A-1","0000:01:00.0","Example TV",null,"native",true,null),
            new("display-station","card1-HDMI-A-1","0000:02:00.0","Desk TV","w1","external",true,null),
            new("display-monitor","card2-DP-1","0000:03:00.0","Office monitor",null,null,false,"No CEC adapter assigned. HDMI alone does not guarantee CEC support.")
        ],[new("native","Native CEC","/dev/cec0",true,0,41),new("external","USB CEC","/dev/cec1",true,null,null)]));
        var stationRecipe=new Recipe("gaming-workstation","Desktop","host:plasma",[],0,"","Display",1,0,"",Kind:"Workstation",Engine:"Plasma");
        Directory.CreateDirectory(root+"/catalog");File.WriteAllText(root+"/catalog/desktop.json",System.Text.Json.JsonSerializer.Serialize(stationRecipe));
        var moonlightRecipe=stationRecipe with{Id=MoonlightSettings.RecipeId,Name="Moonlight client",Image="host:moonlight",Kind="Moonlight",Engine="Moonlight"};
        File.WriteAllText(root+"/catalog/moonlight.json",System.Text.Json.JsonSerializer.Serialize(moonlightRecipe));
        var steamLinkRecipe=new RecipeCatalog(Path.GetFullPath("catalog/steam-link")).Recipes.Single();
        File.WriteAllText(root+"/catalog/steam-link.json",System.Text.Json.JsonSerializer.Serialize(steamLinkRecipe));
        File.WriteAllText(root+"/catalog/t3-code.json",System.Text.Json.JsonSerializer.Serialize(T3CodeTests.Recipe()));
        File.WriteAllText(root+"/catalog/unsloth.json",System.Text.Json.JsonSerializer.Serialize(UnslothWorkload.Recipe));
        using var store=new ProfileStore(root+"/state");var observer=new Observer();var manager=new ProfileManager(store,observer,new Gateway());
        store.Save(new Profile("1","AI and gaming",1,[new("w1","Gaming",stationRecipe,[gpu.Pci],"desktop")]));store.Save(new Profile("2","Speech services",1,[]));
        if(documentation)
        {
            observer.Snapshot=new RuntimeObservation("example",[gpu with {ShortId="GPU 1",Cards=["/dev/dri/card0"]}],[]);
            store.Save(new Profile("1","Gaming desk",2,[new("w1","Gaming",stationRecipe,[gpu.Pci],"desktop")]));
            var model = RecipeGpuSelection.Apply(RecipeGpuSelectionTests.Llama() with {Name="Local assistant"}, "NVIDIA", 1);
            store.Save(new Profile("2","Model server",2,[new("doc-model","Local assistant",model,[gpu.Pci],"assistant")]));
        }
        try
        {
            if(documentation)Environment.SetEnvironmentVariable("XUR_STATE",root);
            await agent.StartAsync();
            var services = new ServiceCollection();
            services.AddLogging();
            var context = new DefaultHttpContext();
            context.Request.Scheme = "https";
            context.Request.Host = new HostString("stations.test");
            services.AddSingleton<IHttpContextAccessor>(new HttpContextAccessor {HttpContext = context});
            services.AddSingleton(documentation
                ? new Appliance((_, _, _) => Task.FromResult(new ProcessResult(1, "")), () => [])
                : new Appliance());
            using var linkCert=LocalTls.Load(root,links:true);
            var registry=new LinkRegistry(root,"Living room",new FixtureDirectory(linkCert),localAddresses:()=>["192.168.5.11","100.95.4.12"]);
            services.AddSingleton(registry);
            services.AddSingleton(manager);services.AddSingleton(new ProfileAccessSettings(root+"/profile-access.json"));services.AddSingleton(new RecipeCatalog(root+"/catalog"));services.AddSingleton(new Bootstrap(directory:root));var navigation=new Navigation();services.AddSingleton<NavigationManager>(navigation);
            await using var provider=services.BuildServiceProvider();await using var renderer=new HtmlRenderer(provider,provider.GetRequiredService<ILoggerFactory>());
            var desk = new Workload("gaming","Gaming workstation",stationRecipe,[gpu.Pci],"desktop");
            var assistant = new Workload("assistant","Assistant",stationRecipe with { Kind="Model" },[],"assistant");
            var loaded = new Profile("1","Gaming desk",1,[desk,assistant]);
            var target = new Profile("2","Studio desk",1,[desk with {Id="studio",Name="Studio workstation"},assistant]);
            var reviewState = new ProfileState([loaded,target],loaded,new("fixture",[gpu],[]),null);
            foreach (var unload in new[]{false,true})
            {
                TransitionStep[] steps = unload ? [new("Stop","assistant","Stop Assistant"),new("Stop","gaming","Stop Gaming workstation")]
                    : [new("Keep","assistant","Keep Assistant running"),new("Stop","gaming","Stop Gaming workstation"),new("Start","studio","Start Studio workstation")];
                var plan = new ProfilePlan(unload?"plan-unload":"plan-2","fixture-digest","","",unload?loaded with {Workloads=[]}:target,steps,DateTimeOffset.UtcNow.AddMinutes(10),unload);
                var parameters = ParameterView.FromDictionary(new Dictionary<string,object?>{{"Plan",plan},{"State",reviewState}});
                var fragment = await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<Xur.Control.Components.ProfileChanges>(parameters)).ToHtmlString());
                await File.WriteAllTextAsync(Path.Combine(output,unload?"review-unload.html":"review-load.html"),fragment);
            }
            if(documentation)
            {
                foreach(var (page,type) in new[]{("login",typeof(Xur.Control.Components.Pages.Login)),("setup-account",typeof(Xur.Control.Components.Pages.SetupAccount))})
                {
                    RenderFragment body=b=>{b.OpenComponent(0,type);b.CloseComponent();};
                    var html=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<Xur.Control.Components.Layout.LoginLayout>(ParameterView.FromDictionary(new Dictionary<string,object?>{{"Body",body}}))).ToHtmlString());
                    await File.WriteAllTextAsync(Path.Combine(output,page+".html"),"<!doctype html><html lang=\"en\"><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><link rel=stylesheet href='/setup.css'></head><body>"+html+"</body></html>");
                }
            }
            string[] pages = documentation
                ? ["home", "model-lab", "settings", "t3-code", "network-shares", "profile-edit"]
                : ["unsloth","t3-code","t3-install","home","displays","workstations","endpoints","monitoring","http-performance","files","models","model-lab","api-keys","settings","settings-ssh-enabled","diagnostics","network-settings","storage","network-shares","profile-edit","profile-switch","profiles","profile-view"];
            if(!documentation)pages=[..pages,"storage-unavailable","network-shares-unavailable","storage-remote","home-unsloth","links-setup","links-connect","links","links-edit","links-many"];
            foreach(var fixture in pages)
            {
                storageUnavailable=fixture is "storage-unavailable" or "network-shares-unavailable";
                modelsOnShare=fixture=="storage-remote";
                var page=fixture switch{"storage-unavailable" or "storage-remote"=>"storage","network-shares-unavailable"=>"network-shares","home-unsloth"=>"home","links-setup" or "links-connect" or "links-edit" or "links-many"=>"links",_=>fixture};
                if(page=="t3-install")File.Move(root+"/catalog/t3-code.json",root+"/t3-code.json");
                diagnosticSsh=page=="settings-ssh-enabled"?new(true,2):new();
                navigation.Page=page switch {"links"=>"links","storage" or "files" or "models" or "model-lab"=>page,"network-shares"=>"storage/network",_=>""};
                var priorSnapshot=observer.Snapshot;
                if(fixture=="home-unsloth")
                {
                    var trainer=new Workload("training","Fine-tuning",UnslothWorkload.Recipe,[gpu.Pci],"studio");
                    var training=new Profile("studio-demo","Model training",1,[trainer]);
                    store.Save(training);
                    store.Put("active","current",training);
                    observer.Snapshot=new("studio",[gpu],[new(trainer.Id,trainer.Fingerprint,"instance",1,"boot","","running",trainer.Gpus)]);
                }
                if(page=="storage")
                {
                    var recipe=RecipeGpuSelectionTests.Llama() with {Model=null,Files=null,Hub=new("Qwen/Qwen4-32B","main","fixture")};
                    store.Save(new Profile("storage-demo","Local assistant",1,[new("chat","Chat",recipe,[],"chat")]));
                    store.Save(new Profile("studio-demo","Fine-tuning",1,[new("training","Studio",UnslothWorkload.Recipe,[gpu.Pci],"studio")]));
                }
                if(fixture is "links" or "links-many")
                {
                    ServerLink[] entries=[
                        new(new string('b',32),new string('1',32),new("Studio","192.168.5.12",new string('B',64)),new(),DateTimeOffset.UtcNow),
                        new(new string('c',32),new string('2',32),new("Office","192.168.5.13",new string('C',64)),new(true,0),DateTimeOffset.UtcNow),
                        new(new string('d',32),new string('3',32),new("Workshop","192.168.5.14",new string('D',64)),new(),DateTimeOffset.UtcNow)];
                    if(fixture=="links-many")
                    {
                        var now=DateTimeOffset.UtcNow;
                        entries=[..entries,..Enumerable.Range(4,4).Select(i=>new ServerLink(i.ToString("x32"),(i+10).ToString("x32"),
                            new(i==4?new string('W',80):$"Server {i}",$"192.168.5.{i+11}",i.ToString("X64")),
                            new(),i==5?now.AddMonths(-4):now))];
                    }
                    File.WriteAllText(Path.Combine(root,"links.json"),System.Text.Json.JsonSerializer.Serialize(entries));
                }
                if(page=="profile-edit")observer.Snapshot=observer.Snapshot with{Gpus=[gpu with{ShortId="GPU 1",Cards=["/dev/dri/card0"]}]};
                RenderFragment body=b=>{b.OpenComponent(0,fixture=="links-connect"?typeof(LinkAccept):fixture=="links-edit"?typeof(LinkEdit):page=="links"?typeof(Xur.Control.Components.Pages.Links):page=="profiles"?typeof(Xur.Control.Components.Pages.Profiles):page=="profile-view"?typeof(FixtureProfileView):page=="unsloth"?typeof(Xur.Control.Components.Pages.Unsloth):page is "t3-code" or "t3-install"?typeof(Xur.Control.Components.Pages.T3Code):page=="displays"?typeof(Xur.Control.Components.Pages.Displays):page=="profile-switch"?typeof(Xur.Control.Components.Pages.ProfileSwitch):page=="workstations"?typeof(Xur.Control.Components.Pages.Workstations):page=="endpoints"?typeof(Xur.Control.Components.Pages.Endpoints):page=="profile-edit"?typeof(ProfileEditor):page=="network-settings"?typeof(Xur.Control.Components.Pages.NetworkSettingsPage):page is "settings" or "settings-ssh-enabled"?typeof(Xur.Control.Components.Pages.Network):page=="diagnostics"?typeof(Xur.Control.Components.Pages.Diagnostics):page=="network-shares"?typeof(Xur.Control.Components.Pages.NetworkSharesPage):page=="storage"?typeof(Xur.Control.Components.Pages.StorageUsagePage):page=="api-keys"?typeof(Xur.Control.Components.Pages.ApiKeysPage):page=="models"?typeof(Xur.Control.Components.Pages.Models):page=="model-lab"?typeof(Xur.Control.Components.Pages.ModelLab):page=="home"?typeof(Xur.Control.Components.Pages.Home):page=="files"?typeof(Xur.Control.Components.Pages.Files):page=="http-performance"?typeof(Xur.Control.Components.Pages.HttpPerformance):typeof(Xur.Control.Components.Pages.Monitoring));b.CloseComponent();};
                var html=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<Xur.Control.Components.Layout.MainLayout>(ParameterView.FromDictionary(new Dictionary<string,object?>{{"Body",body}}))).ToHtmlString());
                // Static rendering has no HTTP request from which to generate antiforgery tokens.
                // Supply a fixture token for browser tests; production renders AntiforgeryToken normally.
                if(page=="http-performance")html="<link rel=stylesheet href='/http-performance.css'>"+html;
                if(page=="profile-edit") html=html.Replace("<div id=\"workload-rows\"", "<input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"fixture-only\"><div id=\"workload-rows\"");
                if(page=="unsloth")html=html.Replace("id=\"unsloth-page\">","id=\"unsloth-page\"><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"fixture-only\">");
                if(page is "t3-code" or "t3-install")html=html.Replace("<div id=\"t3-code-page\">","<div id=\"t3-code-page\"><input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"fixture-only\">");
                if(page is "links" or "network-settings" or "models" or "network-shares" or "storage")html=System.Text.RegularExpressions.Regex.Replace(html,"(<form\\b[^>]*>)","$1<input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"fixture-only\">");
                await File.WriteAllTextAsync(Path.Combine(output,fixture+".html"),"<!doctype html><html><head><meta charset=utf-8>"+(page=="links"?"<base href=/>":"")+"<meta name=viewport content='width=device-width,initial-scale=1'><meta name=xur-csrf content=fixture-only><script src='/app-fetch.js'></script><link rel=stylesheet href='/setup.css'><link rel=stylesheet href='/workstations.css'><link rel=stylesheet href='/storage.css'>"+(page is "links" or "models" or "network-shares" or "files"?"<link rel=stylesheet href='/"+page+".css'>":"")+"<link rel=stylesheet href='/profile-editor.css'><link rel=stylesheet href='/profile-switcher.css'><link rel=stylesheet href='/t3-code.css'></head><body>"+html+"</body></html>");
                if(page=="storage")
                {
                    store.Remove("profile","storage-demo");store.Remove("profile","studio-demo");
                }
                if(fixture=="home-unsloth")
                {
                    store.Remove("active","current");
                    store.Remove("profile","studio-demo");
                }
                if(page=="t3-install")File.Move(root+"/t3-code.json",root+"/catalog/t3-code.json");
                observer.Snapshot=priorSnapshot;
            }
            observer.Snapshot=observer.Snapshot with{Gpus=[gpu with{ShortId="GPU 1",Cards=["/dev/dri/card0"]}]};
            foreach(var (fixture,type) in new[]{("empty",typeof(EmptyProfileEditor)),("primary",typeof(ProfileEditor)),("ngram",typeof(ProfileEditor)),("moonlight-new",typeof(LinkedProfileEditor)),("moonlight",typeof(ProfileEditor)),("steam-link",typeof(ProfileEditor)),("qengine",typeof(ProfileEditor)),("h3",typeof(ProfileEditor))})
            {
                if(documentation && fixture=="moonlight-new")continue;
                if(fixture is "moonlight" or "steam-link")
                {
                    if(documentation)continue;
                    var client=fixture=="steam-link"
                        ? new Workload("seat","TV",steamLinkRecipe,[gpu.Pci],"client",Devices:new(true)){SteamLinkAutoConnect=true}
                        : new Workload("seat","TV",moonlightRecipe,[gpu.Pci],"client",Devices:new(true),Moonlight:new(NodeId:new string('b',32),StationId:"4"));
                    store.Save(new Profile("1","Living room",4,[client]));
                    var saved=observer.Snapshot;
                    observer.Snapshot=saved with {Gpus=[saved.Gpus[0] with{Displays=["HDMI-A-1"]}],Instances=[new(client.Id,client.Fingerprint,"test",1,"boot","","running",client.Gpus)]};
                    var card=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<Xur.Control.Components.Pages.Workstations>()).ToHtmlString());
                    await File.WriteAllTextAsync(Path.Combine(output,"workstations-"+fixture+".html"),"<!doctype html><html><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><link rel=stylesheet href='/setup.css'><link rel=stylesheet href='/workstations.css'></head><body><main>"+card+"</main></body></html>");
                    var details=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<FixtureProfileView>()).ToHtmlString());
                    await File.WriteAllTextAsync(Path.Combine(output,"profile-view-"+fixture+".html"),"<!doctype html><html><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><link rel=stylesheet href='/setup.css'></head><body><main>"+details+"</main></body></html>");
                    observer.Snapshot=observer.Snapshot with{Instances=[]};
                }
                if(fixture=="h3")
                {
                    if(documentation)continue;
                    var cards=Enumerable.Range(1,4).Select(n=>gpu with{Pci=$"0000:0{n}:00.0",RuntimeId=$"GPU-{n}",MemoryMiB=24564}).ToArray();
                    observer.Snapshot=new("fixture",cards,[]);
                    var hub=new HubModel(ModelLaunchSettings.MiniMaxH3,new string('c',40),"fixture");
                    var recipe=new Xur.Agent.MiniMaxH3("fl2va","FL2VA/",new(),134L<<30,false).CreateRecipe(hub,"NVIDIA",cards);
                    File.WriteAllText(root+"/catalog/h3.json",System.Text.Json.JsonSerializer.Serialize(recipe));
                    var video=new Workload("h3","Video",recipe,[cards[2].Pci,cards[0].Pci,cards[3].Pci,cards[1].Pci],"video");
                    store.Save(new Profile("1","Video",1,[video]));
                    observer.Snapshot=observer.Snapshot with{Instances=[new(video.Id,video.Fingerprint,"h3-active",1,"boot","http://127.0.0.1:8000","running",video.Gpus)]};
                    RenderFragment running=b=>{b.OpenComponent<Xur.Control.Components.Pages.Profiles>(0);b.CloseComponent();};
                    var previousPage=navigation.Page;
                    navigation.Page="profiles";
                    var profiles=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<Xur.Control.Components.Layout.MainLayout>(
                        ParameterView.FromDictionary(new Dictionary<string,object?>{{"Body",running}}))).ToHtmlString());
                    navigation.Page=previousPage;
                    await File.WriteAllTextAsync(Path.Combine(output,"profiles-h3.html"),"<!doctype html><html><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><link rel=stylesheet href='/setup.css'><link rel=stylesheet href='/profile-switcher.css'></head><body>"+profiles+"</body></html>");
                    observer.Snapshot=observer.Snapshot with{Instances=[]};
                }
                if(fixture=="qengine")
                {
                    if(documentation)continue;
                    var cards=RecipeGpuSelectionTests.Hardware();observer.Snapshot=new("fixture",cards,[]);
                    var hub=new HubModel("RedHatAI/Qwen3.8-27B-INT4",new string('b',40),"fixture");
                    var recipe=new Recipe("qe-saved","Saved QEngine",EngineImages.For("QEngine","NVIDIA"),["--served-name","model"],
                        8080,"/health","NVIDIA",2,QEngineModel.For(hub).MemoryMiB(2),"Fixture model",Engine:"QEngine",Hub:hub);
                    File.WriteAllText(root+"/catalog/qengine.json",System.Text.Json.JsonSerializer.Serialize(recipe));
                    store.Save(new Profile("1","QEngine inference",2,[new("qe","Saved QEngine",recipe,[cards[1].Pci,cards[0].Pci],"qe",ContextTokens:32768)]));
                }
                if(fixture=="ngram")
                {
                    if(documentation)continue;
                    var hub=new HubModel("example/ngram",new string('c',40),"fixture");
                    var recipe=new Recipe("ngram-fixture","N-gram fixture","@engine/vllm",["serve",hub.Repository,"--engram-config",ModelLaunchSettings.NgramDiskConfig],
                        8080,"/health","NVIDIA",1,1024,"Fixture model",Engine:"vLLM",Hub:hub);
                    File.WriteAllText(root+"/catalog/ngram.json",System.Text.Json.JsonSerializer.Serialize(recipe));
                    var legacy=recipe with{Id="legacy-ngram",Name="Legacy n-gram fixture",Command=["serve",hub.Repository]};
                    File.WriteAllText(root+"/catalog/legacy-ngram.json",System.Text.Json.JsonSerializer.Serialize(legacy));
                    var speech=hub with{Repository="CohereLabs/cohere-transcribe-2.0-vllm"};
                    var transcribe=recipe with{Id="legacy-transcribe",Name="Saved transcription",Hub=speech,Command=["serve",speech.Repository,"--max-model-len","4096"]};
                    File.WriteAllText(root+"/catalog/legacy-transcribe.json",System.Text.Json.JsonSerializer.Serialize(transcribe));
                    store.Save(new Profile("1","N-gram inference",1,[new("ngram","N-gram fixture",recipe,[gpu.Pci],"ngram")]));
                }
                if(fixture=="primary")store.Save(store.Get<Profile>("profile","1")! with{Workloads=[new("w1","Gaming",stationRecipe,[gpu.Pci],"desktop",Devices:new(true,["usb:"+new string('b',64),"usb:"+new string('d',64)],["controller:"+new string('a',64),"controller:"+new string('d',64)]))]});
                var html=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync(type,ParameterView.Empty)).ToHtmlString());
                html=html.Replace("<div id=\"workload-rows\"", "<input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"fixture-only\"><div id=\"workload-rows\"");
                await File.WriteAllTextAsync(Path.Combine(output,"profile-edit-"+fixture+".html"),"<!doctype html><html><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><script src='/app-fetch.js'></script><link rel=stylesheet href='/setup.css'><link rel=stylesheet href='/profile-editor.css'></head><body><main>"+html+"</main></body></html>");
            }
            if(!documentation)
            {
                var llama=RecipeGpuSelectionTests.Llama();
                File.WriteAllText(root+"/catalog/llama.json",System.Text.Json.JsonSerializer.Serialize(llama));
                var hardware=RecipeGpuSelectionTests.Hardware();observer.Snapshot=new("fixture",hardware,[]);
                store.Save(new Profile("1","Training and inference",3,[
                    new("training","Unsloth Studio",RecipeGpuSelection.Apply(UnslothWorkload.Recipe,"NVIDIA",2),[hardware[1].Pci,hardware[0].Pci],"training"),
                    new("inference","GGUF fixture",RecipeGpuSelection.Apply(llama,"NVIDIA",2),[hardware[3].Pci,hardware[2].Pci],"inference")]));
                var html=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<ProfileEditor>()).ToHtmlString());
                html=html.Replace("<div id=\"workload-rows\"", "<input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"fixture-only\"><div id=\"workload-rows\"");
                await File.WriteAllTextAsync(Path.Combine(output,"profile-edit-gpus.html"),"<!doctype html><html><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><script src='/app-fetch.js'></script><link rel=stylesheet href='/setup.css'><link rel=stylesheet href='/profile-editor.css'></head><body><main>"+html+"</main></body></html>");
            }
            var availableWifi=wifi!;
            foreach(var (name,status,pending) in new (string,WifiStatus?,bool)[]{("off",availableWifi with{Enabled=false},false),("blocked",availableWifi with{HardwareEnabled=false},false),("missing",availableWifi with{Adapters=[]},false),("unavailable",availableWifi with{Adapters=[availableWifi.Adapters[0] with{State="20 (unavailable)",Reason="42 (The supplicant is not available)"}]},false),("error",null,false),("pending",availableWifi,true)})
            {
                wifi=status;
                var html=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<Xur.Control.Components.WifiSettings>(ParameterView.FromDictionary(new Dictionary<string,object?>{{"ChangePending",pending}}))).ToHtmlString());
                html=System.Text.RegularExpressions.Regex.Replace(html,"(<form\\b[^>]*>)","$1<input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"fixture-only\">");
                await File.WriteAllTextAsync(Path.Combine(output,"wifi-"+name+".html"),"<!doctype html><html><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><link rel=stylesheet href='/setup.css'></head><body><main>"+html+"</main></body></html>");
            }
            wifi=availableWifi;
            store.Remove("station","seat");
            // Exercise the actual workstation renderer with running, shared, stopped and unassigned desktops.
            var gaming=new Workload("w1","Gaming workstation",stationRecipe,[gpu.Pci],"desktop",new(stationAccount.Username,stationAccount.Uid,false));
            var studio=new Workload("w2","Studio desktop",stationRecipe,[gpu.Pci],"desktop",new(stationAccount.Username,stationAccount.Uid,false));
            var guest=new Workload("w3","Guest desktop",stationRecipe,[gpu.Pci],"desktop",new("",0,true));
            store.Put("station","w1",new StationDefinition(gaming.Id,gaming.Name,gaming.User));
            store.Save(new Profile("1","AI and gaming",2,[gaming]));
            store.Save(new Profile("3","Gaming only",1,[gaming]));
            store.Save(new Profile("4","Studio",1,[studio]));
            store.Save(new Profile("5","Guest",1,[guest]));
            store.Save(new Profile("6","Studio and models",1,[studio]));
            store.Put("station","w4",new StationDefinition("w4","Spare desktop",new("",0,true)));
            observer.Snapshot=new RuntimeObservation("generation",[gpu with {ShortId="GPU 3"}],[new RuntimeInstance(gaming.Id,gaming.Fingerprint,"instance",1,"boot","", "running",gaming.Gpus)]);
            streams=[new("w1","Ready",true)];
            var workstations=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<Xur.Control.Components.Pages.Workstations>()).ToHtmlString());
            await File.WriteAllTextAsync(Path.Combine(output,"workstations-populated.html"),"<!doctype html><html><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><link rel=stylesheet href='/setup.css'><link rel=stylesheet href='/workstations.css'></head><body><main>"+workstations+"</main></body></html>");
            if(!documentation)
            {
                await File.WriteAllTextAsync(Path.Combine(output,"moonlight-web.html"), DesktopViewer.Page("fixture-only", true));
                foreach (var (style, component) in new[] {
                    ("t3os", typeof(Xur.Control.Components.Pages.T3Os)),
                    ("t3os-screens", typeof(Xur.Control.Components.Pages.T3OsScreens)) })
                {
                    navigation.Page = style.Replace('-', '/');
                    RenderFragment screen = b => { b.OpenComponent(0, component); b.CloseComponent(); };
                    var html = await renderer.Dispatcher.InvokeAsync(async () => (await renderer.RenderComponentAsync<Xur.Control.Components.Layout.MainLayout>(
                        ParameterView.FromDictionary(new Dictionary<string,object?> { { "Body", screen } }))).ToHtmlString());
                    html = System.Text.RegularExpressions.Regex.Replace(html, "(<div id=\"" + style + "\"[^>]*>)",
                        "$1<input type=hidden name=__RequestVerificationToken value=fixture-only>");
                    await File.WriteAllTextAsync(Path.Combine(output, style + ".html"),
                        "<!doctype html><html lang=en><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'>" +
                        "<link rel=stylesheet href='/setup.css'><link rel=stylesheet href='/profile-switcher.css'>" +
                        "<link rel=stylesheet href='/" + style + ".css'></head><body>" + html + "</body></html>");
                }
                var tv=new SeatDefinition("tv","Living room",3,gpu.Pci,["usb:"+new string('a',64)],["controller:"+new string('a',64)]);
                var office=new SeatDefinition("desk","Office",1,"0000:02:00.0",["usb:"+new string('b',64)],[]);
                observer.Snapshot=new("fixture",[
                    gpu with{ShortId="GPU 1",Cards=["/dev/dri/card0"],Displays=["card0-HDMI-A-1"]},
                    gpu with{ShortId="GPU 2",Pci=office.Gpu,Name="Radeon Graphics",Cards=["/dev/dri/card1"],Displays=["card1-DP-1"]}
                ],[]);
                async Task RenderSeat(string name,Type page)
                {
                    navigation.Page=name.StartsWith("profile-")?"profiles/edit":name=="workstation-seats"?"workstations":"seats";
                    RenderFragment body=b=>{b.OpenComponent(0,page);b.CloseComponent();};
                    var html=await renderer.Dispatcher.InvokeAsync(async()=> (await renderer.RenderComponentAsync<Xur.Control.Components.Layout.MainLayout>(
                        ParameterView.FromDictionary(new Dictionary<string,object?>{{"Body",body}}))).ToHtmlString());
                    html=System.Text.RegularExpressions.Regex.Replace(html,"(<form\\b[^>]*>)","$1<input type=\"hidden\" name=\"__RequestVerificationToken\" value=\"fixture-only\">");
                    var styles=name.StartsWith("profile-")?"profile-editor":navigation.Page;
                    await File.WriteAllTextAsync(Path.Combine(output,name+".html"),"<!doctype html><html lang=en><head><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><title>Seats · Xur</title><link rel=stylesheet href='/setup.css'><link rel=stylesheet href='/profile-switcher.css'><link rel=stylesheet href='/"+styles+".css'></head><body>"+html+"</body></html>");
                }
                await RenderSeat("seats-new",typeof(Xur.Control.Components.Pages.Seats));
                store.Put("seat",tv.Id,tv);store.Put("seat",office.Id,office);
                var play=tv.Assign(new Workload("stream","Steam Link client",steamLinkRecipe,[],"tv",Devices:new(true)));
                var movie=new Profile("1","Play on TV",7,[play]);
                store.Save(movie);store.Put("active","current",movie);
                store.Save(new Profile("7","Gaming and office",1,[tv.Assign(gaming),office.Assign(guest)]));
                await RenderSeat("seats",typeof(Xur.Control.Components.Pages.Seats));
                await RenderSeat("seats-edit",typeof(SeatEditor));
                await RenderSeat("profile-seats",typeof(ProfileEditor));
                await RenderSeat("profile-seats-empty",typeof(EmptyProfileEditor));
                await RenderSeat("profile-seats-view",typeof(FixtureProfileView));
                await RenderSeat("workstation-seats",typeof(Xur.Control.Components.Pages.Workstations));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("XUR_RUN",previous);
            Environment.SetEnvironmentVariable("XUR_MODE",mode);
            if(documentation)Environment.SetEnvironmentVariable("XUR_STATE",previousState);
            await agent.StopAsync();
        }
        store.Dispose();Directory.Delete(root,true);
    }
    sealed class FixtureDirectory(System.Security.Cryptography.X509Certificates.X509Certificate2 cert):LinkTransport(cert)
    {
        public override Task<T> Send<T>(LinkPeer peer, LinkRequest request, CancellationToken stop, Action<TimeSpan>? onRoundTrip = null)
        {
            if(peer.Name=="Office")throw new HttpRequestException();
            onRoundTrip?.Invoke(TimeSpan.FromMilliseconds(peer.Name=="Studio"?2.4:6.8));
            var inventory = peer.Name=="Studio" ? new LinkInventory(true,[new("4","Gaming",48089,"Ready"),new("6","Edit suite",48189,"Starting")]) : new LinkInventory(false,[]);
            return Task.FromResult((T)(object)inventory);
        }
    }
    sealed class LinkAccept:Xur.Control.Components.Pages.Links { protected override Task OnParametersSetAsync(){Mode="connect";return base.OnParametersSetAsync();} }
    sealed class LinkEdit:Xur.Control.Components.Pages.Links { protected override Task OnParametersSetAsync(){Edit=new string('c',32);return base.OnParametersSetAsync();} }
    sealed class FixtureProfileView:Xur.Control.Components.Pages.ProfileView { protected override async Task OnParametersSetAsync(){Id="1";await base.OnParametersSetAsync();} }
    sealed class ProfileEditor:Xur.Control.Components.Pages.ProfileEdit { protected override async Task OnInitializedAsync(){Id="1";await base.OnInitializedAsync();} }
    sealed class SeatEditor:Xur.Control.Components.Pages.Seats { protected override async Task OnInitializedAsync(){Edit="tv";await base.OnInitializedAsync();} }
    sealed class EmptyProfileEditor:Xur.Control.Components.Pages.ProfileEdit { protected override async Task OnInitializedAsync(){Id="2";await base.OnInitializedAsync();} }
    sealed class LinkedProfileEditor:Xur.Control.Components.Pages.ProfileEdit { protected override async Task OnInitializedAsync(){Id="2";Node=new string('b',32);Desktop="4";await base.OnInitializedAsync();} }
    sealed class Navigation:NavigationManager
    {
        public Navigation(){Initialize("http://home.test/","http://home.test/");}
        public string Page {get=>ToBaseRelativePath(Uri);set=>Uri=BaseUri+value;}
        protected override void NavigateToCore(string uri,bool forceLoad){}
    }
    sealed class Observer:IWorkloadRuntime
    {
        public RuntimeObservation Snapshot=new("generation",[],[]);
        public Task<RuntimeObservation> Observe()=>Task.FromResult(Snapshot);
        public Task<RuntimeInstance> Start(Workload w)=>throw new NotSupportedException();
        public Task Stop(RuntimeStop r)=>throw new NotSupportedException();
    }
    sealed class Gateway:IWorkloadGateway
    {
        public Task Drain(string id)=>throw new NotSupportedException();
        public Task Publish(BackendRoute[] routes)=>throw new NotSupportedException();
    }
}
