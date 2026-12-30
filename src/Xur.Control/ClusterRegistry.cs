using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

// Control is the sole writer. A node without Members is a participant and
// cannot issue invites or attest to another node's address.
public sealed class ClusterRegistry(string root, string name, string certificate, TimeProvider? time = null,
    ClusterTransport? transport = null, Func<string[]>? localAddresses = null)
{
    readonly object gate = new();
    readonly TimeProvider clock = time ?? TimeProvider.System;
    (string Key, DateTimeOffset Until)? invitation;
    bool joining;
    public ClusterMembership? Current => ClusterMembership.Read(root);
    public string LocalName => name;
    public string[] Addresses() => localAddresses?.Invoke() ?? NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address.ToString())
        .Where(ClusterNode.PrivateAddress).Distinct().OrderBy(a => a.Contains(':')).ToArray();
    public ClusterTransport Transport { get; } = transport ?? ClusterTransport.Default;
    static string Secret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
    static ClusterMember Member(ClusterNode node) => new(node, Secret(), Secret());
    static bool Same(string actual, string expected) => actual.Length == 64 &&
        CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(actual), Encoding.UTF8.GetBytes(expected));

    void Save(ClusterMembership? value)
    {
        var path = Path.Combine(root, "cluster.json");
        if (value == null) { File.Delete(path); return; }
        var temp = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            using (var stream = new FileStream(temp, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            {
                JsonSerializer.Serialize(stream, value);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    public void Create(string address)
    {
        lock (gate)
        {
            if (Current != null || joining) throw new InvalidOperationException("This server already belongs to a cluster.");
            var node = new ClusterNode(Guid.NewGuid().ToString("N"), name, address, certificate);
            if (!node.Valid() || !Addresses().Contains(address)) throw new InvalidOperationException("Select a private LAN or Tailscale address on this server.");
            var local = Member(node);
            Save(new(node, local, [local]));
        }
    }

    public string Invite()
    {
        lock (gate)
        {
            var cluster = Current;
            if (cluster?.Members == null) throw new InvalidOperationException("Create invitations on the coordinator.");
            var key = Secret();
            invitation = (key, clock.GetUtcNow().AddMinutes(10));
            return "xur1." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(cluster.Coordinator)) + "." + key;
        }
    }

    public ClusterMember? Redeem(string key, string address, string? peerName, string? fingerprint)
    {
        lock (gate)
        {
            if (invitation is not {} invite || invite.Until <= clock.GetUtcNow() || !Same(key, invite.Key)) return null;
            var cluster = Current;
            if (cluster?.Members == null) return null;
            var node = new ClusterNode(Guid.NewGuid().ToString("N"), peerName ?? "", address, fingerprint ?? "");
            if (!node.Valid() || cluster.Members.Length >= 32 ||
                cluster.Members.Any(m => m.Node.Address == address || m.Node.Certificate == fingerprint)) return null;
            var member = Member(node);
            Save(cluster with { Members = [..cluster.Members, member] });
            invitation = null;
            return member;
        }
    }

    public async Task Join(string code, CancellationToken stop)
    {
        var parts = code.Trim().Split('.');
        if (code.Length > 1024 || parts.Length != 3 || parts[0] != "xur1" ||
            parts[2].Length != 64 || !parts[2].All(char.IsAsciiHexDigit)) throw InvalidCode();
        ClusterNode? coordinator;
        try { coordinator = JsonSerializer.Deserialize<ClusterNode>(Convert.FromBase64String(parts[1])); }
        catch (Exception e) when (e is FormatException or JsonException) { throw InvalidCode(); }
        if (coordinator == null || !coordinator.Valid() || coordinator.Certificate == certificate) throw InvalidCode();
        lock (gate)
        {
            if (Current != null || joining) throw new InvalidOperationException("This server already belongs to a cluster.");
            joining = true;
        }
        try
        {
            var local = await Transport.Send<ClusterMember>(coordinator, parts[2],
                new("join", Name:name, Certificate:certificate), stop);
            if (local.Node == null || !local.Node.Valid() || local.Node.Certificate != certificate ||
                local.Node.Id == coordinator.Id || local.Key is not {Length:64} || local.CallbackKey is not {Length:64} ||
                !local.Key.All(char.IsAsciiHexDigit) || !local.CallbackKey.All(char.IsAsciiHexDigit)) throw InvalidCode();
            if (!Addresses().Contains(local.Node.Address))
            {
                // The coordinator saw an address belonging to a proxy or NAT.
                // Undo this enrollment before it can become a stale entry.
                await Transport.Send<bool>(coordinator, local.Key, new("leave"), stop);
                throw new InvalidOperationException("Use a direct private network between both servers, then create a new invitation.");
            }
            lock (gate) Save(new(coordinator, local));
        }
        finally { lock (gate) joining = false; }
        static InvalidOperationException InvalidCode() => new("Paste a valid invitation from another Xur server you own.");
    }

    public static ClusterMember? Authenticate(ClusterMembership cluster, string address, string key) =>
        cluster.Members?.SingleOrDefault(m => m.Node.Address == address && Same(key, m.Key));

    public static bool FromCoordinator(ClusterMembership cluster, string address, string key) =>
        cluster.Coordinator.Address == address && Same(key, cluster.Local.CallbackKey);

    public void Remove(string id)
    {
        lock (gate)
        {
            var cluster = Current;
            if (cluster?.Members == null || id == cluster.Local.Node.Id || !cluster.Members.Any(m => m.Node.Id == id))
                throw new InvalidOperationException("Select a member on the coordinator.");
            Save(cluster with { Members = cluster.Members.Where(m => m.Node.Id != id).ToArray() });
            invitation = null;
        }
    }

    public void Disconnect(string id)
    {
        lock (gate)
        {
            var cluster = Current;
            if (cluster == null || cluster.Local.Node.Id != id || cluster.Members is {Length: >1})
                throw new InvalidOperationException("Remove the other servers first.");
            Save(null);
            invitation = null;
        }
    }
}
