using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace Xur.Control;

internal sealed record TailnetNode(string Host, string StableId, IPAddress[] Addresses)
{
    public static TailnetNode? FromStatus(JsonElement status, string host)
    {
        if (Uri.CheckHostName(host) != UriHostNameType.Dns ||
            !status.TryGetProperty("Self", out var self) || self.ValueKind != JsonValueKind.Object ||
            !self.TryGetProperty("ID", out var id) || id.ValueKind != JsonValueKind.String ||
            id.GetString() is not { Length: > 0 } stableId ||
            !status.TryGetProperty("CertDomains", out var domains) || domains.ValueKind != JsonValueKind.Array ||
            !domains.EnumerateArray().Any(d => d.ValueKind == JsonValueKind.String && d.GetString() == host) ||
            !status.TryGetProperty("TailscaleIPs", out var ips) || ips.ValueKind != JsonValueKind.Array) return null;

        var addresses = ips.EnumerateArray().Where(ip => ip.ValueKind == JsonValueKind.String)
            .Select(ip => IPAddress.TryParse(ip.GetString(), out var value) ? Normalize(value) : null).OfType<IPAddress>().ToArray();
        return addresses.Length == 0 ? null : new(host, stableId, addresses);
    }

    static IPAddress Normalize(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;

    public bool Matches(string? name, IPAddress? address) =>
        Host.Equals(name, StringComparison.OrdinalIgnoreCase) && address != null && Addresses.Contains(Normalize(address));

    public async Task<bool> IsAdministrator(HttpClient daemon, IPEndPoint peer, string admin, CancellationToken aborted)
    {
        // WhoIs can resolve this machine to its owner. A local process must
        // authenticate separately, even if the owner is the confirmed admin.
        var ip = Normalize(peer.Address);
        if (IPAddress.IsLoopback(ip) || Addresses.Contains(ip)) return false;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(aborted);
            timeout.CancelAfter(TimeSpan.FromSeconds(2));
            var address = Uri.EscapeDataString(new IPEndPoint(ip, peer.Port).ToString());
            using var response = await daemon.GetAsync("/localapi/v0/whois?proto=udp&addr=" + address, timeout.Token);
            if (!response.IsSuccessStatusCode) return false;
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(timeout.Token));
            var root = json.RootElement;
            var node = root.GetProperty("Node");
            // Status Self.ID and WhoIs Node.StableID are the same identifier.
            // Node.ID is a different, numeric identifier. Match only an untagged
            // remote node owning the exact peer address, never a subnet route.
            var prefix = $"{ip}/{(ip.AddressFamily == AddressFamily.InterNetwork ? 32 : 128)}";
            return node.GetProperty("StableID").GetString() is { Length: > 0 } peerId && peerId != StableId &&
                (!node.TryGetProperty("Tags", out var tags) || tags.ValueKind == JsonValueKind.Null || tags.GetArrayLength() == 0) &&
                node.GetProperty("Addresses").EnumerateArray().Any(a => a.GetString() == prefix) &&
                root.GetProperty("UserProfile").GetProperty("LoginName").GetString() == admin;
        }
        catch (Exception error) when (error is HttpRequestException or IOException or OperationCanceledException or JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return false;
        }
    }
}
