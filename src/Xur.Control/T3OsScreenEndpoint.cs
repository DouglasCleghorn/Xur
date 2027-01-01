using Xur.Domain;

namespace Xur.Control;

public static class T3OsScreenEndpoint
{
    public static void Map(WebApplication app, HttpClient agent)
    {
        // Use the manager's normal CSRF-checked POST. Never grant screen
        // access to a key or bootstrap token.
        app.MapPost("/api/t3os/screens", async Task<IResult> (HttpContext context, T3OsScreenRequest request) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            if (!context.Request.IsHttps || context.User.Identity?.IsAuthenticated != true ||
                context.Request.Headers.ContainsKey("Authorization") || context.Items.ContainsKey("apiKey"))
                return Results.StatusCode(403);
            if (!request.Valid()) return Results.BadRequest();
            var stop = context.RequestAborted;
            using var query = new HttpRequestMessage(HttpMethod.Post, "/t3os/screens") { Content = JsonContent.Create(request) };
            using var response = await agent.SendAsync(query, HttpCompletionOption.ResponseHeadersRead, stop);
            if ((int)response.StatusCode is not (200 or 409)) return Results.StatusCode(502);
            context.Response.StatusCode = (int)response.StatusCode;
            context.Response.ContentType = "application/json";
            await response.Content.CopyToAsync(context.Response.Body, stop);
            return Results.Empty;
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(4096));
    }
}
