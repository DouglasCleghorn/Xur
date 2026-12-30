using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Agent;

public static class ClusterStreaming
{
    const string Prefix = "Xur cluster ";
    public static bool Managed(string? name) => name != null && name.StartsWith(Prefix, StringComparison.Ordinal)
        && Guid.TryParseExact(name[Prefix.Length..], "N", out _);
    static bool Host(Workload w) => w.Recipe.Kind == "Workstation" && w.Moonlight == null;

    public static void Map(WebApplication app, WorkloadRuntime runtime, string stateRoot)
    {
        app.MapGet("/cluster/desktops", async () =>
        {
            var hosts = runtime.SavedWorkloads().Where(Host);
            return await Task.WhenAll(hosts.Select(async w =>
            {
                var stream = await StationStreaming.Status(w);
                return new ClusterDesktop(w.Id, w.Name, stream.Port, stream.State);
            }));
        });
        app.MapPost("/cluster/approve", async Task<IResult> (ClusterRequest request, CancellationToken stop) =>
        {
            if (!ProfilePolicy.EntityIdentifier(request.StationId) || !Guid.TryParseExact(request.NodeId, "N", out _) ||
                !ClusterNode.PrivateAddress(request.Address) || request.Pin is not {Length:4} || !request.Pin.All(char.IsAsciiDigit))
                return Results.BadRequest();
            try
            {
                var station = request.StationId!;
                // Moonlight starts in the client session concurrently with this call.
                // Never select the first item in a global pending list.
                for (int i = 0; i < 40; i++)
                {
                    stop.ThrowIfCancellationRequested();
                    var pending = await runtime.Pairings(station);
                    if (Match(pending, request.Address!) is {} id)
                    {
                        // The marker is in the root-owned Sunshine directory. Never
                        // inspect clients of an unrelated standalone workstation.
                        await File.WriteAllTextAsync(StationStreaming.ClusterMarker(station), "", stop);
                        await runtime.Pair(station, new(id, request.Pin, Prefix + request.NodeId), cluster:true);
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

    public static IEnumerable<string> Removed(JsonElement clients, string[] members)
    {
        foreach (var item in clients.GetProperty("named_certs").EnumerateArray())
        {
            var name = item.GetProperty("name").GetString();
            if (Managed(name) && !members.Contains(name![Prefix.Length..]) &&
                Guid.TryParse(item.GetProperty("uuid").GetString(), out var id))
                yield return id.ToString();
        }
    }

    // A Sunshine pairing survives the Xur session. Sweep only cluster-created
    // identities and retain existing pairings during a coordinator outage.
    static async Task Reconcile(WorkloadRuntime runtime, string stateRoot, CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        while (!stop.IsCancellationRequested)
        {
            try
            {
                var hosts = runtime.SavedWorkloads().Where(w => Host(w) && File.Exists(StationStreaming.ClusterMarker(w.Id))).ToArray();
                if (hosts.Length > 0)
                {
                    var cluster = ClusterMembership.Read(stateRoot);
                    string[] members = [];
                    if (cluster != null)
                    {
                        try { members = await cluster.Request<string[]>(new("members"), stop); }
                        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Forbidden) { }
                    }
                    foreach (var w in hosts)
                    {
                        try
                        {
                            if (!await SystemServices.Active("xur-stream-" + w.Id + ".service")) continue;
                            using var client = StationStreaming.Client(w.Id);
                            var clients = await client.GetFromJsonAsync<JsonElement>("api/clients/list", stop);
                            foreach (var uuid in Removed(clients, members))
                            {
                                using var response = await client.PostAsJsonAsync("api/clients/unpair", new { uuid }, stop);
                                response.EnsureSuccessStatusCode();
                                if (!(await response.Content.ReadFromJsonAsync<JsonElement>(stop)).GetProperty("status").GetBoolean())
                                    throw new InvalidOperationException("Sunshine could not remove a cluster pairing.");
                            }
                        }
                        catch (Exception e) when (Unavailable(e))
                        { if (!stop.IsCancellationRequested) Console.Error.WriteLine("Could not reconcile cluster pairings for " + w.Id + ". Retrying in one minute."); }
                    }
                }
            }
            catch (Exception e) when (Unavailable(e))
            { if (!stop.IsCancellationRequested) Console.Error.WriteLine("Cluster membership is unavailable. Pairing cleanup will retry in one minute."); }
            await timer.WaitForNextTickAsync(stop);
        }
    }
}
