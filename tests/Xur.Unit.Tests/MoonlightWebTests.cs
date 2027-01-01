using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static class MoonlightWebTests
{
    sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> handle) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromResult(handle(request));
    }

    static HttpResponseMessage Json(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };
    static HttpResponseMessage Lines(string value) => new(HttpStatusCode.OK) { Content = new StringContent(value) };

    public static async Task Run(Action<bool, string> check)
    {
        const string pairing = "12345678901234567890123456789012";
        bool paired = false;
        int approvals = 0, requests = 0;
        int port = 48189;
        object Host() => new { host_id = 71, paired = paired ? "Paired" : "NotPaired", address = "127.0.0.1", http_port = port };
        using var client = new HttpClient(new Handler(request =>
        {
            var path = request.RequestUri!.PathAndQuery;
            switch (request.Method.Method + " " + path)
            {
                case "GET /hosts":
                    return Lines(paired ? "{\"hosts\":[{\"host_id\":71}]}\n{\"host_id\":71}\n" : "{\"hosts\":[]}\n");
                case "GET /host?host_id=71": return Json(new {host = Host()});
                case "POST /host":
                    var add = request.Content!.ReadFromJsonAsync<JsonElement>().Result;
                    check(add.GetProperty("address").GetString() == "127.0.0.1" && add.GetProperty("http_port").GetInt32() == 48189,
                        "Adds only the selected workstation's local Sunshine port");
                    return Json(new { host = Host() });
                case "POST /pair":
                    requests++;
                    return Lines("{\"Pin\":\"0007\"}\n{\"Paired\":{\"host_id\":71}}\n");
                case "GET /apps?host_id=71":
                    return Json(new { apps = new[] { new { title = "Other", app_id = 1 }, new { title = "Desktop", app_id = 91 } } });
                default: throw new Exception("Unexpected Moonlight API " + path);
            }
        })) { BaseAddress = new Uri("https://test.invalid/") };
        Task<JsonElement> Pending() => Task.FromResult(JsonSerializer.SerializeToElement(new
        {
            pairings = requests == 0 ? [new {address = "192.0.2.1", id = "unrelated"}] :
                new[] { new {address = "::ffff:127.0.0.1", id = pairing}, new {address = "192.0.2.1", id = "unrelated"} }
        }));
        Task Approve(StationPairRequest pin)
        {
            approvals++;
            check(pin.PairingId == pairing && pin.Pin == "0007", "Pairs precisely the new local request and preserves leading zeros");
            paired = true;
            return Task.CompletedTask;
        }
        for (int i = 0; i < 2; i++)
            check(await MoonlightWeb.Desktop(client, 48189, Pending, Approve, default) == (71u, 91u), "Uses the host and Desktop IDs returned by Moonlight Web");
        check(approvals == 1 && requests == 1, "Reuses a paired browser bridge");
        port = 47989;
        try { await MoonlightWeb.Desktop(client, 48189, Pending, Approve, default); throw new Exception("Wrong port accepted"); }
        catch (InvalidOperationException e) when (e.Message.Contains("does not match")) { }
        port = 48189;
        paired = false;
        try { await MoonlightWeb.Desktop(client, 48189, Pending, Approve, default); throw new Exception("Existing pairing accepted"); }
        catch (InvalidOperationException e) when (e.Message.Contains("existing local pairing")) { }
        check(approvals == 1 && requests == 1, "Rejects a stale port and an unrelated pending local pairing");
        var config = JsonElement.Parse(MoonlightWeb.Configuration(new(31000, "private", "test"), "/credentials", "/private"));
        var server = config.GetProperty("web_server");
        check(server.GetProperty("bind_address").GetString() == "127.0.0.1:31000" &&
              !server.GetProperty("first_login_create_admin").GetBoolean() &&
              config.GetProperty("webrtc").GetProperty("ice_servers").GetArrayLength() == 0,
              "The private server has no remote listener, public ICE or first-login admin");
        using var broken = new HttpClient(new Handler(_ => Lines("corrupted")));
        try
        {
            await new MoonlightRelease("test", new string('0',64)).Extract(broken, ".build/moonlight-invalid", false, default);
            throw new Exception("Checksum not enforced");
        }
        catch (InvalidDataException e) when (e.Message.Contains("checksum")) { }
        await Relay(check);
    }

    static async Task Relay(Action<bool, string> check)
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var cert = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        WebApplication Build()
        {
            var b = WebApplication.CreateBuilder();
            b.Logging.ClearProviders();
            b.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0, listen => listen.UseHttps(cert)));
            b.Services.AddAntiforgery();
            var app = b.Build();
            app.UseWebSockets();
            return app;
        }
        await using var bridge = Build();
        bool local = false;
        bridge.MapGet("/api/host/stream/web_socket", async (HttpContext ctx) =>
        {
            local = ctx.Request.Headers["x-private-header"] == "xur" && !ctx.Request.Headers.ContainsKey("Cookie");
            using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
            var bytes = new byte[256];
            var frame = await ws.ReceiveAsync(bytes, stop.Token);
            await ws.SendAsync(bytes.AsMemory(0,frame.Count), frame.MessageType, true, stop.Token);
            await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Done", stop.Token);
        });
        await bridge.StartAsync(stop.Token);
        int launches = 0;
        using var agent = new HttpClient(new Handler(request =>
        {
            if (request.RequestUri!.AbsolutePath != "/workstations/w1/desktop") throw new Exception("Wrong desktop");
            launches++;
            return Json(new MoonlightWebSession("Lab", 4, 7, new(new Uri(bridge.Urls.Single()).Port, "x-private-header",
                cert.GetCertHashString(HashAlgorithmName.SHA256))));
        })) { BaseAddress = new Uri("http://agent.invalid/") };
        await using var manager = Build();
        manager.UseBrowserOrigin();
        manager.Use((ctx,next) =>
        {
            ctx.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Name, "manager")],"test"));
            return next();
        });
        DesktopViewer.Map(manager, agent);
        await manager.StartAsync(stop.Token);
        var origin = manager.Urls.Single();
        using var http = new HttpClient(new HttpClientHandler
        {
            UseProxy = false, ServerCertificateCustomValidationCallback = (_, c, _, _) => c?.Thumbprint == cert.Thumbprint
        }) { BaseAddress = new Uri(origin) };
        const string path = "/workstations/w1/desktop";
        using var guest = await http.GetAsync(path, stop.Token);
        check(guest.IsSuccessStatusCode && launches == 0, "Opening the viewer page alone never pairs or starts a stream");
        http.DefaultRequestHeaders.Authorization = new("Bearer","test");
        using var blocked = await http.PostAsync(path + "/prepare", null, stop.Token);
        check(blocked.StatusCode == HttpStatusCode.Forbidden && launches == 0, "Bearer access cannot prepare a browser desktop");
        http.DefaultRequestHeaders.Authorization = null;
        using var response = await http.PostAsync(path + "/prepare", null, stop.Token);
        var text = await response.Content.ReadAsStringAsync(stop.Token);
        check(response.IsSuccessStatusCode && !text.Contains("private-header") && !text.Contains("certificateHash") &&
            !text.Contains("endpoint"), "Stream preparation withholds loopback credentials");
        var ticket = JsonElement.Parse(text).GetProperty("ticket").GetString();
        var route = $"{path}/{ticket}/api/host/stream/web_socket";
        async Task<ClientWebSocket> Connect(string from)
        {
            var ws = new ClientWebSocket();
            ws.Options.Proxy = null;
            ws.Options.RemoteCertificateValidationCallback = (_, c, _, _) => c?.GetCertHashString() == cert.Thumbprint;
            ws.Options.SetRequestHeader("Origin", from);
            ws.Options.SetRequestHeader("Cookie", "xur.session=fixture");
            try { await ws.ConnectAsync(new Uri(origin.Replace("https:", "wss:") + route), stop.Token); return ws; }
            catch { ws.Dispose(); throw; }
        }
        try { using var other = await Connect("https://foreign.invalid"); throw new Exception("Cross-origin stream accepted"); }
        catch (WebSocketException) { }
        using var viewer = await Connect(origin);
        byte[] packet = [1, 2, 0, 4];
        await viewer.SendAsync(packet, WebSocketMessageType.Binary, true, stop.Token);
        var reply = new byte[256];
        var received = await viewer.ReceiveAsync(reply, stop.Token);
        check(local && received.MessageType == WebSocketMessageType.Binary && packet.SequenceEqual(reply.Take(received.Count)),
            "Only a same-origin viewer can relay binary frames and the manager cookie stays local");
        try { using var replay = await Connect(origin); throw new Exception("Reused ticket accepted"); }
        catch (WebSocketException) { }
        using var admin = await http.GetAsync($"{path}/{ticket}/api/hosts", stop.Token);
        check(admin.StatusCode == HttpStatusCode.NotFound && launches == 1, "One-use stream tickets provide no access to Moonlight management");
    }
}
