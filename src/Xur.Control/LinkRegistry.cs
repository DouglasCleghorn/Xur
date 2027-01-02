using System.Net;
using System.Net.NetworkInformation;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xur.Domain;

namespace Xur.Control;

// There is no global directory. All IDs used by local profiles are generated
// here. The corresponding remote ID only travels over the pinned connection.
public sealed class LinkRegistry(string root, string name, LinkTransport transport,
    TimeProvider? time = null, Func<string[]>? localAddresses = null)
{
    readonly object gate = new();
    readonly TimeProvider clock = time ?? TimeProvider.System;
    sealed record Invitation(string Secret, DateTimeOffset Until, LinkPolicy Options);
    Invitation? invitation;
    (ServerLink Link, DateTimeOffset Until)? pending;
    string? connecting;
    public string LocalName => name;
    public event Action? LinksChanged;
    public DateTimeOffset Now => clock.GetUtcNow();
    public ServerLink[] Links => ServerLink.Read(root);
    public bool LegacyMembership => File.Exists(Path.Combine(root, "cluster.json"));
    public string[] Addresses() => localAddresses?.Invoke() ?? NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address.ToString())
        .Where(LinkPeer.PrivateAddress).Distinct().OrderBy(a => a.Contains(':')).ToArray();

    static string NewId() => Guid.NewGuid().ToString("N");
    static bool ValidSecret(string? value) => value is {Length:64} && value.All(char.IsAsciiHexDigit);
    static InvalidOperationException InvalidCode() => new("Paste a current invitation from another Xur server you own.");

    void Save(ServerLink[] links)
    {
        var path = Path.Combine(root, "links.json");
        var temp = path + "." + NewId();
        try
        {
            using (var stream = new FileStream(temp, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite }))
            {
                JsonSerializer.Serialize(stream, links);
                stream.Flush(true);
            }
            File.Move(temp, path, true);
        }
        finally { File.Delete(temp); }
    }

    void CheckPeer(LinkPeer peer)
    {
        if (!peer.Valid() || peer.Certificate == transport.Fingerprint || Addresses().Contains(peer.Address))
            throw InvalidCode();
        var active = Links.Where(link => link.Active(Now)).ToArray();
        if (active.Any(l => l.Peer.Certificate == peer.Certificate || l.Peer.Address == peer.Address))
            throw new InvalidOperationException("This server is already linked. Edit or remove the existing link first.");
        if (active.Length >= 32) throw new InvalidOperationException("Remove a link before adding another server.");
    }

    // Keep an expired entry visible until the owner removes or replaces it.
    // The replacement always has a fresh ID, leaving old profile targets inert.
    void Add(ServerLink link)
    {
        CheckPeer(link.Peer);
        Save([..Links.Where(l => l.Peer.Certificate != link.Peer.Certificate), link]);
        LinksChanged?.Invoke();
    }

    public string Invite(string address, LinkPolicy options)
    {
        var peer = new LinkPeer(name, address, transport.Fingerprint);
        if (!peer.Valid() || !Addresses().Contains(address) || !options.Valid())
            throw new InvalidOperationException("Select a private LAN or Tailscale address on this server and a valid expiry.");
        lock (gate)
        {
            pending = null;
            invitation = new(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32)), Now.AddMinutes(10), options);
            return "xurlink1." + Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(peer)) + "." + invitation.Secret;
        }
    }

    // Burn the invitation on redemption but grant nothing until the connecting
    // machine verifies the address we observed and confirms over the same identity.
    public LinkOffer? Redeem(LinkRequest call, string address, string fingerprint)
    {
        lock (gate)
        {
            if (connecting != null || invitation is not {} invite || invite.Until <= Now ||
                !Guid.TryParseExact(call.Id, "N", out _) || !ValidSecret(call.Secret) ||
                !CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(call.Secret!), Encoding.ASCII.GetBytes(invite.Secret)))
                return null;
            var peer = new LinkPeer(call.Name ?? "", address, fingerprint);
            CheckPeer(peer);
            var link = new ServerLink(NewId(), call.Id, peer, invite.Options, Now);
            invitation = null;
            pending = (link, invite.Until);
            return new(link.Id, address);
        }
    }

    public bool Confirm(string id, string address, string fingerprint)
    {
        lock (gate)
        {
            if (pending is not {} offer || offer.Until <= Now || offer.Link.Id != id ||
                offer.Link.Peer.Address != address || offer.Link.Peer.Certificate != fingerprint) return false;
            Add(offer.Link with {Created = Now});
            pending = null;
            return true;
        }
    }

    public async Task Connect(string code, LinkPolicy options, CancellationToken stop)
    {
        if (code.Length > 1024) throw InvalidCode();
        var parts = code.Trim().Split('.');
        if (parts.Length != 3 || parts[0] != "xurlink1" || !ValidSecret(parts[2]) || !options.Valid())
            throw InvalidCode();
        LinkPeer peer;
        try { peer = JsonSerializer.Deserialize<LinkPeer>(Convert.FromBase64String(parts[1])) ?? throw InvalidCode(); }
        catch (Exception e) when (e is FormatException or JsonException) { throw InvalidCode(); }
        var id = NewId();
        lock (gate)
        {
            if (connecting != null) throw new InvalidOperationException("Another link is being created. Wait for it to finish.");
            CheckPeer(peer);
            connecting = id;
        }
        try
        {
            var offer = await transport.Send<LinkOffer>(peer, new("redeem", id, Secret:parts[2], Name:name), stop);
            if (!Guid.TryParseExact(offer.Id, "N", out _) || !LinkPeer.PrivateAddress(offer.Address) ||
                !Addresses().Contains(offer.Address))
                throw new InvalidOperationException("Use a direct private network between both servers and create a new invitation.");
            if (!await transport.Send<bool>(peer, new("confirm", offer.Id), stop)) throw InvalidCode();
            try
            {
                lock (gate) Add(new ServerLink(id, offer.Id, peer, options, Now));
            }
            catch
            {
                await NotifyRevoked(peer, offer.Id);
                throw;
            }
        }
        finally { lock (gate) connecting = null; }
    }

    public ServerLink? Active(string id)
    {
        // A status request racing the confirmation must not report revocation.
        lock (gate)
        {
            if (connecting != null && connecting == id) throw new InvalidOperationException("Link confirmation is pending.");
            return Links.SingleOrDefault(link => link.Id == id && link.Active(Now));
        }
    }

    public void Edit(string id, LinkPolicy options)
    {
        if (!options.Valid()) throw new InvalidOperationException("Choose a valid expiry.");
        Update(id, link => link with {Options = options});
        LinksChanged?.Invoke();
    }

    public void Used(string id, bool serving) => Update(id, link =>
        serving && !link.Options.ShareMoonlight ? throw new InvalidOperationException("Moonlight access was removed.") :
        link with {LastUsed = Now});

    internal async Task Chat(string id,HttpContext context,HttpContent body)
    {
        if (Active(id) is not {} link) { context.Response.StatusCode=503; return; }
        if (await transport.Chat(link,context,body)) ModelUsed(id);
    }

    internal void ModelUsed(string id)
    {
        // A completed reply may race a revocation. Never recreate the link.
        lock (gate)
        {
            if (Active(id)!=null) Update(id,link=>link with {LastUsed=Now});
        }
    }

    void Update(string id, Func<ServerLink, ServerLink> update)
    {
        lock (gate)
        {
            var links = Links;
            int index = Array.FindIndex(links, link => link.Id == id && link.Active(Now));
            if (index < 0) throw new InvalidOperationException("This link is no longer active. Create a new invitation.");
            links[index] = update(links[index]);
            Save(links);
        }
    }

    public ServerLink? Remove(string id)
    {
        lock (gate)
        {
            var links = Links;
            var link = links.SingleOrDefault(l => l.Id == id);
            if (link != null)
            {
                Save(links.Where(l => l.Id != id).ToArray());
                LinksChanged?.Invoke();
            }
            return link;
        }
    }

    public async Task Revoke(string id)
    {
        if (Remove(id) is not {} link) return;
        await NotifyRevoked(link.Peer, link.RemoteId);
    }

    async Task NotifyRevoked(LinkPeer peer, string remoteId)
    {
        try { await transport.Send<bool>(peer, new("revoke", remoteId), CancellationToken.None); }
        catch (Exception e) when (Unavailable(e)) { } // Local revocation already committed. The peer will see 410 on reconnect.
    }

    static bool Unavailable(Exception e) => e is HttpRequestException or OperationCanceledException or JsonException or IOException;

    public async Task<T> Request<T>(ServerLink link, string action, CancellationToken stop,
        string? station = null, string? pin = null, Action<TimeSpan>? onRoundTrip = null)
    {
        if (Active(link.Id) == null) throw new InvalidOperationException("This link is no longer active.");
        try { return await transport.Send<T>(link.Peer, new(action, link.RemoteId, station, pin), stop, onRoundTrip); }
        catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Gone)
        {
            // Only a response from the pinned peer can retire its link.
            Remove(link.Id);
            throw;
        }
    }

    public async Task<LinkInventory> Inventory(ServerLink link, CancellationToken stop, Action<TimeSpan>? onRoundTrip = null)
    {
        var inventory = await Request<LinkInventory>(link, "inventory", stop, onRoundTrip:onRoundTrip);
        if (inventory.Desktops is not {Length: <= 32} desktops || !inventory.ShareMoonlight && desktops.Length > 0 ||
            desktops.Any(d => d == null || !ProfilePolicy.EntityIdentifier(d.Id) || d.Port is < 1024 or > 65514 ||
                d.Name is not {Length: >0 and <=80} || d.State is not {Length: >0 and <=80}) ||
            desktops.Select(d => d.Id).Distinct().Count() != desktops.Length) throw new JsonException();
        return inventory;
    }

    public Task<LinkedServer[]> Directory(CancellationToken stop, bool measureLatency = false, string? onlyId = null) =>
        Task.WhenAll(Links.Where(l => onlyId == null || l.Id == onlyId).Select(async link =>
    {
        LinkedServer Result(string state, LinkDesktop[]? desktops = null, double? roundTripMs = null, bool shareModels = false) =>
            new(link.Id, link.Peer.Name, link.Peer.Address, state, desktops ?? [], roundTripMs, shareModels);
        if (!link.Active(Now)) return Result("Expired");
        try
        {
            double? roundTripMs = null;
            var info = await Inventory(link, stop, measureLatency ? elapsed => roundTripMs = elapsed.TotalMilliseconds : null);
            return Result(info.ShareMoonlight ? "Online" : "Private", info.Desktops, roundTripMs, info.ShareModels);
        }
        catch (Exception e) when (Unavailable(e) || e is InvalidOperationException)
        { return Result(Active(link.Id) == null ? "Removed" : "Unreachable"); }
    }));

    // A peer may revoke while this host is offline. Confirm that links with
    // inbound grants still exist, without renewing either inactivity timer.
    public async Task CheckGrants(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        try
        {
            do
            {
                try
                {
                    await Task.WhenAll(Links.Where(l => l.Active(Now) && (l.Options.ShareMoonlight || l.Options.ShareModels)).Select(async link =>
                    {
                        try { await Request<bool>(link, "status", stop); }
                        catch (Exception e) when (Unavailable(e) || e is InvalidOperationException) { }
                    }));
                }
                catch (Exception e) when (Unavailable(e)) { Console.Error.WriteLine("Could not check server links. Retrying in one minute."); }
            } while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}
