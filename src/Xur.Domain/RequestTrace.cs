using System.Diagnostics;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Xur.IO;

namespace Xur.Domain;

// Copy only the fields we export. A live Activity can hold raw URLs, baggage,
// exception details and references to the whole request.
public sealed record RequestSpan(string TraceId, string SpanId, string ParentSpanId, string Source,
    string Name, ActivityKind Kind, long StartTicks, long DurationTicks, bool Failed,
    string? Method, string? Route, int? StatusCode);

public sealed record TraceBatch(RequestSpan[] Spans, int Dropped);

public sealed class RequestTrace(TimeProvider? clock = null) : IDisposable
{
    public static readonly ActivitySource Source = new("Xur");
    public static readonly TimeSpan Duration = TimeSpan.FromMinutes(1);
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(10);
    public const int Capacity = 2048;

    readonly TimeProvider time = clock ?? TimeProvider.System;
    readonly object gate = new();
    readonly List<RequestSpan> spans = [];
    ActivityListener? listener;
    ITimer? stop, expire;
    Guid? current;
    int dropped, nativeCount;

    public bool Recording { get { lock (gate) return listener != null; } }

    public void Start(Guid id)
    {
        lock (gate)
        {
            Clear();
            current = id;
            var started = time.GetUtcNow().UtcDateTime;
            listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name is "Microsoft.AspNetCore" or "System.Net.Http" or "Xur" or
                    "Xur.IO.HttpRetryHandler" or PlatformTrace.Commands or PlatformTrace.NativeCalls,
                Sample = (ref ActivityCreationOptions<ActivityContext> options) =>
                    options.Kind == ActivityKind.Server || options.Parent != default ||
                    options.Source.Name is "Xur" or PlatformTrace.Commands or PlatformTrace.NativeCalls
                        ? ActivitySamplingResult.AllDataAndRecorded : ActivitySamplingResult.None,
                ActivityStopped = activity =>
                {
                    // The host may already have open connections from before
                    // capture, including long-lived Blazor circuits.
                    if (activity.StartTimeUtc >= started) Record(id, activity);
                }
            };
            ActivitySource.AddActivityListener(listener);
            // Each service stops independently, even if the manager restarts.
            stop = time.CreateTimer(_ => { lock (gate) if (current == id) Stop(); }, null, Duration, Timeout.InfiniteTimeSpan);
            expire = time.CreateTimer(_ => { lock (gate) if (current == id) Clear(); }, null, Lifetime, Timeout.InfiniteTimeSpan);
        }
    }

    void Record(Guid id, Activity activity)
    {
        if (activity.IdFormat != ActivityIdFormat.W3C) return;
        var http = activity.Kind is ActivityKind.Server or ActivityKind.Client;
        if (!http && activity.Source.Name is not ("Xur" or "Xur.IO.HttpRetryHandler" or PlatformTrace.Commands or PlatformTrace.NativeCalls)) return;
        var route = activity.Kind == ActivityKind.Server && activity.GetTagItem("http.route") is string {Length: > 0 and <= 512} template
            ? template : null;
        if (route?.StartsWith("/diagnostics/traces", StringComparison.Ordinal) == true) return;
        var method = activity.GetTagItem("http.request.method") as string;
        if (method is not ("GET" or "POST" or "PUT" or "DELETE" or "PATCH" or "HEAD" or "OPTIONS" or "CONNECT" or "TRACE"))
            method = http ? "OTHER" : null;
        var name = activity.Kind switch
        {
            ActivityKind.Server => $"{method} {route ?? "(unmatched)"}",
            ActivityKind.Client => method!,
            _ => activity.OperationName
        };
        lock (gate)
        {
            if (current != id || listener == null) return;
            if (spans.Count >= Capacity) { dropped++; return; }
            // Keep room for enclosing HTTP requests and commands during large directory walks.
            if (activity.Source.Name == PlatformTrace.NativeCalls && nativeCount++ >= Capacity * 3 / 4)
            { dropped++; return; }
            spans.Add(new(activity.TraceId.ToHexString(), activity.SpanId.ToHexString(),
                activity.ParentSpanId == default ? "" : activity.ParentSpanId.ToHexString(),
                activity.Source.Name, name, activity.Kind, activity.StartTimeUtc.Ticks, activity.Duration.Ticks,
                activity.Status == ActivityStatusCode.Error, method, route, activity.GetTagItem("http.response.status_code") as int?));
        }
    }

    public TraceBatch? Finish(Guid id)
    {
        lock (gate)
        {
            if (current != id) return null;
            var result = new TraceBatch(spans.ToArray(), dropped);
            Clear();
            return result;
        }
    }

    void Stop()
    {
        stop?.Dispose();
        listener?.Dispose();
        listener = null;
    }

    void Clear()
    {
        Stop();
        expire?.Dispose();
        current = null;
        spans.Clear();
        dropped = nativeCount = 0;
    }

    public void Dispose() { lock (gate) Clear(); }

    // Only the agent's private listener and the gateway admin socket participate.
    public static void MapPrivateEndpoints(WebApplication app, Func<HttpContext, bool> allowed)
    {
        var capture = new RequestTrace();
        app.Lifetime.ApplicationStopping.Register(capture.Dispose);
        app.MapPost("/diagnostics/traces/{id:guid}/start", (HttpContext context, Guid id) =>
        {
            if (!allowed(context)) return Results.NotFound();
            capture.Start(id);
            return Results.NoContent();
        });
        app.MapPost("/diagnostics/traces/{id:guid}/finish", (HttpContext context, Guid id) =>
            allowed(context) && capture.Finish(id) is { } result ? Results.Json(result) : Results.NotFound());
    }
}
