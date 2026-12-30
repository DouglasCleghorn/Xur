using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;

namespace Xur.Domain;

public sealed record ClusterNode(string Id, string Name, string Address, string Certificate)
{
    public static bool PrivateAddress(string? address)
    {
        if (!IPAddress.TryParse(address, out var ip) || ip.ToString() != address) return false;
        var bytes = ip.GetAddressBytes();
        return bytes is [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _]
            or [100, >= 64 and <= 127, _, _] || bytes is { Length: 16 } and [0xfc or 0xfd, ..] && !address.Contains('%');
    }

    public bool Valid() => Guid.TryParseExact(Id, "N", out _) && Name is {Length: >0 and <= 80} &&
        !Name.Any(char.IsControl) && PrivateAddress(Address) && Certificate is {Length:64} && Certificate.All(char.IsAsciiHexDigit);
}

// These records are local to the services. Only a joining node receives its
// own credentials. Neither the directory nor a saved profile contains them.
public sealed record ClusterMember(ClusterNode Node, string Key, string CallbackKey);
public sealed record ClusterMembership(ClusterNode Coordinator, ClusterMember Local, ClusterMember[]? Members = null)
{
    public static ClusterMembership? Read(string root)
    {
        var path = Path.Combine(root, "cluster.json");
        try { return JsonSerializer.Deserialize<ClusterMembership>(File.ReadAllText(path)) ?? throw new JsonException(); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    public Task<T> Request<T>(ClusterRequest request, CancellationToken stop = default, ClusterTransport? transport = null) =>
        (transport ?? ClusterTransport.Default).Send<T>(Coordinator, Local.Key, request, stop);

    public async Task<MoonlightSettings> Resolve(MoonlightSettings settings, CancellationToken stop = default, ClusterTransport? transport = null)
    {
        settings.Validate();
        if (settings.NodeId == null || settings.NodeId == Local.Node.Id)
            throw new InvalidOperationException("Select another Xur server for the stream.");
        var directory = await Request<ClusterServer[]>(new("directory", settings.NodeId), stop, transport);
        var server = directory.SingleOrDefault(s => s.Id == settings.NodeId && s.Online);
        var desktop = server?.Desktops.SingleOrDefault(s => s.Id == settings.StationId && s.State == "Ready");
        if (server == null || desktop == null || !ClusterNode.PrivateAddress(server.Address))
            throw new InvalidOperationException("The cluster desktop is unavailable. Check Cluster and load the remote workstation.");
        var result = settings with { Host = server.Address, Port = desktop.Port, NodeId = null, StationId = null };
        result.Validate();
        return result;
    }
}

public sealed record ClusterDesktop(string Id, string Name, int Port, string State);
public sealed record ClusterServer(string Id, string Name, string Address, bool Online, ClusterDesktop[] Desktops);
public sealed record ClusterRequest(string Action, string? NodeId = null, string? StationId = null,
    string? Pin = null, string? Address = null, string? Name = null, string? Certificate = null);

public class ClusterTransport(Func<SocketsHttpConnectionContext, CancellationToken, ValueTask<Stream>>? connect = null)
{
    public const string Path = "/cluster/v1";
    public static ClusterTransport Default { get; } = new();
    // A single, bounded HTTPS request. No DNS, proxies, redirects, cookies or
    // automatic retries of an invitation or PIN submission.
    public virtual async Task<T> Send<T>(ClusterNode node, string key, ClusterRequest request, CancellationToken stop)
    {
        if (!node.Valid()) throw new InvalidOperationException("Invalid Xur cluster server.");
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseProxy = false, UseCookies = false,
            ConnectCallback = connect,
            SslOptions = new() { RemoteCertificateValidationCallback = (_, cert, _, _) =>
                cert?.GetCertHashString(HashAlgorithmName.SHA256) == node.Certificate }
        };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new UriBuilder("https", node.Address, 8443).Uri,
            MaxResponseContentBufferSize = 512 * 1024,
            Timeout = TimeSpan.FromSeconds(request.Action switch { "inventory" => 5, "approve" or "pair" => 45, _ => 12 })
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("XurCluster", key);
        using var body = JsonContent.Create(request);
        await body.LoadIntoBufferAsync(4096, stop);
        using var response = await client.PostAsync(Path, body, stop);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<T>(stop) ?? throw new JsonException("Empty cluster response.");
    }
}
