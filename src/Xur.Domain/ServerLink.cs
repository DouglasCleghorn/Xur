using System.Net;
using System.Text.Json;

namespace Xur.Domain;

public sealed record LinkPeer(string Name, string Address, string Certificate)
{
    public static bool PrivateAddress(string? address)
    {
        if (!IPAddress.TryParse(address, out var ip) || ip.ToString() != address) return false;
        var bytes = ip.GetAddressBytes();
        return bytes is [10, _, _, _] or [172, >= 16 and <= 31, _, _] or [192, 168, _, _]
            or [100, >= 64 and <= 127, _, _] || bytes is { Length: 16 } and [0xfc or 0xfd, ..] && !address.Contains('%');
    }

    public bool Valid() => !string.IsNullOrWhiteSpace(Name) && Name.Length <= 80 && !Name.Any(char.IsControl) &&
        PrivateAddress(Address) && Certificate is {Length:64} && Certificate.All(char.IsAsciiHexDigit);
}

// Each end owns its grants and can impose an earlier deadline. A peer cannot
// select our profile IDs or change what we share with it.
public sealed record LinkPolicy(bool ShareMoonlight = false, int Months = 3, bool ShareModels = false)
{
    public bool Valid() => Months is 0 or 1 or 3 or 6 or 12;
}

public sealed record ServerLink(string Id, string RemoteId, LinkPeer Peer, LinkPolicy Options,
    DateTimeOffset Created, DateTimeOffset? LastUsed = null)
{
    public DateTimeOffset? Expires() => Options.Months == 0 ? null : (LastUsed ?? Created).AddMonths(Options.Months);
    public bool Active(DateTimeOffset now) => Options.Valid() && !(Expires() <= now);

    // Control is the sole writer. The agent reads an atomic snapshot to check
    // grants before approval and retire managed Sunshine pairings even offline.
    public static ServerLink[] Read(string root)
    {
        try
        {
            return JsonSerializer.Deserialize<ServerLink[]>(File.ReadAllText(Path.Combine(root, "links.json")))
                ?? throw new JsonException();
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
    }
}

public sealed record LinkDesktop(string Id, string Name, int Port, string State);
public sealed record LinkTarget(string Id, string StationId, string? Pin = null);
public sealed record LinkApproval(string Id, string StationId, string Pin, string Address);
public sealed record LinkDestination(string Host, int Port);
