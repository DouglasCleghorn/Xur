using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xur.Control;
using Xur.Domain;
using Xur.IO;

static class RequestTraceTests
{
    sealed class Clock : TimeProvider
    {
        readonly Dictionary<TimeSpan, Action> callbacks = [];
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            callbacks[dueTime] = () => callback(state);
            return base.CreateTimer(callback, state, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        public void Fire(TimeSpan dueTime) => callbacks[dueTime]();
    }

    public static async Task Run(Action<bool,string> check)
    {
        var clock = new Clock();
        using var trace = new RequestTrace(clock);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        using var client = Xur.IO.HttpClients.Create(TimeSpan.FromSeconds(10));
        int attempts = 0;
        app.MapGet("/probe/{id}", () => Results.StatusCode(Interlocked.Increment(ref attempts) == 1 ? 503 : 200));
        app.MapGet("/page/{id}", async () =>
        {
            Activity.Current?.SetTag("arbitrary", "private-tag");
            await Processes.Run("/bin/echo", ["private-argument"]);
            await client.GetStringAsync("/probe/private-id?key=private-key");
            return Results.Ok();
        });
        await app.StartAsync();
        client.BaseAddress = new Uri(app.Urls.Single());
        await client.GetStringAsync("/probe/before");
        attempts = 0;
        var id = Guid.NewGuid();
        check(!trace.Recording && trace.Finish(id) == null, "Trace capture defaults to off");
        trace.Start(id);
        using var message = new HttpRequestMessage(HttpMethod.Get, "/page/private-id?token=private-token");
        message.Headers.Add("Cookie", "session=private-cookie");
        using var response = await client.SendAsync(message);
        response.EnsureSuccessStatusCode();
        await app.StopAsync();
        clock.Fire(RequestTrace.Duration);
        check(!trace.Recording && trace.Finish(Guid.NewGuid()) == null, "Capture stops automatically and rejects stale IDs");
        var batch = trace.Finish(id)!;
        var page = batch.Spans.Single(s => s.Route == "/page/{id}");
        var probes = batch.Spans.Where(s => s.Route == "/probe/{id}").ToArray();
        check(probes.Length == 2 && probes.Any(s => s.StatusCode == 503 && s.Failed) &&
            probes.All(p => p.TraceId == page.TraceId && batch.Spans.Any(c =>
                c.Kind == ActivityKind.Client && c.SpanId == p.ParentSpanId && c.ParentSpanId == page.SpanId)),
            "Instrumented client attempts link server spans across HTTP with response status");
        check(batch.Spans.Single(s => s.Name == "HTTP retry wait").ParentSpanId == page.SpanId &&
            batch.Spans.Single(s => s.Name == "Run command").ParentSpanId == page.SpanId,
            "Retry delays and system commands are children of the request");
        var bytes = OtlpTrace.Encode(new Dictionary<string,TraceBatch> { ["control"] = batch });
        using var json = JsonDocument.Parse(bytes);
        var service = json.RootElement.GetProperty("resourceSpans")[0];
        check(service.GetProperty("resource").GetProperty("attributes")[0].GetProperty("value").GetProperty("stringValue").GetString() == "xur-control" &&
            !Encoding.UTF8.GetString(bytes).Contains("private-"), "OTLP excludes raw paths, queries, cookies, arguments and custom tags");

        trace.Start(id);
        await CommandRunner.RunLogged("/bin/sh", ["-c","echo private-output; exit 7"], Stream.Null);
        try { await CommandRunner.Run("/private-missing/tool", []); }
        catch (System.ComponentModel.Win32Exception) { }
        using (var parent = RequestTrace.Source.StartActivity("Background job"))
        {
            using var child = PlatformTrace.Start(new ProcessStartInfo("/bin/sh")
                { UseShellExecute=false, ArgumentList={"-c","exit 0"} });
            check(Activity.Current==parent,"A streaming command restores the caller's active span");
            await child.WaitForExitAsync();
            using var db = new NativeSqlite(":memory:");
            db.Query("select ?", "private-sql");
        }
        using (var noisy = new ActivityListener
        {
            ShouldListenTo = source => source.Name == PlatformTrace.NativeCalls,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = _ => Marshal.SetLastPInvokeError(13)
        })
        {
            ActivitySource.AddActivityListener(noisy);
            check(Xur.Util.Linux.Inspect("/private-missing/file")==null,"Native trace callbacks preserve errno");
        }
        var background = trace.Finish(id)!;
        var job = background.Spans.Single(s=>s.Name=="Background job");
        check(background.Spans.Any(s=>s.Name=="sh" && s.Failed && s.ParentSpanId=="") &&
            background.Spans.Any(s=>s.Name=="Run command" && s.Failed) &&
            background.Spans.Any(s=>s.Name=="sh" && s.ParentSpanId==job.SpanId && !s.Failed) &&
            background.Spans.Any(s=>s.Name=="libsqlite3.sqlite3_step" && s.ParentSpanId==job.SpanId) &&
            background.Spans.Any(s=>s.Name=="libc.statx") && !JsonSerializer.Serialize(background).Contains("private-"),
            "Background commands, launch failures and native operations are traced without arguments, results or SQL");

        trace.Start(id);
        for (var i = 0; i < RequestTrace.Capacity; i++) Xur.Util.Linux.EffectiveUser();
        RequestTrace.Source.StartActivity("After native burst")?.Dispose();
        var burst = trace.Finish(id)!;
        check(burst.Dropped==RequestTrace.Capacity/4 && burst.Spans.Last().Name=="After native burst",
            "Native call bursts reserve space for their enclosing spans");

        trace.Start(id);
        using (new Activity("parent").Start())
            for (var i = 0; i <= RequestTrace.Capacity; i++) RequestTrace.Source.StartActivity("Test")?.Dispose();
        check(trace.Finish(id) is { Dropped: 1, Spans.Length: RequestTrace.Capacity }, "Debug span storage is bounded and reports drops");
        trace.Start(id);
        clock.Fire(RequestTrace.Lifetime);
        check(!trace.Recording && trace.Finish(id) == null, "Uncollected debug spans expire");
        check(OtlpTrace.Endpoint(null,"http://localhost:4318/otel/")?.AbsolutePath == "/otel/v1/traces" &&
            OtlpTrace.Endpoint("https://host/custom","http://localhost")?.AbsolutePath == "/custom" &&
            OtlpTrace.Endpoint("https://user:password@host",null) == null && OtlpTrace.Endpoint("file:///tmp",null) == null,
            "OTLP accepts only HTTP destinations and prioritizes the explicit traces endpoint");
    }
}
