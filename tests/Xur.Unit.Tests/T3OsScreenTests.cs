using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using Xur.Agent;
using Xur.Control;
using Xur.Domain;

static class T3OsScreenTests
{
    static MemoryStream Frames(object[] headers, params byte[] pixels)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(headers);
        byte[] length = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, data.Length);
        return new MemoryStream([..length, ..data, ..pixels]);
    }

    static readonly T3OsScreenRequest Selection = new(new() { [99] = null, [101] = null }, 101);

    public static async Task Run(Action<bool, string> check)
    {
        var args = T3OsMachine.ScreenArguments("verified-id");
        check(args.Take(3).SequenceEqual(["exec", "-i", "--user=1000:1000"]) &&
            args[^6..^1].SequenceEqual(["verified-id", "/usr/bin/python3", "-I", "-u", "-c"]) &&
            args[^1].Contains("/tmp/t3os-spaces") && !args.Any(a => a.Contains("vnc-password")),
            "The bundled screen reader runs in the verified guest as its desktop user");
        check(Selection.Valid() && new T3OsScreenRequest(new() { [140] = new string('a',24) }, null).Valid()
            && !new T3OsScreenRequest(null!, null).Valid()
            && !new T3OsScreenRequest(new() { [100] = null }, null).Valid()
            && !new T3OsScreenRequest(new() { [141] = null }, null).Valid()
            && !new T3OsScreenRequest(new() { [99] = "bad version" }, null).Valid()
            && !new T3OsScreenRequest(new(), 99).Valid()
            && !new T3OsScreenRequest(Enumerable.Range(101,13).ToDictionary(n => n, n => (string?)null), null).Valid(),
            "Preview requests bound visible displays, version strings and focus");
        var main = new { display = 99, name = "ignored", size = 0 };
        var agent = new { display = 101, name = "Task", size = 5 };
        byte[] jpeg = [0xff,0xd8,42,0xff,0xd9];
        var batch = await T3OsScreens.ReadFrames(Frames([main, agent], jpeg), Selection, default);
        check(batch is [{ Name: "Main desktop", Image: null }, { Display: 101, Name: "Task", Version.Length: 24 }] &&
            batch[1].Image!.SequenceEqual(jpeg), "One missing screen does not block a healthy one");
        var repeat = new T3OsScreenRequest(new() { [101] = batch[1].Version }, 101);
        var next = await T3OsScreens.ReadFrames(Frames([main, agent], jpeg), repeat, default);
        check(next[1].Version == batch[1].Version && next[1].Image == null,
            "Unchanged previews keep their version and skip the image payload");

        async Task Reject(Stream frame)
        {
            try { await T3OsScreens.ReadFrames(frame, Selection, default); }
            catch (Exception e) when (e is InvalidDataException or EndOfStreamException or JsonException) { return; }
            throw new Exception("Accepted malformed or unsolicited t3os screen");
        }
        await Reject(new MemoryStream([0x7f, 0xff, 0xff, 0xff]));
        await Reject(Frames([agent], jpeg));
        await Reject(Frames([main, main]));
        await Reject(Frames([main, main with { display = 100 }]));
        await Reject(Frames([main, agent with { display = 102 }], jpeg));
        await Reject(Frames([main with { size = 600001 }]));
        await Reject(Frames([main, agent with { size = 2000001 }]));
        await Reject(Frames([main, agent], jpeg[..^1]));
        await Reject(Frames([main, agent], new byte[5]));
        check(true, "Guest metadata, lengths, image envelopes and display selection are checked");
        await Endpoint(check);
    }

    sealed class Agent : HttpMessageHandler
    {
        public int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            if (request.Method != HttpMethod.Post || request.RequestUri!.AbsolutePath != "/t3os/screens" ||
                request.Headers.Authorization != null || request.Headers.Contains("Cookie") ||
                await request.Content!.ReadFromJsonAsync<T3OsScreenRequest>(stop) is not { Focus: 101 } selection || !selection.Valid())
                throw new Exception("Unexpected request to t3os");
            Calls++;
            return new(HttpStatusCode.OK) { Content = JsonContent.Create<T3OsScreen[]>([new(99,"Main desktop",null,null)]) };
        }
    }

    static async Task Endpoint(Action<bool,string> check)
    {
        var agent = new Agent();
        using var local = new HttpClient(agent) { BaseAddress = new("http://agent.invalid") };
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        await using var manager = builder.Build();
        manager.Use((context,next) =>
        {
            if (!context.Request.Headers.ContainsKey("Plain")) context.Request.Scheme = "https";
            if (!context.Request.Headers.ContainsKey("Anonymous"))
                context.User = new ClaimsPrincipal(new ClaimsIdentity("test"));
            if (context.Request.Headers.ContainsKey("Key")) context.Items["apiKey"] = true;
            return next();
        });
        manager.UseBrowserOrigin();
        T3OsScreenEndpoint.Map(manager, local);
        await manager.StartAsync();
        using var client = new HttpClient(new HttpClientHandler { UseProxy = false }) { BaseAddress = new(manager.Urls.Single()) };
        const string path = "/api/t3os/screens";
        foreach (var (name, value) in new[] { ("Plain","1"), ("Anonymous","1"), ("Key","1"),
            ("Authorization","Bearer test"), ("Origin","https://elsewhere.invalid") })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(Selection) };
            request.Headers.Add(name, value);
            using var blocked = await client.SendAsync(request);
            check(blocked.StatusCode == HttpStatusCode.Forbidden && agent.Calls == 0, "Screen access denied for " + name);
        }
        using var invalid = await client.PostAsJsonAsync(path, new T3OsScreenRequest(new() { [0] = null }, null));
        check(invalid.StatusCode == HttpStatusCode.BadRequest && agent.Calls == 0, "Never forward unsupported display IDs");
        client.DefaultRequestHeaders.Add("Cookie", "xur.session=fixture");
        using var response = await client.PostAsJsonAsync(path, Selection);
        check(response.IsSuccessStatusCode && response.Headers.CacheControl is { Private: true, NoStore: true }
            && await response.Content.ReadFromJsonAsync<T3OsScreen[]>() is [{ Display: 99 }] && agent.Calls == 1,
            "Only the manager browser can retrieve a private, non-cacheable preview");
    }
}
