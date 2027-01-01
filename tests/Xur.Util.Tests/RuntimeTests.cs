using System.Text;
using System.Text.Json.Nodes;
using Xur.IO;

namespace Xur.Util.Tests;

static class RuntimeTests
{
    static JsonObject Deployment(string digest) => new() { ["image"] = new JsonObject { ["version"] = digest, ["imageDigest"] = digest, ["image"] = new JsonObject { ["image"] = OsUpdate.Channel } } };
    static JsonObject Status(bool staged = false, bool available = true, bool rollback = false)
    {
        var booted = Deployment("old");if(available)booted["cachedUpdate"] = Deployment("new")["image"]!.DeepClone();
        return new() { ["status"] = new JsonObject { ["booted"] = booted, ["staged"] = staged ? Deployment("new") : null, ["rollback"] = Deployment("previous") }, ["spec"] = new JsonObject { ["bootOrder"] = rollback ? "rollback" : "default" } };
    }
    public static async Task OsUpdates()
    {
        await LayeredDeployments();
        await BootCleanupTests.Run();
        foreach(var scenario in new[]{"switch-stages","upgrade-stages","switch-unverified","noop","signature-fails","rollback","queued","disabled","check","check-fails"})
        {
            using var fixture=new Fixture();fixture.Write("installed","");fixture.Write("upstream.json",new JsonObject{["channel"]=OsUpdate.Channel}.ToJsonString());
            var state=fixture.PathOf("updates");Directory.CreateDirectory(state);
            var commands=new List<string[]>();var staged=scenario=="queued";var rolled=false;
            var runtime=new OsRuntime();OsUpdate? updater=null;
            runtime.OnRun=(command,seconds)=>{
                var status=Status(staged,scenario!="noop",rolled);
                if(scenario=="switch-unverified" && commands.Count!=0)status["status"]!["staged"]=new JsonObject();
                return Task.FromResult(Encoding.UTF8.GetBytes(status.ToJsonString()));
            };
            runtime.Logged=(command,log,seconds,token)=>
            {
                commands.Add(command);
                Verify.That(updater!.PowerBlocked()==(command[1] is "switch" or "rollback" || command[1]=="upgrade"&&command.Length==2),"Only live deployment writes block power actions");
                if(scenario is "signature-fails" or "check-fails")throw new IOException("fixture failure");
                if(command[1]=="switch"&&scenario == "switch-stages")staged=true;
                if(command.SequenceEqual(new[]{"bootc","upgrade"})&&scenario!="noop")staged=true;
                if(command[1]=="rollback")rolled=true;
                return Task.CompletedTask;
            };
            updater=new(state,fixture.PathOf("upstream.json"),fixture.PathOf("installed"),runtime,new DurableFiles());
            if(scenario=="disabled")new DurableFiles().WriteJson(Path.Combine(state,"settings.json"),new JsonObject{["automatic"]=false});
            var action=scenario is "rollback"?"rollback":scenario is "queued" or "disabled"?"auto":scenario is "check" or "check-fails"?"check":"stage";
            if(scenario is "signature-fails" or "check-fails" or "switch-unverified")await Verify.Reject(()=>updater.Execute(action,user:0),"Command failure propagates and is persisted");
            else await updater.Execute(action,user:0);
            Verify.That(!updater.PowerBlocked(),"Successful and failed deployments release the power guard");
            if(scenario is "queued" or "disabled")Verify.That(commands.Count==0,"Queued deployments and disabled automatic updates do not run commands");
            if(scenario=="switch-stages")Verify.That(commands.Count==1&&commands[0].SequenceEqual(new[]{"bootc","switch","--enforce-container-sigpolicy",OsUpdate.Channel}),"Switch persists signature enforcement and skips a redundant upgrade");
            if(scenario=="upgrade-stages")Verify.That(commands.Count==2&&commands[1].SequenceEqual(new[]{"bootc","upgrade"}),"An identical switch spec still runs a same-channel upgrade");
            if(scenario=="switch-unverified")Verify.That(commands.Count==1,"Never issue an upgrade over an unknown staged deployment");
            if(scenario is "signature-fails" or "check-fails")Verify.That(JsonValues.Text(DurableFiles.ReadObject(Path.Combine(state,"operation.json"))["stage"])=="Failed","Failure state survives process exit");
            if(scenario is "switch-stages" or "upgrade-stages" or "rollback")Verify.That(JsonValues.Text(DurableFiles.ReadObject(Path.Combine(state,"operation.json"))["message"])=="Reboot to finish","Queued deployments report reboot completion without requesting a reboot");
            using(var operation=FileLease.TryAcquire(Path.Combine(state,"lock")))
            {
                runtime.OnRun=(_,_)=>throw new Exception("Busy status must not query bootc");
                if(File.Exists(Path.Combine(state,"deployment.json")))Verify.That(JsonValues.Boolean((await updater.Observe())["busy"]),"Busy progress uses its cached deployment rather than waiting for bootc");
                await Verify.Reject(()=>updater.Execute("stage",user:0),"Concurrent operations are rejected");
            }
            fixture.Write("updates/operation.json","{broken");
            Verify.That(!JsonValues.Boolean((await updater.Execute("power-status",user:0))!["blocked"]),"Power recovery ignores broken state and does not contact bootc");
        }
        await Verify.Reject(()=>Task.Run(()=>OsUpdate.VerifyStage(new(){["current"]=new JsonObject{["digest"]="old"},["available"]=new JsonObject{["digest"]="new"}})),"No-op staging cannot report a new deployment");
        await Verify.Reject(()=>Task.Run(()=>OsUpdate.VerifyStage(new(){["pending"]=new JsonObject{["image"]="wrong"}})),"Unexpected staged images are rejected");
        await Verify.Reject(()=>Task.Run(()=>OsUpdate.VerifyStage(new(){["pending"]=new JsonObject{["image"]=OsUpdate.Channel,["downloadOnly"]=true}})),"A download alone does not complete staging");
        var malformed=Status();malformed["status"]!["booted"]!["image"]!["imageDigest"]=null;
        await Verify.Reject(()=>Task.Run(()=>OsUpdate.Snapshot(malformed)),"Incomplete bootc deployment metadata is rejected");
        using(var fixture=new Fixture())
        {
            var updater=new OsUpdate(fixture.Root,fixture.PathOf("missing"),fixture.PathOf("installed"),new FakeRuntime(),new DurableFiles());
            Verify.That(!JsonValues.Boolean((await updater.Execute("power-status",user:0))!["blocked"]),"Power guard works before installation with no configuration");
            await Verify.Reject(()=>updater.Execute("stage",user:0),"Installed marker is required before updates");
            await Verify.Reject(()=>updater.Execute("power-status",user:1000),"Non-root update access is rejected");
            using var first=FileLease.TryAcquire(fixture.PathOf("power.lock"));
            Verify.That(FileLease.Busy(fixture.PathOf("power.lock")),"A real held flock is observed as busy");
            using var cancel=new CancellationTokenSource(30);
            await Verify.Reject(()=>FileLease.Acquire(fixture.PathOf("power.lock"),cancel.Token),"Waiting for a deployment guard is cancellable");
            File.CreateSymbolicLink(fixture.PathOf("unsafe"),fixture.PathOf("power.lock"));
            await Verify.Reject(()=>Task.Run(()=>FileLease.TryAcquire(fixture.PathOf("unsafe"))),"Lock aliases are rejected");
            using var log=new MemoryStream();
            var result=await CommandRunner.RunLogged("/bin/sh",["-c","printf stdout; printf stderr >&2"],log,5);
            var text=Encoding.UTF8.GetString(log.ToArray());Verify.That(result==0&&text.Contains("stdout")&&text.Contains("stderr"),"Long-running command logs stream both pipes into one sink");
            using var brokenLog=new BrokenLog();var timer=System.Diagnostics.Stopwatch.StartNew();
            await Verify.Reject(()=>CommandRunner.RunLogged("/bin/sh",["-c","printf data; sleep 20"],brokenLog,10),"A failed log sink stops a command while stderr is still waiting");
            Verify.That(timer.Elapsed<TimeSpan.FromSeconds(5),"Log failure is reported promptly rather than waiting for the command deadline");
            using var deadline=new CancellationTokenSource(30);
            await Verify.Reject(()=>CommandRunner.RunLogged("/bin/sh",["-c","sleep 20"],log,30,deadline.Token),"Logged commands kill their process tree on cancellation");
        }
    }
    static async Task LayeredDeployments()
    {
        using var fixture = new Fixture();
        fixture.Write("installed", "");
        fixture.Write("upstream.json", new JsonObject { ["channel"] = OsUpdate.Channel }.ToJsonString());
        fixture.Write("release", "VERSION=\"44 (Kinoite)\"\nOSTREE_VERSION='44.20261012.0'\n");
        fixture.Write("updates/operation.json", """{"stage":"Complete","message":"Reboot to finish"}""");
        var runtime = new OsRuntime();
        var updater = new OsUpdate(fixture.PathOf("updates"),fixture.PathOf("upstream.json"),fixture.PathOf("installed"),
            runtime,new DurableFiles(),fixture.Root,fixture.PathOf("release"));
        const string source = "ostree-image-signed:docker://" + OsUpdate.Channel;
        static JsonObject Slot(string commit) => new()
        {
            ["image"]=null, ["incompatible"]=true,
            ["ostree"]=new JsonObject { ["stateroot"]="default", ["checksum"]=commit, ["deploySerial"]=0 }
        };
        static JsonObject Row(string commit, bool booted, bool staged) => new()
        {
            ["checksum"]=commit, ["serial"]=0, ["osname"]="default", ["booted"]=booted, ["staged"]=staged,
            ["version"]=staged ? "45.20261228" : "44.20261012.1", ["container-image-reference"]=source,
            ["container-image-reference-digest"]="sha256:"+new string(staged?'b':'a',64),
            ["requested-local-packages"]=new JsonArray("gpu-local"), ["regenerate-initramfs"]=true
        };
        var slots = new JsonObject { ["booted"]=Slot("running"), ["rollback"]=Slot("older") };
        var raw = new JsonObject { ["status"]=slots, ["spec"]=new JsonObject { ["image"]=null } };
        var running = Row("running",true,false);
        var deployments = new JsonArray(Row("older",false,false),running);
        var rpm = new JsonObject { ["deployments"]=deployments };
        var writes = new List<string>();
        var registry = new JsonObject
        {
            ["Digest"]="sha256:"+new string('a',64), ["Architecture"]="amd64", ["Os"]="linux",
            ["Labels"]=new JsonObject { ["org.opencontainers.image.version"]="45.20261228" }
        };
        runtime.OnRun=(command,_)=>Task.FromResult(Encoding.UTF8.GetBytes((command[0] switch
        {
            "bootc" => raw, "rpm-ostree" => rpm,
            "skopeo" when command.SequenceEqual(new[]{"skopeo","inspect","--no-tags","docker://"+OsUpdate.Channel}) => registry,
            _ => throw new Exception("Unexpected status command")
        }).ToJsonString()));
        runtime.Logged=(command,_,_,_)=>{writes.Add(string.Join(' ',command));return Task.CompletedTask;};
        var status=await updater.Observe();
        Verify.That(JsonValues.Boolean(status["layered"]) && JsonValues.Text(status["current"]?["version"])=="44.20261012.1" &&
            status["previous"]!=null && status["pending"]==null && JsonValues.Text(status["operation"]?["message"])!="Reboot to finish",
            "The running and pinned layered deployments can share a digest, and old receipts never request a reboot");
        foreach(var (field,bad) in new (string,JsonNode)[]{("serial",1),("osname","other"),("checksum","wrong"),("booted",false),
            ("container-image-reference",source.Replace("signed","unverified")),("container-image-reference",source+"-other"),
            ("container-image-reference-digest","")})
        {
            var original=running[field];running[field]=bad;
            var blocked=await updater.Observe();
            Verify.That(blocked["current"]==null && blocked["problem"]!=null && JsonValues.Text(blocked["releaseVersion"])=="44.20261012.0",
                "Unmatched "+field+" permits only the display version");
            await Verify.Reject(()=>updater.Execute("stage",user:0),"Unverified "+field+" blocks writes","verify");
            running[field]=original;
        }
        Verify.That(writes.Count==0,"No command was authorized by a release label");
        runtime.Exit=77;
        await updater.Execute("check",user:0);
        Verify.That(writes.Single()=="rpm-ostree upgrade --check" && (await updater.Observe())["available"]==null,
            "A matching registry digest confirms an unchanged base");
        registry["Digest"]="sha256:"+new string('b',64);
        await updater.Execute("check",user:0);
        var checkedState=await updater.Observe();
        Verify.That(JsonValues.Text(checkedState["available"]?["version"])=="45.20261228" &&
            JsonValues.Text(checkedState["available"]?["digest"])==JsonValues.Text(registry["Digest"]) &&
            JsonValues.Text(checkedState["logs"])!.Contains("new base image"),
            "A layered check can miss a new base and return 77 despite a changed registry digest");
        var installed=running["container-image-reference-digest"];
        running["container-image-reference-digest"]="sha256:"+new string('c',64);
        Verify.That((await updater.Observe())["available"]==null && runtime.Commands.Count(c=>c[0]=="skopeo")==2,
            "The registry result is scoped to the installed base and status never probes the network");
        running["container-image-reference-digest"]=installed;
        registry["Digest"]="broken";
        await Verify.Reject(()=>updater.Execute("check",user:0),"Bad registry metadata cannot result in an up-to-date receipt","metadata");
        Verify.That((await updater.Observe())["available"]==null,"A failed refresh clears the previous registry result");
        registry["Digest"]=JsonValues.Text(installed);
        await updater.Execute("check",user:0);
        Verify.That((await updater.Observe())["available"]==null,"A new check clears superseded registry metadata");
        await Verify.Reject(()=>updater.Execute("stage",user:0),"Exit 77 is not success for writes","failed");
        runtime.Exit=0;
        var cached=new JsonObject { ["version"]="45.20261228", ["update-sha256"]="older", ["manifest-diff"]=new JsonObject() };
        rpm["cached-update"]=cached;
        Verify.That((await updater.Observe())["available"]==null,"Discard diffs for other deployments");
        cached["update-sha256"]="running";
        var candidate=(await updater.Observe())["available"];
        Verify.That(JsonValues.Text(candidate?["version"])=="45.20261228" && candidate?["digest"]==null,"Show the matching candidate without reusing the installed digest");
        await Verify.Reject(()=>updater.Execute("stage",user:0),"A successful exit cannot substitute for a queued deployment","no deployment");
        writes.Clear();
        runtime.Logged=async (command,_,_,_)=>
        {
            writes.Add(string.Join(' ',command));
            var working=await updater.Observe();
            Verify.That(JsonValues.Boolean(working["busy"]) && JsonValues.Text(working["logs"])!.Contains("Deploying test image"),
                "The native journal is visible before the operation finishes");
            slots["staged"]=Slot("next");deployments.Insert(0,Row("next",false,true));
        };
        await updater.Execute("stage",user:0);
        Verify.That(writes.Single()=="rpm-ostree upgrade" && JsonValues.Text((await updater.Observe())["pending"]?["version"])=="45.20261228",
            "Stage via the signed layered origin without switching, resetting or rebooting");
        Verify.That(File.ReadAllText(fixture.PathOf("updates/operation.log")).Contains("Deploying test image"),
            "Persist the native journal for the next boot");
        await Verify.Reject(()=>updater.Execute("stage",user:0),"Layered queue is protected","queued");
        deployments.RemoveAt(0);
        await Verify.Reject(()=>updater.Execute("stage",user:0),"Missing staged metadata cannot allow overwrites","verify");
        Directory.CreateDirectory(fixture.PathOf("xur-os-deploy"));
        Verify.That(updater.PowerBlocked() && JsonValues.Boolean((await updater.Observe())["busy"]),
            "A running native writer keeps the guard after losing its client");
    }

    public static async Task Progress()
    {
        using var fixture=new Fixture();using var errors=new StringWriter();var path=fixture.PathOf("progress.json");var progress=new DownloadProgress(path,errors);
        progress.Feed("\x1b[2KFetching layers ▰▰▱ 32/128\r\n └ Fetching ▰ 8.00 MiB/16.00 MiB (2.00 MiB/s) chunk abc");
        Verify.That(DurableFiles.ReadObject(path).Count==1,"A split redraw does not publish unfinished byte counters");progress.Feed("\r\n");
        Verify.That(JsonValues.Text(DurableFiles.ReadObject(path)["byteProgress"])!.Contains("8.00 MiB"),"Byte counters survive UTF-8 terminal redraws");
        progress.Feed("\x1b[1A\r\x1b[2KFetching layers ▰▰▱ 33/128\r\n");
        Verify.That(DurableFiles.ReadObject(path).Count==1,"A new layer count clears old byte counters");
        progress.Feed("Fetching layers █ 129/128\nFetching layers █ 1/0\nFetching layers █ 1/1000001\n"+new string('x',10000));
        Verify.That(progress.Pending.Length==4096&&JsonValues.Text(DurableFiles.ReadObject(path)["layerProgress"])!.Contains("33/128"),"Invalid counters and incomplete input are bounded");
        Verify.That((File.GetUnixFileMode(path)&(UnixFileMode)63)==0,"Installer counters stay private");
        var unavailable=new DownloadProgress(fixture.PathOf("missing/progress.json"),errors);unavailable.Feed("Fetching layers █ 0/128\n");
        Verify.That(unavailable.Disabled,"Progress write errors disable reporting without failing installation");
        progress.Feed("\noriginal failure\n");Verify.That(errors.ToString().Contains("original failure"),"Ordinary stderr remains visible");
        fixture.Write("bundle.json",new JsonObject{["id"]=new string('a',64)}.ToJsonString());Verify.That(InstallerMetadata.BundleId(fixture.PathOf("bundle.json"))==new string('a',64),"Installer bundle identity is read without Python");
        fixture.Write("bundle.json","{\"id\":\"../escape\"}");await Verify.Reject(()=>Task.Run(()=>InstallerMetadata.BundleId(fixture.PathOf("bundle.json"))),"Malformed bundle identifiers are rejected");
        Directory.CreateDirectory(fixture.PathOf("var"));fixture.Write("channel","nightly\n");fixture.Write("release.json","{\"sequence\":42}");
        InstallerMetadata.Save(fixture.Root,fixture.PathOf("channel"),fixture.PathOf("release.json"),new DurableFiles());
        Verify.That(JsonValues.Text(DurableFiles.ReadObject(fixture.PathOf("etc/xur/application-updates.json"))["channel"])=="nightly"&&JsonValues.Integer(DurableFiles.ReadJson(fixture.PathOf("var/lib/xur/app/highest-sequence.json")))==42,"Installer persists channel and anti-replay sequence without Python");
        fixture.Write("release.json","{\"sequence\":-1}");await Verify.Reject(()=>Task.Run(()=>InstallerMetadata.Save(fixture.Root,fixture.PathOf("channel"),fixture.PathOf("release.json"),new DurableFiles())),"Invalid release sequence cannot overwrite selected metadata");
        fixture.Write("channel","invalid");await Verify.Reject(()=>Task.Run(()=>InstallerMetadata.Save(fixture.Root,fixture.PathOf("channel"),null,new DurableFiles())),"Unsupported installer channels are rejected");
        DeviceAccess.Check(["/dev/null"]);Verify.That(true,"Native device probe opens a permitted node read/write");
        await Verify.Reject(()=>Task.Run(()=>DeviceAccess.Check([fixture.PathOf("missing-device")])),"Native device probe reports missing devices");
        await Verify.Reject(()=>Task.Run(()=>DeviceAccess.Check(["relative"])),"Native device probe rejects relative device paths");
    }
    sealed class BrokenLog:MemoryStream
    {
        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,CancellationToken token=default)=>ValueTask.FromException(new IOException("Fixture disk full"));
    }
    internal sealed class OsRuntime:FakeRuntime
    {
        public Func<string[],Stream,int,CancellationToken,Task>? Logged;
        public int Exit { get; set; }
        string? unit;
        public override Task<byte[]> Run(string[] command, int seconds=60, CancellationToken cancellationToken=default, byte[]? input=null)
        {
            if (command[0]!="journalctl") return base.Run(command,seconds,cancellationToken,input);
            Verify.That(unit!=null && command.Contains(unit) && command.Contains("--boot") && command.Contains("--lines=256") &&
                !command.Any(s=>s.Contains('*')),"Only read bounded logs for the current operation's exact service units");
            return Task.FromResult(Encoding.UTF8.GetBytes("Deploying test image\n"));
        }
        public override async Task<int> RunLogged(string[] command,Stream log,int seconds,CancellationToken token=default)
        {
            var split=Array.IndexOf(command,"--");
            unit=command.Single(s=>s.StartsWith("--unit=xur-os-native-"));
            Verify.That(split>0 && command[0]=="systemd-run" && !command.Contains("--pipe") && command.Contains("--wait")
                && command.Contains("--property=StandardOutput=journal") && command.Contains("--property=StandardError=journal")
                && command.Contains("--collect") && command.Contains("--service-type=exec") &&
                command.Contains("--property=RuntimeMaxSec="+(seconds-60)) &&
                command.Contains("--property=RuntimeDirectory=xur-os-deploy")==!command.Contains("--check"),
                "Wait on a bounded system service and retain a power guard only for writes");
            var native=command[(split+1)..];
            Verify.That(command.Contains("--property=SuccessExitStatus=77")==
                (native[0]=="/usr/bin/rpm-ostree" && native.Contains("--check")),
                "Only rpm-ostree checks treat an unchanged exit as success");
            Verify.That(native[0] is "/usr/bin/bootc" or "/usr/bin/rpm-ostree" or "/usr/bin/ostree",
                "systemd executes the install_exec_t binary directly, with no wrapper or shell");
            native[0]=Path.GetFileName(native[0]);
            await Logged!(native,log,seconds,token);
            return Exit;
        }
    }
}
