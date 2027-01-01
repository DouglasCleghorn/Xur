using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Caching.Memory;
using Xur.Domain;

namespace Xur.Control;

internal sealed class DesktopSocket;

public static class DesktopViewer
{
    // Moonlight Web's browser client needs only a role, an authentication
    // check and a single stream. Do not proxy the upstream management API.
    public static void Map(WebApplication app, HttpClient agent)
    {
        var pending = new MemoryCache(new MemoryCacheOptions { SizeLimit = 128 });
        app.Lifetime.ApplicationStopped.Register(pending.Dispose);
        var group = app.MapGroup("/workstations/{id}/desktop");
        group.AddEndpointFilter(async (invocation, next) =>
        {
            var ctx = invocation.HttpContext;
            if (!ctx.Request.IsHttps || ctx.User.Identity?.IsAuthenticated != true ||
                ctx.Request.Headers.ContainsKey("Authorization") || ctx.Items.ContainsKey("apiKey"))
                return Results.StatusCode(403);
            if (!ProfilePolicy.EntityIdentifier(ctx.Request.RouteValues["id"] as string)) return Results.NotFound();
            return await next(invocation);
        });

        group.MapGet("", (HttpContext ctx, IAntiforgery csrf) =>
        {
            var token = csrf.GetAndStoreTokens(ctx).RequestToken!;
            ctx.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self' 'wasm-unsafe-eval'; " +
                "style-src 'self' 'unsafe-inline'; img-src 'self' data: blob:; worker-src 'self' blob:; " +
                "media-src 'self' blob:; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            ctx.Response.Headers["Cross-Origin-Opener-Policy"] = "same-origin";
            ctx.Response.Headers["Cross-Origin-Embedder-Policy"] = "require-corp";
            ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
            return Results.Content(Page(token, ctx.Request.Headers["Sec-Fetch-Site"] == "same-origin"), "text/html");
        });
        group.MapPost("/prepare", async Task<IResult> (string id, CancellationToken stop) =>
        {
            using var response = await agent.PostAsync($"/workstations/{id}/desktop", null, stop);
            if (!response.IsSuccessStatusCode)
                return Results.Content(await response.Content.ReadAsStringAsync(stop), "application/json", statusCode: (int)response.StatusCode);
            var session = await response.Content.ReadFromJsonAsync<MoonlightWebSession>(stop);
            if (session == null) return Results.StatusCode(502);
            var ticket = Guid.NewGuid().ToString("N");
            pending.Set((id, ticket), session.Endpoint, new MemoryCacheEntryOptions
            {
                AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2), Size = 1
            });
            return Results.Json(new { session.Name, session.HostId, session.AppId, ticket });
        });
        group.MapGet("/{ticket}/", () => Results.Redirect("/workstations"));
        group.MapGet("/{ticket}/api/authenticate", () => Results.NoContent());
        group.MapGet("/{ticket}/api/role", () => Results.Json(new { role = new
        {
            default_settings = new { mouseMode = "follow", enterFullscreenOnStreamStart = false },
            permissions = new { allow_transport_webrtc = false, allow_transport_websockets = true }
        }}));
        group.MapMethods("/{ticket}/api/host/stream/web_socket", ["GET", "CONNECT"],
            async Task<IResult> (HttpContext ctx, string id, string ticket) =>
        {
            if (!ctx.WebSockets.IsWebSocketRequest || string.IsNullOrEmpty(ctx.Request.Headers.Origin) ||
                !BrowserSecurity.SameOrigin(ctx.Request)) return Results.StatusCode(403);
            MoonlightWebEndpoint? endpoint;
            lock (pending)
            {
                if (!pending.TryGetValue((id, ticket), out endpoint) || endpoint == null) return Results.NotFound();
                pending.Remove((id, ticket));
            }
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, app.Lifetime.ApplicationStopping);
            using var upstream = new ClientWebSocket();
            upstream.Options.Proxy = null;
            upstream.Options.RemoteCertificateValidationCallback = (_, cert, _, _) =>
                cert?.GetCertHashString(HashAlgorithmName.SHA256) == endpoint.CertificateHash;
            upstream.Options.SetRequestHeader(endpoint.Header, "xur");
            try
            {
                var address = new Uri($"wss://127.0.0.1:{endpoint.Port}/api/host/stream/web_socket");
                lifetime.CancelAfter(TimeSpan.FromSeconds(10));
                await upstream.ConnectAsync(address, lifetime.Token);
                lifetime.CancelAfter(Timeout.InfiniteTimeSpan);
                using var downstream = await ctx.WebSockets.AcceptWebSocketAsync();
                await WebSocketRelay.Run(downstream, upstream, lifetime);
            }
            catch (Exception e) when (e is WebSocketException or IOException or OperationCanceledException)
            {
                if (!ctx.Response.HasStarted) return Results.StatusCode(502);
            }
            return Results.Empty;
        }).WithMetadata(new DesktopSocket());
    }

    // Only a same-origin launch starts a session automatically. A bookmark or
    // external link requires a deliberate click before the CSRF-protected POST.
    public static string Page(string token, bool start) => $$"""
        <!doctype html>
        <html lang="en" class="stream notranslate">
        <head>
          <meta charset="utf-8">
          <meta name="viewport" content="width=device-width, initial-scale=1, interactive-widget=overlays-content">
          <meta name="request-token" content="{{HtmlEncoder.Default.Encode(token)}}">
          <title>Open desktop · Moonlight Web</title>
          <link rel="icon" href="/icons/xur-icon.svg">
          <link rel="stylesheet" href="/moonlight-web.css">
          <script src="/moonlight-web.js" defer></script>
        </head>
        <body class="stream">
          <main id="launch">
            <h1>Moonlight Web</h1>
            <p role="status">Open this workstation in your browser.</p>
            <button type="button" {{(start ? "hidden" : "")}}>Open desktop</button>
            <a href="/workstations">Workstations</a>
          </main>
          <div id="modal-overlay" class="modal-background modal-disabled"><div id="modal-parent" class="modal-content"></div></div>
          <div id="sidebar-root" class="sidebar-overlay prevent-start-transition" hidden>
            <div class="sidebar-background prevent-start-transition">
              <button id="sidebar-button" class="sidebar-button"><span class="sidebar-button-image prevent-start-transition"></span></button>
              <div id="sidebar-parent" class="sidebar-content"></div>
            </div>
          </div>
          <div id="notification-list"></div>
          <div id="input" tabindex="0"></div>
          <div id="root"></div>
        </body>
        </html>
        """;
}
