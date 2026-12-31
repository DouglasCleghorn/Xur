using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

public static class LinkStreaming
{
    const string Prefix = "Xur link ";
    const string Legacy = "Xur cluster ";
    static bool Tagged(string? name, string prefix) => name != null && name.StartsWith(prefix, StringComparison.Ordinal)
        && Guid.TryParseExact(name[prefix.Length..], "N", out _);
    public static bool Managed(string? name) => Tagged(name, Prefix) || Tagged(name, Legacy);
    static bool Host(Workload w) => w.Recipe.Kind == "Workstation" && w.Moonlight == null;

    public static void Map(WebApplication app, WorkloadRuntime runtime, string stateRoot)
    {
        app.MapGet("/links/desktops", async () =>
        {
            var hosts = runtime.SavedWorkloads().Where(Host);
            return await Task.WhenAll(hosts.Select(async w =>
            {
                var stream = await StationStreaming.Status(w);
                return new LinkDesktop(w.Id, w.Name, stream.Port, stream.State);
            }));
        });
        app.MapPost("/links/approve", async Task<IResult> (LinkApproval request, CancellationToken stop) =>
        {
            if (!ProfilePolicy.EntityIdentifier(request.StationId) || !Guid.TryParseExact(request.Id, "N", out _) ||
                !LinkPeer.PrivateAddress(request.Address) || request.Pin is not {Length:4} || !request.Pin.All(char.IsAsciiDigit))
                return Results.BadRequest();
            try
            {
                var station = request.StationId;
                // Moonlight starts in the client session concurrently with this call.
                // Never select the first item in a global pending list.
                for (int i = 0; i < 40; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    var pending = await runtime.Pairings(station);
                    if (Match(pending, request.Address) is {} id)
                    {
                        if (!ServerLink.Read(stateRoot).Any(l => l.Id == request.Id && l.Peer.Address == request.Address
                            && l.Active(DateTimeOffset.UtcNow) && l.Options.ShareMoonlight)) return Results.StatusCode(403);
                        // The marker is in the root-owned Sunshine directory. Never
                        // inspect clients of an unrelated standalone workstation.
                        await File.WriteAllTextAsync(StationStreaming.LinkMarker(station), "", stop);
                        await runtime.Pair(station, new(id, request.Pin, Prefix + request.Id), linked:true);
                        return Results.Ok();
                    }
                    await Task.Delay(350, stop);
                }
            }
            catch (Exception e) when (Unavailable(e)) { }
            return Results.Conflict();
        });
        _ = Task.Run(() => Reconcile(runtime, stateRoot, app.Lifetime.ApplicationStopping));
    }

    public static string? Match(JsonElement pending, string address)
    {
        var ip = IPAddress.Parse(address);
        var matches = pending.GetProperty("pairings").EnumerateArray()
            .Where(p => IPAddress.TryParse(p.GetProperty("address").GetString(), out var value) &&
                (value.IsIPv4MappedToIPv6 ? value.MapToIPv4() : value).Equals(ip)).ToArray();
        if (matches.Length > 1) throw new InvalidOperationException("Multiple pairing requests from this computer.");
        return matches.Length == 1 ? matches[0].GetProperty("id").GetString() : null;
    }

    static bool Unavailable(Exception e) => e is InvalidOperationException or HttpRequestException or IOException
        or JsonException or KeyNotFoundException or OperationCanceledException;

    public static IEnumerable<string> Removed(JsonElement clients, ServerLink[] links, DateTimeOffset now)
    {
        var allowed = links.Where(l => l.Options.ShareMoonlight && l.Active(now)).Select(l => Prefix + l.Id).ToHashSet();
        foreach (var item in clients.GetProperty("named_certs").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString();
            if (Managed(name) && !allowed.Contains(name!) && Guid.TryParse(item.GetProperty("uuid").GetString(), out var id))
                yield return id.ToString();
        }
    }

    public static async Task Cleanup(string station, string stateRoot, CancellationToken stop)
    {
        if (!StationStreaming.HasManagedPairings(station)) return;
        using var client = StationStreaming.Client(station);
        var clients = await client.GetFromJsonAsync<JsonElement>("api/clients/list", stop);
        foreach (var uuid in Removed(clients, ServerLink.Read(stateRoot), DateTimeOffset.UtcNow))
        {
            using var response = await client.PostAsJsonAsync("api/clients/unpair", new { uuid }, stop);
            response.EnsureSuccessStatusCode();
            if (!(await response.Content.ReadFromJsonAsync<JsonElement>(stop)).GetProperty("status").GetBoolean())
                throw new InvalidOperationException("Could not remove a managed pairing.");
        }
    }

    // Manual pairings survive. Legacy grants have no direct link, so the
    // first sweep on upgrade retires them without contacting a coordinator.
    static async Task Reconcile(WorkloadRuntime runtime, string stateRoot, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                foreach (var w in runtime.SavedWorkloads().Where(Host))
                {
                    if (!StationStreaming.HasManagedPairings(w.Id)) continue;
                    try
                    {
                        if (await SystemServices.Active("xur-stream-" + w.Id + ".service"))
                            await Cleanup(w.Id, stateRoot, stop);
                    }
                    catch (Exception e) when (Unavailable(e))
                    { if (!stop.IsCancellationRequested) Console.Error.WriteLine("Could not check link pairings for " + w.Id + ". Retrying in one minute."); }
                }
            }
            catch (Exception e) when (Unavailable(e))
            { if (!stop.IsCancellationRequested) Console.Error.WriteLine("Could not read workstations. Pairing cleanup will retry in one minute."); }
            await timer.WaitForNextTickAsync(stop);
        }
    }
}
