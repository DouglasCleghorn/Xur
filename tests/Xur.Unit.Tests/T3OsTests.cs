using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static class T3OsTests
{
    sealed class Upstream : IT3OsReleases
    {
        public string Version = "1.2.3";
        public bool Fail;
        public int Requests;
        public Task<string> Latest(CancellationToken stop) { Requests++; return Task.FromResult(Version); }
        public Task<T3OsRelease> Download(string version, CancellationToken stop)
        {
            Requests++;
            if (Fail) throw new T3OsException("bad checksum");
            return Task.FromResult(new T3OsRelease(version, "verified", [42]));
        }
    }

    sealed class Machine : IT3OsMachine
    {
        public static readonly T3OsIdentity TestIdentity = new("test", 150000, 300000, "s0:c1,c2");
        public List<string> Events = [];
        public string? Live, Bad;
        public bool Unavailable;
        public TaskCompletionSource? Hold;
        public TaskCompletionSource? Capturing;
        public Task<T3OsIdentity> Identity(T3OsIdentity? saved) => Task.FromResult(saved ?? TestIdentity);
        public Task Stop(T3OsIdentity identity)
        {
            Events.Add("stop");
            Live = null;
            return Task.CompletedTask;
        }

        public async Task Prepare(T3OsIdentity identity, string? current, string candidate, byte[] archive, Action<string> progress)
        {
            if (Live != null || current == candidate || !archive.SequenceEqual(new byte[] { 42 })) throw new Exception();
            Events.Add($"copy {current} to {candidate}");
            if (Hold != null) await Hold.Task;
        }

        public Task<string[]> Boot(T3OsIdentity identity, string slot, bool first, bool publish)
        {
            Events.Add($"boot {slot} " + (publish ? "public" : "private"));
            Live = slot;
            if (slot == Bad) throw new T3OsException("desktop failed");
            return Task.FromResult(Array.Empty<string>());
        }
        public Task<T3OsHealth> Health(T3OsIdentity identity, string slot) =>
            Task.FromResult(slot != Live ? T3OsHealth.Stopped : Unavailable ? T3OsHealth.Unavailable : T3OsHealth.Ready);
        public Task<T3CodePairing> Pair(T3OsIdentity identity, string slot) =>
            Task.FromResult(new T3CodePairing("fixture-token", DateTimeOffset.UtcNow.AddMinutes(5)));
        public Task<T3SetupState> SyncModels(T3OsIdentity identity, string slot, T3OpenCodeSetup catalog)
        {
            if (slot != Live || identity != TestIdentity) throw new Exception("Unverified t3os model destination");
            return Task.FromResult(new T3SetupState("Succeeded", slot));
        }
        public async Task<T3OsScreen[]> Screens(T3OsIdentity identity, string slot, T3OsScreenRequest request, CancellationToken cancellation)
        {
            if (slot != Live || identity != TestIdentity) throw new Exception("Unverified t3os screen source");
            if (Capturing != null) await Capturing.Task.WaitAsync(cancellation);
            return [new(99, "Main desktop", null, null)];
        }
    }

    static byte[] Archive(string extra = "docs/README.md")
    {
        using var bytes = new MemoryStream();
        using (var gzip = new GZipStream(bytes, CompressionLevel.Fastest, true))
        using (var tar = new TarWriter(gzip))
        {
            tar.WriteEntry(new PaxGlobalExtendedAttributesTarEntry([new("comment", new string('a', 40))]));
            foreach (var file in new[] { "LICENSE", "VERSION", "bin/t3os-doctor", "stick/install-linux-user.sh",
                "stick/root/usr/local/sbin/t3os-desktop-setup", "stick/root/usr/local/bin/t3os-space",
                "stick/root/usr/local/lib/t3os/packages.sh", "stick/root/usr/local/lib/t3os/desktop_mcp.py", extra })
            {
                using var data = new MemoryStream(Encoding.UTF8.GetBytes(file == "VERSION" ? "version=1.2.3\n" : "fixture"));
                tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "t3os/" + file) { DataStream = data });
            }
        }
        return bytes.ToArray();
    }

    static string Checksum(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes)) + "  t3os.tar.gz\n";

    sealed class ReleaseHandler(byte[] archive) : HttpMessageHandler
    {
        public List<string> Requests = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Requests.Add(request.RequestUri!.AbsoluteUri);
            var response = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
            if (request.RequestUri.AbsolutePath.EndsWith("/latest"))
                request.RequestUri = new Uri("https://github.com/pingdotgg/t3os/releases/tag/v1.2.3");
            else if (request.RequestUri.AbsolutePath.EndsWith(".sha256")) response.Content = new StringContent(Checksum(archive));
            else response.Content = new ByteArrayContent(archive);
            return Task.FromResult(response);
        }
    }

    public static async Task Run(Action<bool, string> check)
    {
        await T3OsScreenTests.Run(check);
        void Refuses(Action call, string name)
        {
            try { call(); } catch (T3OsException) { check(true, name); return; }
            throw new Exception(name);
        }
        var bytes = Archive();
        var handler = new ReleaseHandler(bytes);
        using var http = new HttpClient(handler);
        var releases = new T3OsReleases(http);
        var release = await releases.Download(await releases.Latest(default), default);
        check(release.Version == "1.2.3" && release.Archive.SequenceEqual(bytes) && handler.Requests.Count == 3
            && handler.Requests.Skip(1).All(s => s.StartsWith("https://github.com/pingdotgg/t3os/releases/download/v1.2.3/t3os.tar.gz")),
            "t3os downloads both assets from the same upstream tag and accepts git archive metadata");
        Refuses(() => T3OsReleases.Verify("1.2.3", Checksum(bytes), [0]), "t3os rejects corrupt downloads");
        Refuses(() => T3OsReleases.Verify("1.2.4", Checksum(bytes), bytes), "t3os rejects mismatched versions");
        var traversal = Archive("../escape");
        Refuses(() => T3OsReleases.Verify("1.2.3", Checksum(traversal), traversal), "t3os rejects traversal paths");

        var runtime = new T3OsMachine("/test", default);
        var boot = runtime.BootArguments(Machine.TestIdentity, "a", true);
        string Hostname(string server) => T3OsMachine.GuestHostname(server, Machine.TestIdentity);
        check(Hostname("EPYC") == "epyc-t3os" && Hostname("h255") == "h255-t3os"
            && Hostname("7700") == "7700-t3os" && Hostname("lab_one.example") == "lab-one-t3os",
            "Default T3 Code names distinguish Xur hosts and their separate t3os guests");
        var fallback = Hostname("localhost");
        check(fallback.StartsWith("xur-") && fallback.EndsWith("-t3os") && Hostname("xur") == fallback
            && fallback != T3OsMachine.GuestHostname("localhost", Machine.TestIdentity with { Owner = "other" }),
            "Generic hostnames get a stable per-installation name");
        var prefix = new string('a', 58);
        check(Hostname(prefix) == prefix + "-t3os" && Hostname(prefix + "-one").Length <= 63
            && Hostname(prefix + "-one").EndsWith("-t3os") && Hostname(prefix + "-one") != Hostname(prefix + "-two"),
            "Long server names fit a single DNS label and retain a distinguishing suffix");
        var hostname = "--hostname=" + Hostname(Environment.MachineName);
        check(boot.Contains(hostname) && runtime.BootArguments(Machine.TestIdentity, "b", false).Contains(hostname)
            && boot.Contains("--name=xur-t3os") && boot.Contains("--label=io.xur.t3os=" + Machine.TestIdentity.Owner),
            "Both system slots use the host-specific name without changing Podman ownership");
        check(boot.Contains("--uidmap=0:150000:65536") && boot.Contains("--gidmap=0:300000:65536")
            && boot.Contains("--systemd=always") && boot[^1] == "/sbin/init" && boot.Contains("/test/system-a")
            && !boot.Any(a => a != hostname && (a.Contains("privileged") || a.Contains("=host") || a.Contains("volume") || a.Contains("docker")))
            && boot.Where(a => a.StartsWith("--publish")).SequenceEqual(["--publish=3774:3773", "--publish=2223:22"])
            && runtime.BootArguments(Machine.TestIdentity, "b", false).Contains("--network=none")
            && !runtime.BootArguments(Machine.TestIdentity, "b", false).Any(a => a.StartsWith("--publish")),
            "t3os boots its own systemd and keeps VNC and staging ports private");
        var command = T3OsMachine.ModelCommand("guest-id");
        check(command is ["podman", "exec", "-i", "--user=1000:1000", .., "guest-id", "/usr/bin/python3", "-I", "-c", _]
            && command.Contains("--env=HOME=/home/ubuntu") && command[^1].Contains("def sync_opencode")
            && !command[^1].Contains("refresh_dotnet"), "OpenCode settings use the guest account and stdin without the host launcher");
        var result = T3OsMachine.ModelResult("""{"state":"Succeeded","message":"private","url":"private","deviceCode":"private"}""");
        check(result.State == "Succeeded" && !JsonSerializer.Serialize(result).Contains("private")
            && T3OsMachine.ModelResult("""{"state":"other","message":"private"}""").State == "Failed",
            "Only expected OpenCode setup states cross the guest boundary");
        foreach (var scope in new[] { "automation", "t3", "coding", "diagnostics", "testing" })
            check(!ApiKeys.Allows(scope, "POST", "/api/T3OS/PAIR/") && !ApiKeys.Allows(scope, "POST", "/api/t3os/update")
                && !ApiKeys.Allows(scope, "POST", "/api/t3os/models") && !ApiKeys.Allows(scope, "POST", "/api/t3os/reconnect")
                && !ApiKeys.Allows(scope, "POST", "/api/t3os/refresh")
                && !ApiKeys.Allows(scope, "POST", "/api/t3os/screens"),
                "t3os administrator actions reject " + scope + " keys");

        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var file = Path.Combine(directory, "state.json");
            var upstream = new Upstream();
            var machine = new Machine();
            bool paused = true;
            T3OsService Create() => new(directory, machine, upstream, () => paused, default);
            var service = Create();
            Task<T3OsScreen[]> Preview() => service.Screens(new(new() { [99] = null }, null), default);
            Task<T3SetupState> Sync() => service.SyncModels(new("https://xur.test","cert","id","fixture-secret",[],[]));
            async Task Denied(Task operation, string reason)
            {
                try { await operation; }
                catch (T3OsException) { check(true, reason); return; }
                throw new Exception(reason);
            }
            Refuses(() => service.Begin("install"), "t3os respects maintenance and storage moves");
            paused = false;
            await service.Reconcile();
            check(upstream.Requests == 0 && machine.Events.Count == 0, "t3os is opt-in");
            await Denied(Preview(), "Opening the dashboard cannot start an uninstalled guest");
            await Denied(Sync(), "Model discovery cannot start an uninstalled guest");
            machine.Hold = new();
            var pending = service.Begin("install");
            await Denied(Preview(), "A staging system never supplies previews");
            await Denied(Sync(), "A staging system cannot receive a model credential");
            Refuses(() => service.Begin("check"), "t3os operations are serialized");
            machine.Hold.SetResult();
            await pending;
            check(service.Status() is { Installed: "1.2.3", Running: true, Enabled: true } && machine.Live == "a",
                "t3os first install starts an independently enabled service");
            check(await Preview() is [{ Display: 99 }], "Previews use the active system and registered identity");
            check((await Sync()).Message == "a" && !File.ReadAllText(file).Contains("fixture-secret")
                && !JsonSerializer.Serialize(service.Status()).Contains("fixture-secret"),
                "Only the active guest receives the model credential and it stays out of host state");
            paused = true;
            await Denied(Preview(), "Maintenance suspends previews");
            await Denied(Sync(), "Maintenance suspends guest model setup");
            paused = false;
            Refuses(() => service.Begin("install"), "a stale installation page cannot overwrite an existing guest");
            Refuses(() => service.Begin("start"), "a stale start request cannot close live sessions");
            var pair = await service.Pair();
            check(!File.ReadAllText(file).Contains(pair.Credential) && !JsonSerializer.Serialize(service.Status()).Contains(pair.Credential),
                "t3os credentials stay out of state and status");

            machine.Events.Clear();
            upstream.Version = "1.3.0";
            await service.Begin("check");
            check(service.Status().UpdateAvailable && machine.Events.Count == 0, "checking for updates leaves sessions alone");
            upstream.Version = "1.4.0";
            await service.Begin("update");
            check(service.Status().Error != null && machine.Events.Count == 0, "a changed release requires a fresh decision");
            upstream.Fail = true;
            await service.Begin("update");
            check(service.Status().Error == "bad checksum" && machine.Events.Count == 0, "verification precedes shutdown");
            upstream.Fail = false;
            machine.Bad = "b";
            await service.Begin("update");
            check(machine.Live == "a" && service.Status() is { Running: true, Installed: "1.2.3", Error: "desktop failed" }
                && machine.Events.SequenceEqual(["stop", "copy a to b", "boot b private", "stop", "boot a public"]),
                "a failed t3os health check restores the previous system and version");
            machine.Bad = null;
            await service.Begin("update");
            check(machine.Live == "b" && service.Status() is { Installed: "1.4.0", Error: null, UpdateAvailable: false },
                "a healthy update switches the active slot");
            var requests = upstream.Requests;
            machine.Live = null;
            service = Create();
            await service.Reconcile();
            check(machine.Live == "b" && service.Status().Running && upstream.Requests == requests,
                "restart restores the installed release offline");
            check((await Sync()).Message == "b", "OpenCode sync follows the active slot after a successful system update");
            machine.Unavailable = true;
            machine.Events.Clear();
            await service.Reconcile();
            check(!service.Status().Running && machine.Events.Count == 0, "a native service restart never tears down the desktop");
            machine.Unavailable = false;
            var state = JsonSerializer.Deserialize<T3OsState>(File.ReadAllText(file))!;
            File.WriteAllText(file, JsonSerializer.Serialize(state with { Pending = true }));
            machine.Live = "a";
            service = Create();
            await service.Reconcile();
            check(machine.Live == "b" && service.Status().Installed == "1.4.0", "interrupted staging recovers the last committed system");

            machine.Capturing = new();
            var stale = Preview();
            await service.Begin("stop").WaitAsync(TimeSpan.FromSeconds(5));
            machine.Capturing.SetResult();
            await Denied(stale, "An in-flight preview cannot publish frames after stop");
            await Denied(Preview(), "Previews stay disabled on a stopped guest");
            await Denied(Sync(), "A stopped guest cannot receive model credentials");
            upstream.Version = "1.5.0";
            await service.Begin("check");
            machine.Events.Clear();
            await service.Begin("update");
            check(machine.Live == null && service.Status() is { Installed: "1.5.0", Enabled: false, Running: false }
                && !machine.Events.Any(e => e.Contains("public")), "updates keep a stopped guest offline");
            upstream.Version = "1.2.3";
            await service.Begin("check");
            Refuses(() => service.Begin("update"), "t3os refuses implicit downgrades");
            File.Delete(file);
            Directory.CreateDirectory(Path.Combine(directory, "system-a"));
            Refuses(() => Create().Begin("install"), "missing state cannot silently destroy a saved system");
        }
        finally { Directory.Delete(directory, true); }
    }
}
