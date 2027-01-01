using System.Security.Cryptography;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public sealed class LinkEndpoints(LinkRegistry registry, HttpClient agent, T3Models? models = null)
{
    // Terminate all requests on the machine TLS identity here. Even a linked
    // machine cannot use this connection to reach the browser or admin APIs.
    public void UseProtocol(WebApplication app, Func<bool> configured)
    {
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            bool machine = context.Features.Get<LinkTransport.MachineConnection>() != null;
            bool chat = request.Path == LinkTransport.ChatPath;
            if (!machine && request.Path != LinkTransport.Path && !chat) { await next(); return; }
            context.Response.Headers.CacheControl = "no-store";
            var ip = context.Connection.RemoteIpAddress;
            if (ip?.IsIPv4MappedToIPv6 == true) ip = ip.MapToIPv4();
            if (!machine || request.Path != LinkTransport.Path && !chat || !configured() || !request.IsHttps ||
                context.Features.Get<EndpointIdentity>() != null || context.Connection.ClientCertificate is not {} certificate ||
                !LinkPeer.PrivateAddress(ip?.ToString()) || !HttpMethods.IsPost(request.Method) ||
                !request.HasJsonContentType() || request.ContentLength is not > 0 || request.ContentLength > (chat ? ModelRelay.MaxBody : 4096) ||
                request.Headers.ContainsKey("Origin") || request.Headers.ContainsKey("Cookie") ||
                request.Headers.ContainsKey("Authorization"))
            { context.Response.StatusCode = 403; return; }
            IResult result;
            try
            {
                var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                if (chat)
                {
                    var id = request.Headers[LinkTransport.LinkHeader].ToString();
                    if (models==null || !Guid.TryParseExact(id,"N",out _) || registry.Active(id) is not {} link ||
                        !link.Options.ShareModels || link.Peer.Address!=ip!.ToString() || link.Peer.Certificate!=fingerprint)
                    { context.Response.StatusCode=403; return; }
                    await models.Chat(context,link.Id);
                    return;
                }
                var call = await request.ReadFromJsonAsync<LinkRequest>(context.RequestAborted);
                result = call == null ? Results.BadRequest() : await Handle(call, ip!.ToString(),fingerprint,context.RequestAborted);
            }
            catch (Exception e) when (e is JsonException or BadHttpRequestException) { result = Results.BadRequest(); }
            catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException or InvalidOperationException)
            { result = Results.Conflict(); }
            if (context.Response.HasStarted) context.Abort();
            else await result.ExecuteAsync(context);
        });
    }

    async Task<IResult> Handle(LinkRequest call, string address, string fingerprint, CancellationToken stop)
    {
        if (!Guid.TryParseExact(call.Id, "N", out _)) return Results.BadRequest();
        if (call.Action == "redeem")
            return registry.Redeem(call, address, fingerprint) is {} offer ? Results.Json(offer) : Results.StatusCode(403);
        if (call.Action == "confirm")
            return registry.Confirm(call.Id, address, fingerprint) ? Results.Json(true) : Results.StatusCode(403);

        var link = registry.Active(call.Id);
        if (link == null) return Results.StatusCode(410);
        if (link.Peer.Address != address || link.Peer.Certificate != fingerprint) return Results.StatusCode(403);
        switch (call.Action)
        {
            case "status": return Results.Json(true);
            case "models" when models!=null && link.Options.ShareModels:
                return Results.Json(models.Shared);
            case "models-changed" when models!=null:
                models.PeerChanged(link.Id);
                return Results.Json(true);
            case "revoke":
                registry.Remove(link.Id);
                return Results.Json(true);
            case "inventory":
                return Results.Json(new LinkInventory(link.Options.ShareMoonlight,
                    link.Options.ShareMoonlight ? await Desktops(stop) : [], link.Options.ShareModels));
            case "pair" when link.Options.ShareMoonlight && ValidPair(call.StationId, call.Pin):
                // Use the authenticated socket address, never a forwarded client address.
                using (var approval = await agent.PostAsJsonAsync("/links/approve",
                    new LinkApproval(link.Id, call.StationId!, call.Pin!, address), stop))
                    return approval.IsSuccessStatusCode ? Results.Json(true) : Results.Conflict();
            case "started" when link.Options.ShareMoonlight && ProfilePolicy.EntityIdentifier(call.StationId):
                if (!(await Desktops(stop)).Any(d => d.Id == call.StationId && d.State == "Ready")) return Results.Conflict();
                registry.Used(link.Id, serving:true);
                return Results.Json(true);
            default: return Results.StatusCode(403);
        }
    }

    async Task<LinkDesktop[]> Desktops(CancellationToken stop) =>
        await agent.GetFromJsonAsync<LinkDesktop[]>("/links/desktops", stop) ?? [];

    static bool ValidPair(string? station, string? pin) => ProfilePolicy.EntityIdentifier(station) &&
        pin is {Length:4} && pin.All(char.IsAsciiDigit);

    // The agent uses control.sock. Keep the private key and all link writes
    // here, and resolve only the selected peer on a launch.
    public void MapLocal(WebApplication app)
    {
        app.MapPost("/local/links/{action}", async Task<IResult>(string action, LinkTarget target, CancellationToken stop) =>
        {
            if (!ProfilePolicy.EntityIdentifier(target.StationId) || registry.Active(target.Id) is not {} link)
                return Results.StatusCode(403);
            try
            {
                switch (action)
                {
                    case "resolve":
                        var inventory = await registry.Inventory(link, stop);
                        var desktop = inventory.Desktops.SingleOrDefault(d => d.Id == target.StationId && d.State == "Ready");
                        if (desktop == null || !inventory.ShareMoonlight) return Results.Conflict();
                        return Results.Json(new LinkDestination(link.Peer.Address, desktop.Port));
                    case "pair" when ValidPair(target.StationId, target.Pin):
                        return await registry.Request<bool>(link, "pair", stop, target.StationId, target.Pin)
                            ? Results.Ok() : Results.Conflict();
                    case "started":
                        if (!await registry.Request<bool>(link, "started", stop, target.StationId)) return Results.Conflict();
                        registry.Used(link.Id, serving:false);
                        return Results.Ok();
                    default: return Results.BadRequest();
                }
            }
            catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException)
            { return Results.Conflict(); }
        });
    }

    static LinkPolicy Options(IFormCollection form)
    {
        var value = form["months"].ToString();
        int months = value == "" ? 3 : int.TryParse(value, out var count) ? count : -1;
        return new(form["moonlight"] == "true", months, form["models"] == "true");
    }

    public void MapManagement(WebApplication app)
    {
        app.MapGet("/api/links", async (CancellationToken stop) => new { servers = await registry.Directory(stop) });
        app.MapPost("/links/invite", async Task<IResult>(HttpContext context) =>
        {
            var form = await context.Request.ReadFormAsync();
            try { return Results.Json(new { invitation = registry.Invite(form["address"].ToString(), Options(form)) }); }
            catch (InvalidOperationException e) { return Results.BadRequest(new {error = e.Message}); }
        });
        app.MapPost("/links/manage", async Task<IResult>(HttpContext context) =>
        {
            var form = await context.Request.ReadFormAsync();
            var id = form["id"].ToString();
            var retry = form["action"] == "connect" ? "/links?mode=connect&error=" : "/links?error=";
            try
            {
                switch (form["action"].ToString())
                {
                    case "connect":
                        await registry.Connect(form["invitation"].ToString(), Options(form), context.RequestAborted);
                        break;
                    case "edit":
                        registry.Edit(id, Options(form));
                        break;
                    case "revoke":
                        await registry.Revoke(id);
                        break;
                    default: return Results.BadRequest();
                }
                return Results.Redirect("/links");
            }
            catch (InvalidOperationException e) { return Results.Redirect(retry + Uri.EscapeDataString(e.Message)); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or JsonException)
            { return Results.Redirect(retry + Uri.EscapeDataString("Could not save the link. Check both servers and TCP port 8443. Use a fresh invitation when linking.")); }
        });
    }
}
