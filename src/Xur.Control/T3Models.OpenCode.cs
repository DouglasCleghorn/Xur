using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Xur.Domain;

namespace Xur.Control;

public sealed partial class T3Models
{
    public const string OpenCodeId = "xur_opencode";
    public const string T3OsOpenCodeId = "xur_t3os_opencode";
    // Both servers consume one inventory. Each owns its provider, key and retry state.
    sealed class OpenCodeTarget(string id, string harness, string keyName, Func<T3OpenCodeSetup,Task<T3SetupState>> apply)
    {
        public readonly string Id = id, Harness = harness, KeyName = keyName;
        public readonly Func<T3OpenCodeSetup,Task<T3SetupState>> Apply = apply;
        public readonly SemaphoreSlim Gate = new(1,1);
        public volatile T3SetupState Status = new("Starting","Checking running models…");
        public string? Configured;
        public DateTimeOffset VerifyAfter;

        public void Failed()
        {
            Configured = null;
            Status = new("Failed","Could not sync OpenCode models. Retrying automatically.");
        }
    }
    readonly OpenCodeTarget t3, guest;
    readonly LinkRegistry? links;
    readonly Channel<bool> wake = Channel.CreateBounded<bool>(1);
    readonly ConcurrentDictionary<string,byte> invalidated = new();
    readonly Dictionary<string, (T3OpenCodeModel[] Models, DateTimeOffset Checked)> peers = [];
    readonly Dictionary<string,string> advertised = [];
    sealed record LocalModel(T3OpenCodeModel Model, Workload Workload, string ServedId);
    sealed record RemoteModel(T3OpenCodeModel Model, string LinkId, string RemoteId);
    volatile LocalModel[] local = [];
    volatile RemoteModel[] remote = [];
    volatile T3AvailableModel[] available = [];
    internal T3OpenCodeModel[] Shared => local.Select(m=>m.Model).ToArray();
    internal T3OpenCodeModel[] Catalog => [..Shared, ..remote.Select(m=>m.Model)];
    internal T3OsOpenCode GuestModels => new(guest.Status, Catalog);
    Action? changed;
    string? displayedCatalog;
    TaskCompletionSource? rescan;

    public void Refresh() => wake.Writer.TryWrite(true);

    async Task Rescan(CancellationToken stop)
    {
        var request = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Interlocked.CompareExchange(ref rescan,request,null) ?? request;
        Refresh();
        await pending.Task.WaitAsync(stop);
    }

    internal void PeerChanged(string id)
    {
        // A notice only invalidates the authenticated sender's inventory.
        invalidated[id] = 0;
        Refresh();
    }

    public async Task Watch(Func<CancellationToken,Task<bool>> running, CancellationToken stop,
        Func<CancellationToken,Task<bool>>? guestRunning=null)
    {
        async Task<bool> Active(Func<CancellationToken,Task<bool>>? check)
        {
            try { return check!=null && await check(stop); }
            catch (Exception e) when (!stop.IsCancellationRequested && Unavailable(e))
            {
                // Neither runtime's status check should prevent discovery for the other or for peers.
                Console.Error.WriteLine($"T3 runtime status unavailable ({e.GetType().Name}).");
                return false;
            }
        }
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var requested = Interlocked.Exchange(ref rescan,null);
                if (requested!=null)
                {
                    peers.Clear();
                    t3.Configured = guest.Configured = null;
                }
                try
                {
                    var host = Active(running);
                    var os = Active(guestRunning);
                    await Reconcile(await host, stop, await os);
                }
                catch (Exception e) when (!stop.IsCancellationRequested)
                {
                    t3.Failed();
                    guest.Failed();
                    Console.Error.WriteLine($"OpenCode model sync failed ({e.GetType().Name}).");
                    changed?.Invoke();
                }
                finally { requested?.TrySetResult(); }
                using var timer = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timer.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    await wake.Reader.ReadAsync(timer.Token);
                    // Combine bursts during parallel profile publication or peer startup.
                    await Task.Delay(200,stop);
                    wake.Reader.TryRead(out _);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    static string Alias(object identity) => "xur_" + Canonical.Hash(identity)[..24];

    static IEnumerable<LocalModel> Running(T3AvailableModel[] models)
    {
        foreach (var item in models.Where(m=>m.State=="Ready"))
        {
            var w = item.Definition;
            foreach (var id in item.ModelIds)
            {
                var alias = Alias(new { w.Id, w.Fingerprint, ModelId=id });
                var name = id==w.Name || id=="model" && item.ModelIds.Length==1 ? w.Name : $"{w.Name} · {id}";
                var context = item.ContextLimits![id];
                yield return new(new(alias,name,context>0 ? context : w.ContextTokens??0),w,id);
            }
        }
    }

    // One writer owns discovery, link caches and publication. Inference reads
    // immutable snapshots and never waits on a peer scan or T3 settings write.
    internal async Task Reconcile(bool running, CancellationToken stop, bool guestRunning=false)
    {
        var active = links?.Links.Where(l=>l.Active(links.Now)).ToArray() ?? [];
        T3AvailableModel[] next = [];
        if (running || guestRunning || active.Any(l=>l.Options.ShareModels))
        {
            try { next = await Available(stop); }
            catch (Exception e) when (!stop.IsCancellationRequested && Unavailable(e))
            { Console.Error.WriteLine($"Model discovery failed ({e.GetType().Name})."); }
        }
        available = next;
        local = Running(next).OrderBy(m=>m.Model.Id,StringComparer.Ordinal).ToArray();
        if (links!=null) await SyncPeers(active,running || guestRunning,stop);
        var version = Canonical.Hash(Catalog);
        await Task.WhenAll(Publish(t3,running,version,stop), Publish(guest,guestRunning,version,stop));
        var display = Canonical.Hash(new {available,version,t3.Status});
        if (display!=displayedCatalog)
        {
            displayedCatalog = display;
            changed?.Invoke();
        }
    }

    async Task Publish(OpenCodeTarget target,bool running,string version,CancellationToken stop)
    {
        await target.Gate.WaitAsync(stop);
        try
        {
            if (!running)
            {
                target.Configured = null;
                target.Status = new("Stopped",target==guest ? "Start t3os to use OpenCode." : "Enable T3 Code to use OpenCode.");
                return;
            }
            var signature = version + (KeyRevoked(target) ? "-revoked" : "");
            if (signature==target.Configured && DateTimeOffset.UtcNow<target.VerifyAfter) return;
            target.Status = await SyncOpenCode(target,reconnect:false);
            target.Configured = target.Status.State is "Succeeded" or "Revoked" ? signature : null;
            target.VerifyAfter = DateTimeOffset.UtcNow.AddMinutes(5);
        }
        catch (Exception e) when (!stop.IsCancellationRequested && (Unavailable(e) || e is ArgumentException))
        {
            target.Failed();
            Console.Error.WriteLine($"OpenCode sync for {target.Harness} failed ({e.GetType().Name}).");
        }
        finally { target.Gate.Release(); }
    }

    static bool Unavailable(Exception e) => e is IOException or JsonException or InvalidOperationException
        or HttpRequestException or OperationCanceledException or TimeoutException;

    async Task SyncPeers(ServerLink[] active,bool running,CancellationToken stop)
    {
        var registry = links!;
        var version = Canonical.Hash(Shared);
        var now = registry.Now;
        var live = active.Select(l=>l.Id).ToHashSet();
        foreach (var id in peers.Keys.Where(id=>!running || !live.Contains(id)).ToArray()) peers.Remove(id);
        foreach (var id in advertised.Keys.Where(id=>!live.Contains(id)).ToArray()) advertised.Remove(id);
        foreach (var id in invalidated.Keys.Where(id=>!live.Contains(id))) invalidated.TryRemove(id,out _);
        var notifications = new List<Task>();
        var reads = new List<Task<(string Id,T3OpenCodeModel[] Models)>>();
        foreach (var link in active)
        {
            // Never re-advertise received models. Send one final invalidation
            // when a sharing grant is withdrawn, even if our models didn't change.
            if (link.Options.ShareModels ? advertised.GetValueOrDefault(link.Id)!=version : advertised.ContainsKey(link.Id))
            {
                if (link.Options.ShareModels) advertised[link.Id] = version;
                else advertised.Remove(link.Id);
                notifications.Add(Notify(link));
            }
            if (running && (invalidated.TryRemove(link.Id,out _) || !peers.TryGetValue(link.Id,out var cached) ||
                now-cached.Checked>=TimeSpan.FromSeconds(30)))
                reads.Add(Read(link));
        }
        foreach (var (id,entries) in await Task.WhenAll(reads)) peers[id] = (entries,now);
        remote = active.Where(l=>peers.ContainsKey(l.Id) && registry.Active(l.Id)!=null).SelectMany(l=>
            peers[l.Id].Models.Select(m=>new RemoteModel(m with
            {
                Id=Alias(new {Link=l.Id, m.Id}), Name=$"{m.Name} · {l.Peer.Name}"
            },l.Id,m.Id))).OrderBy(m=>m.Model.Id,StringComparer.Ordinal).ToArray();
        await Task.WhenAll(notifications);

        async Task Notify(ServerLink link)
        {
            try { await registry.Request<bool>(link,"models-changed",stop); }
            catch (Exception e) when (!stop.IsCancellationRequested && Unavailable(e)) { } // Periodic reads repair missed notices.
        }
        async Task<(string,T3OpenCodeModel[])> Read(ServerLink link)
        {
            try
            {
                var entries = await registry.Request<T3OpenCodeModel[]>(link,"models",stop);
                if (entries.Length>32*128 || entries.Any(m=>m==null || m.Id is not {Length:28} ||
                    !m.Id.StartsWith("xur_",StringComparison.Ordinal) || !m.Id[4..].All(char.IsAsciiHexDigit) ||
                    string.IsNullOrWhiteSpace(m.Name) || m.Name.Length>1024 || m.Name.Any(char.IsControl) ||
                    m.ContextTokens!=0 && m.ContextTokens is <1024 or >2097152) ||
                    entries.DistinctBy(m=>m.Id).Count()!=entries.Length) throw new JsonException();
                return (link.Id,entries);
            }
            catch (Exception e) when (!stop.IsCancellationRequested && Unavailable(e)) { return (link.Id,[]); }
        }
    }

    bool KeyRevoked(OpenCodeTarget target) => Connections().FirstOrDefault(c=>c.Id==target.Id) is {} saved &&
        !keys.List().Any(k=>k.Id==saved.KeyId && k.Scope=="coding" && k.RevokedAt==null);

    internal async Task<T3SetupState> Reconnect(bool t3os=false)
    {
        var target = t3os ? guest : t3;
        await target.Gate.WaitAsync();
        try
        {
            target.Configured = null;
            target.Status = await SyncOpenCode(target,reconnect:true);
            changed?.Invoke();
            return target.Status;
        }
        finally { target.Gate.Release(); }
    }

    async Task<T3SetupState> SyncOpenCode(OpenCodeTarget target,bool reconnect)
    {
        var previous = Connections().Where(c=>c.Harness==target.Harness).ToArray();
        var existing = previous.SingleOrDefault(c=>c.Id==target.Id);
        var legacy = previous.Where(c=>c!=existing).ToArray();
        var revoked = KeyRevoked(target);
        var entries = revoked && !reconnect ? [] : Catalog;
        if (entries.Length==0 && previous.Length==0)
            return new("Succeeded","No running models.");
        var manager = entries.Length==0 ? null : resolveManager();
        var catalog = new T3OpenCodeSetup(manager==null ? "" : manager.Origin+"/api/t3-code/inference/"+target.Id+"/v1",manager?.Certificate??"",
            revoked ? null : existing?.KeyId,null,entries,legacy.Select(c=>c.Id).ToArray());
        // The runtime keeps the token. Ask it to reuse the matching private file
        // before minting a credential, including after a manager restart.
        var result = await target.Apply(catalog);
        if (revoked && entries.Length==0)
            return new("Revoked","OpenCode’s inference key was revoked. Reconnect with a running model to issue a new key.");
        ApiKeyCreated? created = null;
        try
        {
            if (result.State=="MissingKey" && entries.Length!=0)
            {
                created = keys.Create(new(target.KeyName,"coding",0));
                result = await target.Apply(catalog with {KeyId=created.Key.Id,ApiKey=created.Token});
            }
            if (result.State!="Succeeded") return new(result.State,result.Message);
            if (created!=null || legacy.Length!=0)
            {
                var keep = created==null ? existing : new T3Connection(target.Id,"","","",target.Harness,created.Key.Id,"OpenCode · Xur",true);
                Save(target.Harness,keep==null ? [] : [keep]);
                created = null;
                foreach (var old in previous.Where(c=>c!=keep)) keys.Revoke(old.KeyId);
            }
            return new("Succeeded",result.Message);
        }
        finally { if (created!=null) keys.Revoke(created.Key.Id); }
    }
}
