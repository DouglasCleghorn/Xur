using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

// Only the model field changes between hops. Forward neither client credentials
// nor peer-selected headers, routes, query strings or response redirects.
internal static class ModelRelay
{
    public const int MaxBody = 16 * 1024 * 1024;

    public static async Task<JsonDocument?> Read(HttpContext context)
    {
        using var body = new MemoryStream();
        var buffer = new byte[65536];
        var stop = context.RequestAborted;
        int count;
        while ((count=await context.Request.Body.ReadAsync(buffer,stop))>0)
        {
            if (body.Length+count>MaxBody) { context.Response.StatusCode=413; return null; }
            body.Write(buffer,0,count);
        }
        try
        {
            body.Position=0;
            var doc = await JsonDocument.ParseAsync(body,new(){AllowDuplicateProperties=false},stop);
            if (doc.RootElement.ValueKind==JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("model",out var model) && model.ValueKind==JsonValueKind.String)
                return doc;
            doc.Dispose();
        }
        catch (JsonException) { }
        context.Response.StatusCode=400;
        return null;
    }

    public static HttpContent Body(JsonElement input,string id)
    {
        var stream = new MemoryStream();
        // This is a JSON request body. Avoid expanding non-ASCII prompts to
        // Unicode escapes, which can push an otherwise valid request over the limit.
        using (var writer = new Utf8JsonWriter(stream,new(){Encoder=System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping}))
        {
            writer.WriteStartObject();
            foreach (var field in input.EnumerateObject())
                if (field.NameEquals("model")) writer.WriteString("model",id);
                else field.WriteTo(writer);
            writer.WriteEndObject();
        }
        stream.Position=0;
        return new StreamContent(stream){ Headers={ ContentType=new("application/json") } };
    }

    public static async Task<bool> Send(HttpContext context,HttpClient client,HttpRequestMessage request)
    {
        var stop = context.RequestAborted;
        using var response = await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,stop);
        context.Response.StatusCode=(int)response.StatusCode;
        context.Response.ContentType=response.Content.Headers.ContentType?.MediaType=="text/event-stream"
            ? "text/event-stream" : "application/json";
        await using var source = await response.Content.ReadAsStreamAsync(stop);
        var buffer = new byte[16384];
        int count;
        while ((count=await source.ReadAsync(buffer,stop))>0)
        {
            await context.Response.Body.WriteAsync(buffer.AsMemory(0,count),stop);
            await context.Response.Body.FlushAsync(stop);
        }
        return response.IsSuccessStatusCode;
    }
}

public sealed partial class T3Models
{
    internal async Task Chat(HttpContext context,string? caller=null)
    {
        try
        {
            using var input = await ModelRelay.Read(context);
            if (input==null) return;
            var id = input.RootElement.GetProperty("model").GetString();
            // An incoming link can only consume our own advertised models.
            if (caller==null && remote.FirstOrDefault(m=>m.Model.Id==id) is {} peer)
            {
                using var body = ModelRelay.Body(input.RootElement,peer.RemoteId);
                await links!.Chat(peer.LinkId,context,body);
                if (context.Response.StatusCode is 403 or 503) PeerChanged(peer.LinkId);
                return;
            }
            if (local.FirstOrDefault(m=>m.Model.Id==id) is not {} target)
            { context.Response.StatusCode=503; return; }
            var stop = context.RequestAborted;
            var w = target.Workload;
            var published = await routes(stop);
            if (!Ready(w,await observe(stop),published))
            { Refresh(); context.Response.StatusCode=503; return; }
            var route = published.Single(r=>r.Name==w.Route);
            using var request = new HttpRequestMessage(HttpMethod.Post,Uri.EscapeDataString(w.Route)+"/v1/chat/completions")
                { Content=ModelRelay.Body(input.RootElement,target.ServedId) };
            request.Headers.Add("X-Xur-Expected-Workload",w.Id);
            request.Headers.Add("X-Xur-Expected-Endpoint",route.Endpoint);
            if (caller!=null && links!.Active(caller)?.Options.ShareModels!=true)
            { context.Response.StatusCode=403; return; }
            if (await ModelRelay.Send(context,gateway,request) && caller!=null) links!.ModelUsed(caller);
        }
        catch (Exception e) when (Unavailable(e))
        {
            if (context.Response.HasStarted) context.Abort();
            else context.Response.StatusCode=503;
        }
    }
}
