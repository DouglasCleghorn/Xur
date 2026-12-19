using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

// One OTLP/HTTP JSON ExportTraceServiceRequest for both download and export.
// Build it from the allowlisted fields in RequestSpan, never Activity.Tags.
public static class OtlpTrace
{
    static object Text(string key, string value) => new { key, value = new { stringValue = value } };
    static IEnumerable<object> Attributes(RequestSpan span)
    {
        if (span.Method != null) yield return Text("http.request.method", span.Method);
        if (span.Route != null) yield return Text("http.route", span.Route);
        if (span.StatusCode is int code)
            yield return new { key = "http.response.status_code", value = new { intValue = code.ToString(CultureInfo.InvariantCulture) } };
    }

    static string UnixNano(long ticks) =>
        ((ticks - DateTime.UnixEpoch.Ticks) * 100).ToString(CultureInfo.InvariantCulture);

    public static byte[] Encode(IReadOnlyDictionary<string, TraceBatch> services) =>
        JsonSerializer.SerializeToUtf8Bytes(new
        {
            resourceSpans = services.Select(pair => new
            {
                resource = new { attributes = new[] { Text("service.name", "xur-" + pair.Key) } },
                scopeSpans = pair.Value.Spans.GroupBy(s => s.Source).Select(scope => new
                {
                    scope = new { name = scope.Key },
                    spans = scope.Select(s => new
                    {
                        s.TraceId, s.SpanId, s.ParentSpanId, s.Name,
                        kind = (int)s.Kind + 1,
                        startTimeUnixNano = UnixNano(s.StartTicks),
                        endTimeUnixNano = UnixNano(s.StartTicks + s.DurationTicks),
                        attributes = Attributes(s),
                        status = new { code = s.Failed ? 2 : 0 }
                    })
                })
            })
        }, JsonSerializerOptions.Web);

    // Configuration is local to the manager service. No browser-supplied URL,
    // forwarded credentials, redirects or automatic replays of the upload.
    public static Uri? Endpoint(string? traces, string? common)
    {
        var specific = !string.IsNullOrWhiteSpace(traces);
        if (!Uri.TryCreate(specific ? traces : common, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 ||
            uri.Query.Length != 0 || uri.Fragment.Length != 0) return null;
        return specific ? uri : new Uri(uri.AbsoluteUri.TrimEnd('/') + "/v1/traces");
    }

    public static async Task<IResult> Send(Uri endpoint, byte[] document, CancellationToken stop)
    {
        using var client = new HttpClient(new SocketsHttpHandler
        {
            UseCookies = false, AllowAutoRedirect = false, UseProxy = false, ActivityHeadersPropagator = null
        }) { Timeout = TimeSpan.FromSeconds(10), MaxResponseContentBufferSize = 64 * 1024 };
        using var body = new ByteArrayContent(document);
        body.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        try
        {
            using var response = await client.PostAsync(endpoint, body, stop);
            if (response.StatusCode == HttpStatusCode.OK)
            {
                using var result = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(stop));
                if (result.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (result.RootElement.TryGetProperty("partialSuccess", out var partial) &&
                        partial.ValueKind == JsonValueKind.Object &&
                        (partial.TryGetProperty("rejectedSpans", out var count) && count.ToString() != "0" ||
                         partial.TryGetProperty("errorMessage", out var message) && message.ToString().Length > 0))
                        return Results.Json(new { error = "The collector reported a partial success. Check its logs before resending." }, statusCode: 502);
                    return Results.NoContent();
                }
            }
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException) { }
        return Results.Json(new { error = "The collector did not confirm receipt. The local download is still available." }, statusCode: 502);
    }
}
