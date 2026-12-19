#!/usr/bin/env dotnet
#:sdk Microsoft.NET.Sdk.Web
#:property RunWorkingDirectory=$(MSBuildStartupDirectory)
#:property RestorePackagesWithLockFile=false
#:property PublishAot=false
#:property Http3Support=true
#:include ../../../src/Xur.IO/HttpClients.cs
#:include ../../../src/Xur.IO/HttpRetryHandler.cs
#:include ../../../src/Xur.Control/TailnetNode.cs

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Xur.Control;
using Xur.IO;

if (!OperatingSystem.IsLinux() || !System.Net.Quic.QuicConnection.IsSupported)
    throw new Exception("A Linux host with MsQuic is required");
foreach (var scenario in new[] { "valid", "mismatch", "expired", "future", "occupied" })
{
    var root = Directory.CreateDirectory(Path.Combine(".build", Path.GetRandomFileName()[..8])).FullName;
    try { await Test(root, scenario); }
    finally { Directory.Delete(root, true); }
}

async Task Test(string root, string scenario)
{
    const int port = 19443;
    const string admin = "admin@example.test";
    var run = Directory.CreateDirectory(Path.Combine(root, "r")).FullName;
    var state = Directory.CreateDirectory(Path.Combine(root, "state")).FullName;
    File.WriteAllText(Path.Combine(state, "administrator.json"), $$"""{"login":"{{admin}}"}""");
    var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
    var hash = new PasswordHasher<string>().HashPassword("xur", password);
    File.WriteAllText(Path.Combine(state, "manager-account.json"), JsonSerializer.Serialize(new { Id = "test", Username = "xur", PasswordHash = hash }));
    var cli = Path.Combine(root, "tailscale");
    File.WriteAllText(cli, """
        #!/bin/sh
        case "$*" in
          'status --json') exit 1 ;;
          'serve status --json') echo '{"TCP":{"443":{"HTTPS":true}},"Web":{"localhost:443":{"Handlers":{"/":{"Proxy":"unix:'"$XUR_RUN"'/serve.sock"}}}}}' ;;
          *) exit 1 ;;
        esac
        """);
    File.SetUnixFileMode(cli, UnixFileMode.UserRead | UnixFileMode.UserExecute);
    var status = Path.Combine(state, "status");
    File.WriteAllText(status, """{"BackendState":"Running","Self":{"DNSName":"localhost.","ID":"self"},"TailscaleIPs":["127.0.0.1","::1","100.64.0.1","fd7a:115c:a1e0::1"],"CertDomains":["localhost"]}""");

    using var key = ECDsa.Create();
    var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256);
    var names = new SubjectAlternativeNameBuilder();
    names.AddDnsName(scenario == "mismatch" ? "wrong.example.test" : "localhost");
    request.CertificateExtensions.Add(names.Build());
    var startDate = DateTimeOffset.UtcNow.AddDays(scenario switch { "expired" => -5, "future" => 1, _ => -1 });
    using var certificate = request.CreateSelfSigned(startDate, startDate.AddDays(3));
    using var occupied = scenario == "occupied" ? new Socket(SocketType.Dgram, ProtocolType.Udp) : null;
    occupied?.Bind(new IPEndPoint(IPAddress.IPv6Any, port));
    var pair = key.ExportPkcs8PrivateKeyPem() + "\n" + certificate.ExportCertificatePem();
    var daemon = Path.Combine(run, "tailscaled.sock");
    var builder = WebApplication.CreateSlimBuilder();
    builder.Logging.ClearProviders();
    builder.WebHost.ConfigureKestrel(k => k.ListenUnixSocket(daemon));
    await using var api = builder.Build();
    var mode = "admin";
    int lookups = 0;
    var requested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    api.MapGet("/localapi/v0/status", (HttpRequest r) =>
        r.Host.Host == "local-tailscaled.sock" && r.Query["peers"] == "false"
            ? Results.Text(File.ReadAllText(status), "application/json") : Results.BadRequest());
    api.MapGet("/localapi/v0/cert/localhost", (HttpRequest r) =>
    {
        if (r.Host.Host != "local-tailscaled.sock" || r.Query["type"] != "pair") return Results.BadRequest();
        requested.TrySetResult();
        return Results.Text(pair);
    });
    api.MapGet("/localapi/v0/whois", (HttpRequest r) =>
    {
        Interlocked.Increment(ref lookups);
        if (mode == "unavailable" || r.Query["proto"] != "udp" ||
            !IPEndPoint.TryParse(r.Query["addr"].ToString(), out var peer)) return Results.NotFound();
        var address = mode == "wrong-address" ? "192.0.2.1/32" : peer.Address + (peer.AddressFamily == AddressFamily.InterNetwork ? "/32" : "/128");
        return Results.Json(new
        {
            Node = new { StableID = mode switch { "self" => "self", "unknown" => null, _ => "peer" }, Addresses = new[] { address },
                Tags = mode switch { "tagged" => new[] { "tag:test" }, "null-tags" => null, _ => Array.Empty<string>() } },
            UserProfile = new { LoginName = mode == "other" ? "other@example.test" : admin }
        }, new System.Text.Json.JsonSerializerOptions());
    });
    await api.StartAsync();

    if (scenario == "valid")
    {
        // The real HTTP/3 client below runs locally. Exercise remote WhoIs
        // decisions independently with the production client and a Unix socket.
        using var local = HttpClients.Unix(daemon, TimeSpan.FromSeconds(3));
        using var json = JsonDocument.Parse(File.ReadAllText(status));
        var self = TailnetNode.FromStatus(json.RootElement, "localhost")!;
        Task<bool> Granted(string address) =>
            self.IsAdministrator(local, new IPEndPoint(IPAddress.Parse(address), 4567), admin, CancellationToken.None);
        foreach (var address in new[] { "127.0.0.2", "::1", "100.64.0.1", "::ffff:100.64.0.1", "fd7a:115c:a1e0::1" })
            if (await Granted(address) || lookups != 0) throw new Exception("Local address was eligible for administrator lookup");
        foreach (var address in new[] { "100.64.0.2", "::ffff:100.64.0.2", "fd7a:115c:a1e0::2" })
            if (!await Granted(address)) throw new Exception("Remote administrator denied");
        foreach (var identity in new[] { "self", "unknown", "other", "tagged", "wrong-address", "unavailable", "null-tags" })
        {
            mode = identity;
            if (await Granted("100.64.0.2") != (identity == "null-tags")) throw new Exception($"Incorrect WhoIs decision for {mode}");
        }
        mode = "admin";
    }

    var start = new ProcessStartInfo(Path.GetFullPath(args[0]))
    {
        RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        Environment =
        {
            ["XUR_MODE"] = "Installed", ["XUR_CONSOLE"] = "stdio", ["XUR_PORT"] = "18811",
            ["XUR_RUN"] = run, ["XUR_STATE"] = state, ["XUR_TAILSCALED_SOCKET"] = daemon,
            ["XUR_TAILSCALE_QUIC_PORT"] = port.ToString(), ["PATH"] = root + ":" + Environment.GetEnvironmentVariable("PATH")
        }
    };
    start.Environment.Remove("LD_LIBRARY_PATH");
    using var manager = Process.Start(start)!;
    var log = new System.Text.StringBuilder();
    var rejected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    manager.ErrorDataReceived += (_, line) =>
    {
        log.AppendLine(line.Data);
        if (line.Data?.Contains("Could not refresh the Tailscale HTTP/3 certificate") == true)
            rejected.TrySetResult();
    };
    manager.BeginErrorReadLine();
    _ = manager.StandardOutput.ReadToEndAsync();
    try
    {
        using var serve = HttpClients.Unix(Path.Combine(run, "serve.sock"), TimeSpan.FromSeconds(3));
        serve.DefaultRequestHeaders.Add("X-Forwarded-Host", "localhost");
        serve.DefaultRequestHeaders.Add("Tailscale-User-Login", admin);
        async Task<bool> Advertised()
        {
            using var response = await serve.GetAsync("/api/page-state/tailscale");
            response.EnsureSuccessStatusCode();
            return response.Headers.TryGetValues("Alt-Svc", out var values) &&
                values.Any(header => header.Contains($"h3=\":{port}\""));
        }
        if (occupied != null)
        {
            var limit = DateTime.UtcNow.AddSeconds(20);
            while (!File.Exists(Path.Combine(run, "serve.sock")) && !manager.HasExited && DateTime.UtcNow < limit)
                await Task.Delay(100);
            if (await Advertised()) throw new Exception("Occupied UDP port was advertised");
            Console.WriteLine("Serve stayed available with the UDP port occupied.");
            return;
        }
        await requested.Task.WaitAsync(TimeSpan.FromSeconds(25));
        if (scenario != "valid")
        {
            await rejected.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (await Advertised()) throw new Exception("Advertised a mismatched Tailscale certificate");
            Console.WriteLine($"Serve stayed available without advertising HTTP/3 ({scenario}).");
            return;
        }
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!await Advertised())
        {
            if (manager.HasExited || DateTime.UtcNow > deadline) throw new Exception("Serve did not advertise HTTP/3");
            await Task.Delay(150);
        }
        serve.DefaultRequestHeaders.Add("Tailscale-Funnel-Request", "?1");
        if (await Advertised()) throw new Exception("Advertised the tailnet endpoint to a Funnel request");
        serve.DefaultRequestHeaders.Remove("Tailscale-Funnel-Request");
        using var client = new HttpClient(new HttpClientHandler
        {
            UseProxy = false, AllowAutoRedirect = false, UseCookies = false,
            ServerCertificateCustomValidationCallback = (_, peer, _, _) => certificate.Equals(peer)
        })
        {
            BaseAddress = new($"https://localhost:{port}"), Timeout = TimeSpan.FromSeconds(8),
            DefaultRequestVersion = HttpVersion.Version30, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact
        };
        // An Alt-Svc client retains the original authority when using the alternate port.
        client.DefaultRequestHeaders.Host = "localhost";
        client.DefaultRequestHeaders.Add("Tailscale-User-Login", admin);
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        async Task Check(string path, int expected, bool post = false)
        {
            using var response = post ? await client.PostAsync(path, null) : await client.GetAsync(path);
            if (response.Headers.Contains("Server")) throw new Exception($"{mode} {path} disclosed the server");
            if (response.Version.Major != 3 || (int)response.StatusCode != expected)
                throw new Exception($"{mode} {path} expected HTTP/3 {expected}, got HTTP/{response.Version} {(int)response.StatusCode}");
        }
        const string page = "/api/page-state/tailscale";
        var beforeLocal = lookups;
        await Check(page, 401);
        if (lookups != beforeLocal) throw new Exception("Local requests must not inherit the appliance owner's identity");
        using var login = await client.PostAsJsonAsync("/api/auth/login", new { username = "xur", password });
        login.EnsureSuccessStatusCode();
        var accessToken = (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString();
        client.DefaultRequestHeaders.Add("Cookie", "xur.session=" + accessToken);
        await Check(page, 200);
        client.DefaultRequestHeaders.Host = "localhost:8443";
        await Check(page, 421);
        client.DefaultRequestHeaders.Host = "localhost";
        await Check("/local/status", 404);
        await Check("/api/profiles", 400, post: true);
        client.DefaultRequestHeaders.Add("Origin", "https://other.example.test");
        await Check(page, 403);
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Remove("Cookie");
        await Check(page, 401);
        using var localCertificate = X509CertificateLoader.LoadPkcs12FromFile(Path.Combine(state, "manager-tls.pfx"), null);
        using var direct = new HttpClient(new HttpClientHandler
        {
            UseProxy = false, UseCookies = false,
            ServerCertificateCustomValidationCallback = (_, peer, _, _) => localCertificate.Equals(peer)
        }) { DefaultRequestVersion = HttpVersion.Version30, DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact };
        direct.DefaultRequestHeaders.Host = "localhost";
        direct.DefaultRequestHeaders.Add("Tailscale-User-Login", admin);
        using var spoof = await direct.GetAsync("https://localhost:19174" + page);
        if (spoof.StatusCode != HttpStatusCode.Unauthorized) throw new Exception("Direct HTTPS accepted Tailscale identity");

        File.WriteAllText(status, """{"BackendState":"NeedsLogin"}""");
        await Advertised(); // Force a status refresh over the trusted socket.
        if (await Advertised()) throw new Exception("HTTP/3 still advertised after logout");
        await Check(page, 421);
        Console.WriteLine("Tailscale HTTPS passed Serve discovery, exact HTTP/3, peer identity, CSRF, origin, private routes and logout.");
    }
    catch
    {
        if (!manager.HasExited) manager.Kill(true);
        await manager.WaitForExitAsync();
        Console.Error.WriteLine(string.Join('\n', log.ToString().Split('\n').TakeLast(22)));
        throw;
    }
    finally
    {
        if (!manager.HasExited) manager.Kill(true);
        await manager.WaitForExitAsync();
    }
}
