using System.Text.Json;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static partial class StreamingClientTests
{
    static bool SteamLinkOnly(Commands commands) => NoDesktop(commands,"moonlight");

    static async Task SteamLink(string root,RecipeCatalog catalog,Workload moonlight,Action<bool,string> check)
    {
        var recipe=catalog.Recipes.Single(r=>r.Id=="steam-link-client");
        var w=new Workload("seat",recipe.Name,recipe,[Gpu.Pci],"tv",Devices:new(true));
        var auto=w with {SteamLinkAutoConnect=true};
        var account=Account(w);
        void Validate(params Workload[] items)=>ProfilePolicy.Validate(new("room","TV",1,items),new("now",[Gpu,Runtime.Other],[]));
        bool Reject(params Workload[] items)
        {
            try{Validate(items);return false;}catch(InvalidOperationException){return true;}
        }
        var second=moonlight with{Id="second",Route="desk",Gpus=[Runtime.Other.Pci],Devices=new(false)};
        Validate(auto,second);
        check(recipe.UsesSeat && recipe.IsStreamingClient && Reject(w with{User=new("user",1002)}) &&
            Reject(w with{Moonlight=External}) && Reject(moonlight with{SteamLinkAutoConnect=true}) &&
            Reject(w with{Recipe=recipe with{Command=["custom"]}}) && Reject(w with{Recipe=recipe with{Image="host:plasma"}}) &&
            Reject(w with{Recipe=recipe with{Port=8900}}) && Reject(w with{Recipe=recipe with{Engine="Moonlight"}}) &&
            Reject(w,second with{Gpus=w.Gpus}) && Reject(w,second with{Devices=new(true)}),
            "Steam Link requires its own recipe and private account, with exclusive primary and GPU assignments");
        check(account.Username.StartsWith("xursteam") && account.Username!=Account(moonlight).Username &&
            account.Username==Account(auto).Username && auto.Fingerprint!=w.Fingerprint &&
            JsonSerializer.Deserialize<Workload>(JsonSerializer.Serialize(auto))?.Fingerprint==auto.Fingerprint &&
            !JsonSerializer.Serialize(moonlight).Contains("SteamLink"),
            "Steam Link keeps its own pairing identity across startup setting changes");
        var marker=WorkloadRuntime.SeatMarker(auto,"boot","invocation");
        check(!WorkloadRuntime.ShouldRestore(auto,marker,"boot") && WorkloadRuntime.ShouldRestore(auto,marker,"next") &&
            WorkloadRuntime.ClosedClient(auto,marker,"boot") is {State:"exited",InstanceId:"invocation"},
            "A closed Steam Link client stays closed until reload or reboot");
        await ProfileFlow(root,catalog,recipe,check);
        using(var store=new ProfileStore(root+"/steam-profiles"))
        {
            var manager=new ProfileManager(store,new Runtime(),new Gateway(),catalog);
            var empty=await manager.Create();
            var saved=await manager.SaveSelection(empty.Id,empty.Revision,[new(null,recipe.Id,[Gpu.Pci],Devices:new(true))]);
            var first=saved.Workloads.Single();
            var edited=await manager.SaveSelection(saved.Id,saved.Revision,[new(first.Id,recipe.Id,[Gpu.Pci],Devices:new(true),SteamLinkAutoConnect:true)]);
            check(first.Id==edited.Workloads.Single().Id && first.Fingerprint==w.Fingerprint && edited.Workloads.Single().Fingerprint==auto.Fingerprint &&
                (await manager.Stations()).Length==0 && WorkstationView.Build(await manager.State(),[]).Length==0,
                "Enabling reconnect preserves the Steam Link account and never creates a hosted workstation");
        }

        var fake=new Commands();
        var runtime=new StreamingClientRuntime(fake.Run);
        await runtime.Launch(w,Gpu,account);
        var prepare=fake.Calls.Single(args=>args.Contains(SteamLinkPackage.Prepare));
        var launch=fake.Calls.Single(args=>args.Contains("/usr/bin/flatpak"));
        static bool ClearsCapabilities(string[] args) =>
            args.SkipWhile(a => a.StartsWith("--", StringComparison.Ordinal)).Take(5).SequenceEqual(
                ["/usr/bin/setpriv", "--ambient-caps=-all", "--inh-caps=-all", "--", "/usr/bin/flatpak"]);
        check(ClearsCapabilities(launch), "Steam Link clears capabilities granted by the seat login before running Flatpak");
        check(prepare.Contains("--wait") && !prepare.Contains("--property=PAMName=login") &&
            prepare[^2]==account.Home+SteamLinkPackage.Directory && prepare[^1]=="""{"device":"/dev/dri/card1"}""" &&
            fake.Calls.Where(a=>a.Contains("--collect")).All(a=>a.Contains("--property=User="+account.Username) && a.Contains("--property=Slice=user-1005.slice")) &&
            launch.Contains("--unit=xur-steam-link-client-seat.service") && Direct(launch,w) &&
            launch.Contains("--filesystem=/run/udev/data:ro") && launch.Contains("--nosocket=wayland") && launch.Contains("--nosocket=x11") &&
            launch.Contains("--user") && launch[^2]=="com.valvesoftware.SteamLink//stable" && launch[^1]=="--fullscreen" && SteamLinkOnly(fake),
            "The Steam Link picker opens fullscreen on the assigned DRM card in the restricted account");
        await runtime.Logs(w);
        check(fake.Calls.Last().Contains("xur-steam-link-prepare-seat.service") && fake.Calls.Last().Contains(StreamingClientRuntime.Unit(w)),
            "Steam Link logs include both installation and playback");
        await Handoff(root,w,fake,check);
        fake=new Commands();
        runtime=new StreamingClientRuntime(fake.Run);
        await runtime.Launch(auto,Gpu with{Cards=["/dev/dri/card0","/dev/dri/card12"],Displays=["card12-DP-1"]},account);
        var reconnect=fake.Calls.Single(a=>a.Contains("--fullscreen"));
        check(ClearsCapabilities(reconnect) && reconnect[^1]=="--autoconnect" && Direct(reconnect,auto,12) &&
            fake.Calls.Single(a=>a.Contains(SteamLinkPackage.Prepare))[^1]=="""{"device":"/dev/dri/card12"}""" && SteamLinkOnly(fake),
            "Only an opted-in Steam Link client requests automatic connection, following DRM renumbering");
        fake.Active.Add(StreamingClientRuntime.Unit(second));
        await runtime.StopUnits(auto);
        check(fake.Active.SetEquals([StreamingClientRuntime.Unit(second)]) && await runtime.Closed(auto) && !await runtime.Closed(second),
            "Unloading a running Steam Link client leaves Moonlight on the other GPU running");
        await SteamLinkInstall(root,check);
    }

    static async Task SteamLinkInstall(string root,Action<bool,string> check)
    {
        var home=Directory.CreateDirectory(root+"/flatpak-home").FullName;
        var config=home+SteamLinkPackage.Directory;
        File.WriteAllText(home+"/flatpak","""
            #!/bin/bash
            set -eu
            echo "$*" >> "$HOME/calls"
            [[ $1 == --user ]] || exit 1
            case "$2" in
                info) test -f "$HOME/installed";;
                remote-add) test "$4" == flathub && test "$5" == https://dl.flathub.org/repo/flathub.flatpakrepo;;
                install) test ! -e "$HOME/fail" && touch "$HOME/installed";;
                *) exit 2;;
            esac
            """);
        File.SetUnixFileMode(home+"/flatpak",(UnixFileMode)448);
        Task<ProcessResult> Prepare(string card)=>Processes.Run("/usr/bin/env",["HOME="+home,"PATH="+home+":/usr/bin:/bin",
            "/bin/bash","-c",SteamLinkPackage.Prepare,"xur",config,JsonSerializer.Serialize(new{device=card})]);
        File.WriteAllText(home+"/fail","");
        check((await Prepare("/dev/dri/card1")).ExitCode!=0 && !File.Exists(config+"/eglfs.json"),
            "A failed Flathub install prevents launch and can be retried");
        File.Delete(home+"/fail");
        check((await Prepare("/dev/dri/card1")).ExitCode==0 &&
            File.ReadAllLines(home+"/calls").Last()=="--user install --noninteractive --assumeyes flathub com.valvesoftware.SteamLink//stable",
            "First launch installs the stable Steam Link Flatpak only for its workload account");
        File.WriteAllText(config+"/pairing","synthetic");
        File.Delete(home+"/calls");
        check((await Prepare("/dev/dri/card5")).ExitCode==0 && File.ReadAllLines(home+"/calls") is ["--user info com.valvesoftware.SteamLink//stable"] &&
            File.ReadAllText(config+"/pairing")=="synthetic" && File.ReadAllText(config+"/eglfs.json").Trim()=="""{"device":"/dev/dri/card5"}""",
            "Offline launches refresh the card without reinstalling or replacing Steam Link settings");
    }
}
