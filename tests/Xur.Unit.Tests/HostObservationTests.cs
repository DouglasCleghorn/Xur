using System.Text.Json;
using Tmds.DBus.Protocol;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static class HostObservationTests
{
    sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    sealed class DelayedRuntime : IWorkloadRuntime, IWorkloadGateway
    {
        public readonly TaskCompletionSource<RuntimeObservation> Display = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<RuntimeObservation> ObserveForDisplay(CancellationToken stop) => Display.Task.WaitAsync(stop);
        public Task<RuntimeObservation> Observe() => throw new NotSupportedException();
        public Task<RuntimeInstance> Start(Workload workload) => throw new NotSupportedException();
        public Task Stop(RuntimeStop request) => throw new NotSupportedException();
        public Task Drain(string id) => throw new NotSupportedException();
        public Task Publish(BackendRoute[] routes) => throw new NotSupportedException();
    }

    public static async Task Run(Action<bool,string> check)
    {
        var time = new Clock();
        var view = new DisplaySnapshot<int>(TimeSpan.FromSeconds(2), time);
        var first = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        int calls = 0;
        Task<int> Collect() => ++calls == 1 ? first.Task : Task.FromResult(calls);
        using var stop = new CancellationTokenSource();
        var abandoned = view.Read(Collect, stop.Token);
        var reader = view.Read(Collect);
        stop.Cancel();
        try { await abandoned; } catch (OperationCanceledException) { }
        check(abandoned.IsCanceled && !reader.IsCompleted && calls == 1, "Disconnect only cancels the requesting browser's wait for a shared probe");
        view.Invalidate();
        var newer = await view.Read(Collect);
        first.SetResult(1);
        check(await reader == 1 && newer == 2 && await view.Read(Collect) == 2, "A slow old read cannot replace the new snapshot after invalidation");
        time.Seconds = 2;
        check(await view.Read(Collect) == 3 && await view.Read(Collect, identity: "other") == 4, "Expiry and changed runtime identity require fresh observations");
        view.Invalidate();
        try { await view.Read(() => Task.FromException<int>(new IOException())); } catch (IOException) { }
        check(await view.Read(Collect) == 5, "Failed observations never poison the next display read");

        var root = Path.GetFullPath(".build/evidence/host-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var store = new ProfileStore(root);
            var runtime = new DelayedRuntime();
            var profiles = new ProfileManager(store, runtime, runtime);
            var state = profiles.State();
            await profiles.Progress().WaitAsync(TimeSpan.FromSeconds(2));
            check(!state.IsCompleted, "Profile journal access continues while the agent's display observation is in flight");
            runtime.Display.SetResult(new("empty", [], []));
            await state;
            var proc = Path.Combine(root, "proc");
            void Process(int pid, string status)
            {
                var path = Directory.CreateDirectory(Path.Combine(proc, pid.ToString())).FullName;
                File.WriteAllText(Path.Combine(path, "status"), status);
            }
            Process(1, "Name:\tkwin_wayland\nUid:\t0\t1001\t0\t0\n");
            Process(2, "Name:\tksplashqml\nUid:\t1001\t0\t0\t0\n");
            var host = new HostAccount(1001, 1001);
            check(host.Processes(proc).SetEquals(["kwin_wayland"]), "Desktop checks use effective UID and the process name from the same status record");
            Process(3, "Name:\tunknown\nUid:\tbogus\n");
            bool failed = false;
            try { host.Processes(proc); } catch (IOException) { failed = true; }
            check(failed, "Unreadable process identity blocks account cleanup");
        }
        finally { Directory.Delete(root, true); }
        check(HostAccount.Require("root").Uid == 0 && HostAccount.Require("root").Gid == 0, "NSS resolves primary account and group in one lookup");
        check(StationDeviceAccess.Identity("/dev/null") == (await Processes.Run("stat", ["--format=%t:%T:%i","/dev/null"])).StandardOutput.Trim(),
            "statx produces device receipts compatible with existing stat-based ACL grants");
        check(StorageMounts.Unescape(@"a\040b\134040") == @"a b\040" &&
            StorageMounts.LocalMounts(["44 1 0:12 / /remote rw - cifs //fixture/share rw"]) == null,
            "Mount escapes are decoded once and remote storage stays on the timeout-bounded path");
        var smb = NetworkShares.CifsMounts([@"44 1 0:12 / /remote\040folder rw shared:1 - cifs //fixture/shared\040folder rw",
            "45 1 0:13 / /other rw - nfs fixture:/other rw"]);
        check(smb.Count == 1 && smb[("/remote folder", "//fixture/shared folder")] is { Mounted: true, Writable: true, Links: false },
            "SMB display matches decoded sources and mountpoints without probing remote files");
        var options = NetworkShares.CifsMounts([
            "44 1 0:12 / /one rw - cifs //fixture/a rw,vers=3,mfsymlinks",
            "45 1 0:13 / /two ro,nosuid - cifs //fixture/b rw,symlink=mfsymlinks",
            "46 1 0:14 / /three rw - cifs //fixture/c ro,username=mfsymlinks"]);
        check(options[("/one", "//fixture/a")] is { Writable: true, Links: true } &&
            options[("/two", "//fixture/b")] is { Writable: false, Links: true } &&
            options[("/three", "//fixture/c")] is { Writable: false, Links: false },
            "The shared mount table tracks both symlink option formats and read-only mounts or superblocks");

        var fields = new Dictionary<string,VariantValue> { ["method"] = VariantValue.String("auto"),
            ["dns"] = VariantValue.Array(new uint[] { BitConverter.ToUInt32(new byte[] { 192,0,2,1 }) }) };
        check(NetworkSettings.Configuration(fields, false).Dns is ["192.0.2.1"], "NetworkManager IPv4 DNS preserves network byte order");
        fields["dns-data"] = VariantValue.Array(new string[] { "2001:db8::1" });
        check(NetworkSettings.Configuration(fields, true).Dns is ["2001:db8::1"], "NetworkManager dns-data takes priority over legacy addresses");

        var recipe = new Recipe("test","Test",EngineImages.Image("server"),[],8000,"/health","CPU",0,0,"");
        var a = new Workload("a","A",recipe,[],"a");
        var b = a with { Id = "b" };
        var batch = WorkloadRuntime.ParseInspections("""[{"Name":"/second","Id":"B"},{"Name":"unrelated","Id":"C"}]""",
            new() { ["first"] = a, ["second"] = b }, (w, data) => new(w.Id, w.Fingerprint, data.GetProperty("Id").GetString()!, 1,"boot","","running",[]));
        check(batch.Count == 1 && batch["b"].InstanceId == "B" && !batch.ContainsKey("a"),
            "A partial Podman response matches exact names and leaves missing containers for live reinspection");

        int images = 0, rpm = 0;
        Task<ProcessResult> Probe(string exe, string[] args, int timeout)
        {
            if (exe == "podman" && args[0] == "images")
            {
                images++;
                return Task.FromResult(new ProcessResult(0, JsonSerializer.Serialize(new[] { new { Names = new[] { EngineImages.Image("server") } } })));
            }
            if (exe == "rpm")
            {
                rpm++;
                return Task.FromResult(new ProcessResult(2, "podman\t1.2-3\nmesa-dri-drivers\t4-5\nmesa-dri-drivers\t4-5\n"));
            }
            if (exe == "podman") throw new Exception("Unexpected per-image probe.");
            return Task.FromResult(new ProcessResult(1, ""));
        }
        var tools = new ToolUpdateInventory(AppContext.BaseDirectory, Probe);
        var rows = (await Task.WhenAll(tools.Read(), tools.Read()))[0];
        check(images == 1 && rpm == 1 && rows.Single(r => r.Downloaded == true).Id == "server" && rows.Single(r => r.Id == "mesa").Version == "4-5"
            && rows.Single(r => r.Id == "plasma").Version == "Not installed", "Updates shares one image query and one mixed installed/missing RPM query across page reads");

        var accounts = T3Setup.ParseAccounts("""[{"state":"Signed in","provider":"codex","message":"ok","url":"private","flowId":"private","deviceCode":"private"}]""", ["codex"]);
        check(accounts is [{Provider:"codex", Url:null, DeviceCode:null, FlowId:null}], "Settled T3 status never preserves sign-in codes, URLs or session identifiers");
        bool rejected = false;
        try { T3Setup.ParseAccounts("""[{"state":"Waiting","provider":"claude"}]""", ["codex"]); } catch (IOException) { rejected = true; }
        check(rejected, "T3 rejects out-of-order or interactive replies from a status batch");
    }
}
