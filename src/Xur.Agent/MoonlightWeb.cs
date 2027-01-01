using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

// One private Moonlight client identity and host database per workstation.
// Only the fixed stream socket is ever made accessible to a browser.
internal sealed class MoonlightWeb
{
    const string Install = "/var/lib/xur-moonlight-web";
    const string Local = "127.0.0.1";
    const string Account = "xur";
    static readonly SemaphoreSlim Installing = new(1, 1);
    static readonly HttpClient Downloads = new() { MaxResponseContentBufferSize = 80 << 20, Timeout = TimeSpan.FromMinutes(2) };
    readonly ConcurrentDictionary<string, MoonlightWebEndpoint> endpoints = new();

    static MoonlightWeb() => Downloads.DefaultRequestHeaders.UserAgent.ParseAdd("Xur");

    // Keep a working installation when upstream is unavailable. Replace the
    // executable atomically so an update never interrupts an existing viewer.
    internal static async Task<string> InstallServer(CancellationToken stop)
    {
        const string binary = Install + "/web-server";
        const string stamp = Install + "/release";
        await Installing.WaitAsync(stop);
        try
        {
            if (File.Exists(binary) && File.GetLastWriteTimeUtc(stamp) > DateTime.UtcNow.AddDays(-1)) return binary;
            var staging = Install + "/." + Guid.NewGuid().ToString("N");
            try
            {
                Directory.CreateDirectory(Install);
                File.SetUnixFileMode(Install, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
                // The upstream binary expects a static directory. Leave it empty.
                // Only Control serves the locally restored browser bundle.
                Directory.CreateDirectory(Install + "/static");
                File.SetUnixFileMode(Install + "/static", File.GetUnixFileMode(Install));
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                if (File.Exists(binary)) timeout.CancelAfter(TimeSpan.FromSeconds(8));
                var release = await MoonlightRelease.Latest(Downloads, timeout.Token);
                if (!File.Exists(binary) || !File.Exists(stamp) || (await File.ReadAllTextAsync(stamp, stop)) != release.Digest)
                {
                    await release.Extract(Downloads, staging, viewer: false, timeout.Token);
                    var file = staging + "/web-server";
                    File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead |
                        UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                    File.Move(file, binary, true);
                }
                await File.WriteAllTextAsync(stamp, release.Digest, stop);
            }
            catch (Exception e) when (!stop.IsCancellationRequested && e is HttpRequestException or IOException or
                JsonException or InvalidOperationException or KeyNotFoundException or OperationCanceledException)
            {
                if (!File.Exists(binary)) throw new InvalidOperationException("Could not download and verify Moonlight Web. Check internet access and retry.", e);
                Console.Error.WriteLine("Moonlight Web update check failed. Keeping the installed server.");
            }
            finally { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            return binary;
        }
        finally { Installing.Release(); }
    }

    internal static string Configuration(MoonlightWebEndpoint endpoint, string credentials, string state) => JsonSerializer.Serialize(new
    {
        data_storage = new
        {
            type = "json", path = state + "/data.json",
            session_expiration_check_interval = new { secs = 300, nanos = 0 }
        },
        webrtc = new { ice_servers = Array.Empty<string>() },
        web_server = new
        {
            bind_address = $"{Local}:{endpoint.Port}",
            certificate = new { certificate_pem = credentials + "/cert.pem", private_key_pem = credentials + "/key.pem" },
            first_login_create_admin = false,
            first_login_assign_global_hosts = false,
            forwarded_header = new { username_header = endpoint.Header }
        }
    });

    static async Task<MoonlightWebEndpoint> Start(string id, string executable, string unit, CancellationToken stop)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(1));
        var endpoint = new MoonlightWebEndpoint(port, "x-xur-" + Guid.NewGuid().ToString("N"),
            certificate.GetCertHashString(HashAlgorithmName.SHA256));
        var state = "xur-moonlight-" + Canonical.Hash(id)[..24];
        // LoadCredential keeps the authentication header and private key out
        // of the process list, unit description and user-writable state.
        var temp = Directory.CreateTempSubdirectory("xur-moonlight-").FullName;
        try
        {
            var credentials = "/run/credentials/" + unit;
            await File.WriteAllTextAsync(temp + "/config.json", Configuration(endpoint, credentials, "/var/lib/" + state), stop);
            await File.WriteAllTextAsync(temp + "/key.pem", key.ExportPkcs8PrivateKeyPem(), stop);
            await File.WriteAllTextAsync(temp + "/cert.pem", certificate.ExportCertificatePem(), stop);
            listener.Stop();
            var result = await Processes.Run("systemd-run", [
                "--unit=" + unit, "--collect", "--property=Type=exec", "--property=DynamicUser=yes",
                "--property=StateDirectory=" + state, "--property=StateDirectoryMode=0700",
                "--property=WorkingDirectory=" + Install, "--property=UMask=0077",
                "--property=IPAddressDeny=any", "--property=IPAddressAllow=localhost",
                "--property=PrivateDevices=yes", "--property=NoNewPrivileges=yes", "--property=ProtectHome=yes",
                "--property=ProtectSystem=strict", "--property=RestrictAddressFamilies=AF_INET AF_INET6 AF_UNIX",
                "--property=LoadCredential=config.json:" + temp + "/config.json",
                "--property=LoadCredential=cert.pem:" + temp + "/cert.pem",
                "--property=LoadCredential=key.pem:" + temp + "/key.pem",
                "--property=BindsTo=xur-stream-" + id + ".service xur-agent.service",
                "--property=After=xur-stream-" + id + ".service xur-agent.service",
                executable, "--config-path", credentials + "/config.json", "--log-level-filter", "WARN"
            ], 20, stop);
            if (result.ExitCode != 0) throw new InvalidOperationException("Could not start the private Moonlight Web service.");
            return endpoint;
        }
        finally { Directory.Delete(temp, true); }
    }

    static HttpClient Client(MoonlightWebEndpoint endpoint)
    {
        var handler = new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                cert?.GetCertHashString(HashAlgorithmName.SHA256) == endpoint.CertificateHash
        };
        var client = new HttpClient(handler) { BaseAddress = new Uri($"https://{Local}:{endpoint.Port}/api/") };
        client.DefaultRequestHeaders.Add(endpoint.Header, Account);
        return client;
    }

    // Called under the same per-workload lock used for station stop/start.
    internal async Task<MoonlightWebSession> Open(Workload w, int port, string executable, CancellationToken stop)
    {
        var unit = "xur-moonlight-web-" + Canonical.Hash(w.Id)[..24] + ".service";
        if (!endpoints.TryGetValue(w.Id, out var endpoint) || !await SystemServices.Active(unit))
        {
            await new StationUnits().Retire(unit, stopActive: true);
            endpoints[w.Id] = endpoint = await Start(w.Id, executable, unit, stop);
        }
        using var client = Client(endpoint);
        for (int i = 0; ; i++)
        {
            try
            {
                using var ready = await client.GetAsync("authenticate", stop);
                ready.EnsureSuccessStatusCode();
                break;
            }
            catch (HttpRequestException) when (i < 39) { await Task.Delay(125, stop); }
        }
        var (host, app) = await Desktop(client, port, () => StationStreaming.Pending(w.Id),
            pin => StationStreaming.Pair(w.Id, pin), stop);
        return new(w.Name, host, app, endpoint);
    }

    internal static async Task<(uint Host, uint App)> Desktop(HttpClient client, int port, Func<Task<JsonElement>> pending,
        Func<StationPairRequest, Task> approve, CancellationToken stop)
    {
        if (!StationStreamPorts.Valid(port)) throw new InvalidOperationException("Invalid streaming port.");
        // /hosts returns the cached list on line one followed by live updates.
        var list = await client.GetStringAsync("hosts", stop);
        var hosts = JsonElement.Parse(list.Split('\n', 2)[0]).GetProperty("hosts");
        JsonElement host;
        if (hosts.GetArrayLength() == 0)
        {
            using var response = await client.PostAsJsonAsync("host", new { address = Local, http_port = port }, stop);
            response.EnsureSuccessStatusCode();
            host = (await response.Content.ReadFromJsonAsync<JsonElement>(stop)).GetProperty("host");
        }
        else
        {
            if (hosts.GetArrayLength() != 1) throw new InvalidOperationException("Unexpected Moonlight Web hosts.");
            var id = hosts[0].GetProperty("host_id").GetUInt32();
            host = (await client.GetFromJsonAsync<JsonElement>("host?host_id=" + id, stop)).GetProperty("host");
        }
        if (host.GetProperty("address").GetString() != Local || host.GetProperty("http_port").GetInt32() != port)
            throw new InvalidOperationException("Moonlight Web host does not match this workstation.");
        uint hostId = host.GetProperty("host_id").GetUInt32();
        if (host.GetProperty("paired").GetString() != "Paired")
        {
            if (LinkStreaming.Match(await pending(), Local) != null)
                throw new InvalidOperationException("Finish the existing local pairing before opening the desktop.");
            using var request = new HttpRequestMessage(HttpMethod.Post, "pair") { Content = JsonContent.Create(new { host_id = hostId }) };
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
            response.EnsureSuccessStatusCode();
            using var lines = new StreamReader(await response.Content.ReadAsStreamAsync(stop));
            var pin = JsonElement.Parse(await lines.ReadLineAsync(stop) ?? "").GetProperty("Pin").GetString();
            if (pin is not { Length: 4 } || !pin.All(char.IsAsciiDigit)) throw new InvalidOperationException("Invalid Moonlight Web PIN.");
            string? pairing = null;
            for (int attempt = 0; attempt < 40 && pairing == null; attempt++)
            {
                await Task.Delay(125, stop);
                pairing = LinkStreaming.Match(await pending(), Local);
            }
            if (pairing == null) throw new InvalidOperationException("Sunshine did not receive the local pairing request.");
            await approve(new(pairing, pin, "Xur Moonlight Web"));
            var result = JsonElement.Parse(await lines.ReadLineAsync(stop) ?? "");
            if (!result.TryGetProperty("Paired", out var paired) || paired.GetProperty("host_id").GetUInt32() != hostId)
                throw new InvalidOperationException("Moonlight Web pairing failed.");
        }
        var apps = await client.GetFromJsonAsync<JsonElement>("apps?host_id=" + hostId, stop);
        var desktop = apps.GetProperty("apps").EnumerateArray().Single(a => a.GetProperty("title").GetString() == "Desktop");
        return (hostId, desktop.GetProperty("app_id").GetUInt32());
    }
}
