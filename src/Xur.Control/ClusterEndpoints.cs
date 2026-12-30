using System.Net;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

public sealed class ClusterEndpoints(ClusterRegistry registry, HttpClient agent)
{
    const string Scheme = "XurCluster ";

    // This branch terminates here. A machine credential cannot become a web
    // session, reach an administrator route, or supply forwarded IP headers.
    public void UseProtocol(WebApplication app, Func<bool> configured)
    {
        app.Use(async (context, next) =>
        {
            var request = context.Request;
            if (request.Path != ClusterTransport.Path) { await next(); return; }
            context.Response.Headers.CacheControl = "no-store";
            var header = request.Headers.Authorization.ToString();
            var address = context.Connection.RemoteIpAddress;
            if (address?.IsIPv4MappedToIPv6 == true) address = address.MapToIPv4();
            if (!configured() || !request.IsHttps || context.Features.Get<EndpointIdentity>() != null ||
                !ClusterNode.PrivateAddress(address?.ToString()) || !HttpMethods.IsPost(request.Method) ||
                !request.HasJsonContentType() || request.ContentLength is not (> 0 and <= 4096) ||
                request.Headers.ContainsKey("Origin") || request.Headers.ContainsKey("Cookie") ||
                header.Length != Scheme.Length + 64 || !header.StartsWith(Scheme, StringComparison.Ordinal))
            { context.Response.StatusCode = 403; return; }

            IResult result;
            try
            {
                var call = await request.ReadFromJsonAsync<ClusterRequest>(context.RequestAborted);
                result = call == null ? Results.BadRequest() :
                    await Handle(call, address!.ToString(), header[Scheme.Length..], context.RequestAborted);
            }
            catch (Exception e) when (e is JsonException or BadHttpRequestException) { result = Results.BadRequest(); }
            catch (Exception e) when (e is IOException or HttpRequestException or OperationCanceledException or InvalidOperationException)
            { result = Results.Conflict(); }
            await result.ExecuteAsync(context);
        });
    }

    public async Task<IResult> Handle(ClusterRequest call, string address, string key, CancellationToken stop)
    {
        var cluster = registry.Current;
        if (cluster == null) return Results.StatusCode(403);
        if (call.Action == "join")
        {
            var member = registry.Redeem(key, address, call.Name, call.Certificate);
            return member == null ? Results.StatusCode(403) : Results.Json(member);
        }
        if (call.Action is "inventory" or "approve")
        {
            if (!ClusterRegistry.FromCoordinator(cluster, address, key)) return Results.StatusCode(403);
            if (call.Action == "inventory")
                return Results.Json(await agent.GetFromJsonAsync<ClusterDesktop[]>("/cluster/desktops", stop) ?? []);
            if (!ValidPair(call) || !ClusterNode.PrivateAddress(call.Address) || call.NodeId == cluster.Local.Node.Id)
                return Results.BadRequest();
            using var approval = await agent.PostAsJsonAsync("/cluster/approve", call, stop);
            return approval.IsSuccessStatusCode ? Results.Json(true) : Results.Conflict();
        }

        var sender = ClusterRegistry.Authenticate(cluster, address, key);
        if (sender == null || cluster.Members == null) return Results.StatusCode(403);
        switch (call.Action)
        {
            case "members":
                return Results.Json(cluster.Members.Select(m => m.Node.Id).ToArray());
            case "directory":
                var servers = cluster.Members.Where(m => call.NodeId == null || call.NodeId == m.Node.Id);
                return Results.Json(await Task.WhenAll(servers.Select(m => Inventory(m, stop))));
            case "pair" when ValidPair(call) && call.NodeId != sender.Node.Id:
                var target = cluster.Members.SingleOrDefault(m => m.Node.Id == call.NodeId);
                if (target == null) return Results.NotFound();
                // Only the authenticated socket determines which pending request can be approved.
                var command = new ClusterRequest("approve", sender.Node.Id, call.StationId, call.Pin, address);
                return Results.Json(await registry.Transport.Send<bool>(target.Node, target.CallbackKey, command, stop));
            case "leave" when sender.Node.Id != cluster.Coordinator.Id:
                registry.Remove(sender.Node.Id);
                return Results.Json(true);
            default: return Results.BadRequest();
        }
    }

    static bool ValidPair(ClusterRequest call) => Guid.TryParseExact(call.NodeId, "N", out _) &&
        ProfilePolicy.EntityIdentifier(call.StationId) && call.Pin is {Length:4} && call.Pin.All(char.IsAsciiDigit);

    async Task<ClusterServer> Inventory(ClusterMember member, CancellationToken stop)
    {
        var node = member.Node;
        try
        {
            var desktops = await registry.Transport.Send<ClusterDesktop[]>(node, member.CallbackKey, new("inventory"), stop);
            if (desktops.Length > 32 || desktops.Any(d => d == null || !ProfilePolicy.EntityIdentifier(d.Id) ||
                d.Port is < 1024 or > 65514 || d.Name is not {Length: >0 and <=80})) throw new JsonException();
            return new(node.Id, node.Name, node.Address, true, desktops);
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException)
        { return new(node.Id, node.Name, node.Address, false, []); }
    }

    public void MapManagement(WebApplication app)
    {
        app.MapGet("/api/cluster", async Task<IResult> (CancellationToken stop) =>
        {
            var cluster = registry.Current;
            if (cluster == null) return Results.Json(new { servers = Array.Empty<ClusterServer>() });
            try
            {
                var servers = await cluster.Request<ClusterServer[]>(new("directory"), stop, registry.Transport);
                return Results.Json(new { local = cluster.Local.Node.Id, servers });
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or IOException or JsonException)
            { return Results.Conflict(new { error = "Could not contact the cluster coordinator. Check its address and membership." }); }
        });
        app.MapPost("/cluster/invite", () =>
        {
            try { return Results.Json(new { invitation = registry.Invite() }); }
            catch (InvalidOperationException e) { return Results.Conflict(new { error = e.Message }); }
        });
        app.MapPost("/cluster/manage", async Task<IResult> (HttpContext context) =>
        {
            var form = await context.Request.ReadFormAsync();
            var id = form["id"].ToString();
            try
            {
                switch (form["action"].ToString())
                {
                    case "create":
                        registry.Create(form["address"].ToString());
                        break;
                    case "join":
                        await registry.Join(form["invitation"].ToString(), context.RequestAborted);
                        break;
                    case "remove":
                        registry.Remove(id);
                        break;
                    case "leave":
                        var current = registry.Current;
                        if (current == null || current.Local.Node.Id != id) throw new InvalidOperationException("Reload Cluster before leaving.");
                        if (current.Members == null)
                        {
                            try { await current.Request<bool>(new("leave"), context.RequestAborted, registry.Transport); }
                            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Forbidden) { }
                        }
                        registry.Disconnect(id);
                        break;
                    case "forget":
                        if (registry.Current?.Members != null) throw new InvalidOperationException("Remove members on the coordinator.");
                        registry.Disconnect(id);
                        break;
                    default: return Results.BadRequest();
                }
                return Results.Redirect("/cluster");
            }
            catch (InvalidOperationException e) { return Results.Redirect("/cluster?error=" + Uri.EscapeDataString(e.Message)); }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException)
            { return Results.Redirect("/cluster?error=" + Uri.EscapeDataString("Check the coordinator address, HTTPS access and invitation. Use a new invitation if it has expired.")); }
        });
    }
}
