using System.Diagnostics;
using System.Text.Json;
using Xur.Domain;
using Xur.IO;

namespace Xur.Control;

public static class TraceEndpoints
{
    sealed class Capture
    {
        public readonly Guid Id = Guid.NewGuid();
        public long Started;
        public readonly List<string> Unavailable = [];
        public ITimer? Expiry;
        public byte[]? Document;
        public object? Summary;
    }

    public static void MapTraceDiagnostics(this WebApplication app, HttpClient agent, HttpClient gateway)
    {
        var collector = OtlpTrace.Endpoint(Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_TRACES_ENDPOINT"),
            Environment.GetEnvironmentVariable("OTEL_EXPORTER_OTLP_ENDPOINT"));
        var peers = new[] { (Name: "agent", Client: agent), (Name: "gateway", Client: gateway) };
        var local = new RequestTrace();
        var gate = new SemaphoreSlim(1, 1);
        Capture? current = null;
        app.Lifetime.ApplicationStopping.Register(() => { local.Dispose(); current?.Expiry?.Dispose(); });

        // Keep these controls outside /api. Only signed-in browser sessions and
        // the trusted tailnet administrator can use them. All POSTs require CSRF.
        var group = app.MapGroup("/diagnostics/traces");
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            if (context.User.Identity?.IsAuthenticated != true || context.Request.Headers.ContainsKey("Authorization"))
                return Results.StatusCode(403);
            await gate.WaitAsync(context.RequestAborted);
            try { return await next(invocation); }
            finally { gate.Release(); }
        });

        async Task<TraceBatch?> Contact(HttpClient client, Guid id, bool start)
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            try
            {
                var action = start ? "start" : "finish";
                using var response = await client.PostAsync($"/diagnostics/traces/{id}/{action}", null, deadline.Token);
                if (!response.IsSuccessStatusCode) return null;
                return start ? new TraceBatch([], 0) : await response.Content.ReadFromJsonAsync<TraceBatch>(deadline.Token);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException)
            { return null; }
        }

        async Task<Dictionary<string, TraceBatch>> Collect(Capture capture, bool start)
        {
            var active = peers.Where(p => !capture.Unavailable.Contains(p.Name)).ToArray();
            var results = await Task.WhenAll(active.Select(p => Contact(p.Client, capture.Id, start)));
            var batches = new Dictionary<string, TraceBatch>();
            for (var i = 0; i < active.Length; i++)
                if (results[i] is { } batch) batches.Add(active[i].Name, batch);
                else capture.Unavailable.Add(active[i].Name);
            return batches;
        }

        async Task Finish(Capture capture)
        {
            if (capture.Document != null) return;
            var control = local.Finish(capture.Id);
            if (control == null) return;
            var batches = await Collect(capture, start: false);
            batches.Add("control", control);
            capture.Document = OtlpTrace.Encode(batches);
            capture.Summary = Summary(batches);
        }

        IResult Status(Capture? capture) => Results.Json(new
        {
            id = capture?.Id,
            collector = collector != null,
            unavailable = capture?.Unavailable,
            expiresInSeconds = capture == null ? 0 :
                Math.Max(0, (int)Math.Ceiling((RequestTrace.Lifetime - Stopwatch.GetElapsedTime(capture.Started)).TotalSeconds)),
            secondsLeft = capture == null || capture.Document != null ? 0 :
                Math.Max(0, (int)Math.Ceiling((RequestTrace.Duration - Stopwatch.GetElapsedTime(capture.Started)).TotalSeconds)),
            summary = capture?.Summary
        });

        group.MapGet("", async () =>
        {
            var capture = current;
            // The listeners stop on their own. Assemble the download on the
            // next visit if the operator left the page during capture.
            if (capture != null && !local.Recording) await Finish(capture);
            return Status(current);
        });
        group.MapPost("/start", async Task<IResult> () =>
        {
            if (current != null) return Results.Conflict();
            var capture = current = new Capture();
            await Collect(capture, start: true);
            capture.Started = Stopwatch.GetTimestamp();
            capture.Expiry = TimeProvider.System.CreateTimer(_ => Interlocked.CompareExchange(ref current, null, capture),
                null, RequestTrace.Lifetime, Timeout.InfiniteTimeSpan);
            local.Start(capture.Id);
            return Status(capture);
        });
        group.MapPost("/{id:guid}/stop", async Task<IResult> (Guid id) =>
        {
            if (current is not { } capture || capture.Id != id) return Results.Conflict();
            await Finish(capture);
            return Status(current);
        });
        group.MapPost("/{id:guid}/clear", (Guid id) =>
        {
            if (current is not { Document: not null } capture || capture.Id != id) return Results.Conflict();
            capture.Expiry?.Dispose();
            current = null;
            return Status(null);
        });
        group.MapGet("/{id:guid}/download", (Guid id) =>
            current is { Document: { } document } capture && capture.Id == id
                ? Results.File(document, "application/json", "xur-traces.otlp.json") : Results.NotFound());
        group.MapPost("/{id:guid}/send", async Task<IResult> (Guid id, CancellationToken stop) =>
        {
            if (collector == null || current is not { Document: { } document } capture || capture.Id != id)
                return Results.Conflict();
            return await OtlpTrace.Send(collector, document, stop);
        });
    }

    static object Summary(Dictionary<string, TraceBatch> batches)
    {
        var spans = batches.SelectMany(pair => pair.Value.Spans.Select(span => (Service: pair.Key, Span: span))).ToArray();
        // An upstream trace can contain several page requests. Follow the
        // parent links so each page gets only its own calls and retry waits.
        var children = spans.ToLookup(item => (item.Span.TraceId, item.Span.ParentSpanId));
        IEnumerable<(string Service, RequestSpan Span)> Descendants(RequestSpan root)
        {
            var pending = new Stack<string>();
            pending.Push(root.SpanId);
            while (pending.TryPop(out var parent))
                foreach (var item in children[(root.TraceId, parent)])
                {
                    yield return item;
                    pending.Push(item.Span.SpanId);
                }
        }
        var slowest = batches["control"].Spans.Where(s => s.Kind == ActivityKind.Server &&
            s.Route?.StartsWith("/_blazor", StringComparison.Ordinal) != true)
            .OrderByDescending(s => s.DurationTicks).Take(8).Select(s =>
            {
                var calls = Descendants(s).ToArray();
                var longest = calls.Where(item => item.Service != "control" && item.Span.Kind == ActivityKind.Server)
                    .OrderByDescending(item => item.Span.DurationTicks).FirstOrDefault();
                var waits = calls.Where(item => item.Span.Name == "HTTP retry wait").ToArray();
                object? Operations(string source)
                {
                    var matching = calls.Where(c => c.Span.Source == source).ToArray();
                    if (matching.Length == 0) return null;
                    var slow = matching.MaxBy(c => c.Span.DurationTicks);
                    return new { count = matching.Length, service = slow.Service, slow.Span.Name,
                        milliseconds = TimeSpan.FromTicks(slow.Span.DurationTicks).TotalMilliseconds };
                }
                return new
                {
                    s.Name, s.StatusCode,
                    commands = Operations(PlatformTrace.Commands),
                    native = Operations(PlatformTrace.NativeCalls),
                    milliseconds = TimeSpan.FromTicks(s.DurationTicks).TotalMilliseconds,
                    dependency = longest.Span == null ? null : $"{longest.Service} {longest.Span.Name}",
                    dependencyMs = TimeSpan.FromTicks(longest.Span?.DurationTicks ?? 0).TotalMilliseconds,
                    retries = waits.Length,
                    retryMs = TimeSpan.FromTicks(waits.Sum(item => item.Span.DurationTicks)).TotalMilliseconds
                };
            }).ToArray();
        return new { count = spans.Length, dropped = batches.Values.Sum(b => b.Dropped), slowest };
    }
}
