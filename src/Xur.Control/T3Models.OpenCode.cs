using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Xur.Domain;

namespace Xur.Control;

public sealed partial class T3Models
{
    public const string OpenCodeId = "xur_opencode";
    readonly LinkRegistry? links;
    readonly SemaphoreSlim openCodeGate = new(1,1);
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
    volatile T3SetupState status = new("Starting","Checking running models…");
    Action? changed;
    string? configuredCatalog, displayedCatalog;
    DateTimeOffset verifyAfter;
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

    public async Task Watch(Func<CancellationToken,Task<bool>> running, CancellationToken stop)
    {
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var requested = Interlocked.Exchange(ref rescan,null);
                if (requested!=null)
                {
                    peers.Clear();
                    configuredCatalog = null;
                }
                try
                {
                    var active = false;
                    try { active = await running(stop); }
                    catch (Exception e) when (!stop.IsCancellationRequested && Unavailable(e))
                    {
                        // A failed T3 status check must not prevent this host sharing its models.
                        Console.Error.WriteLine($"T3 runtime status unavailable ({e.GetType().Name}).");
                    }
                    await Reconcile(active, stop);
                }
                catch (Exception e) when (!stop.IsCancellationRequested)
                {
                    configuredCatalog = null;
                    status = new("Failed","Could not sync OpenCode models. Retrying automatically.");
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
    internal async Task Reconcile(bool running, CancellationToken stop)
    {
        var active = links?.Links.Where(l=>l.Active(links.Now)).ToArray() ?? [];
        T3AvailableModel[] next = [];
        if (running || active.Any(l=>l.Options.ShareModels))
        {
            try { next = await Available(stop); }
            catch (Exception e) when (!stop.IsCancellationRequested && Unavailable(e))
            { Console.Error.WriteLine($"Model discovery failed ({e.GetType().Name})."); }
        }
        available = next;
        local = Running(next).OrderBy(m=>m.Model.Id,StringComparer.Ordinal).ToArray();
        if (links!=null) await SyncPeers(active,running,stop);
        if (running)
        {
            var signature = Canonical.Hash(new { Catalog, Revoked=KeyRevoked() });
            if (signature!=configuredCatalog || DateTimeOffset.UtcNow>=verifyAfter)
            {
                await openCodeGate.WaitAsync(stop);
                try { status = await SyncOpenCode(reconnect:false); }
                finally { openCodeGate.Release(); }
                configuredCatalog = status.State is "Succeeded" or "Revoked" ? signature : null;
                verifyAfter = DateTimeOffset.UtcNow.AddMinutes(5);
            }
        }
        else
        {
            configuredCatalog = null;
            status = new("Stopped","Enable T3 Code to use OpenCode.");
        }
        var display = Canonical.Hash(new {available,Catalog,status});
        if (display!=displayedCatalog)
        {
            displayedCatalog = display;
            changed?.Invoke();
        }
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

    bool KeyRevoked() => Connections().FirstOrDefault(c=>c.Id==OpenCodeId) is {} saved &&
        !keys.List().Any(k=>k.Id==saved.KeyId && k.Scope=="coding" && k.RevokedAt==null);

    internal async Task<T3SetupState> Reconnect()
    {
        await openCodeGate.WaitAsync();
        try
        {
            status = await SyncOpenCode(reconnect:true);
            changed?.Invoke();
            return status;
        }
        finally { openCodeGate.Release(); }
    }

    async Task<T3SetupState> SyncOpenCode(bool reconnect)
    {
        var previous = Connections().Where(c=>c.Harness=="opencode").ToArray();
        var existing = previous.SingleOrDefault(c=>c.Id==OpenCodeId);
        var legacy = previous.Where(c=>c!=existing).ToArray();
        var revoked = KeyRevoked();
        var entries = revoked && !reconnect ? [] : Catalog;
        if (entries.Length==0 && previous.Length==0)
            return new("Succeeded","No running models.");
        var manager = entries.Length==0 ? null : resolveManager();
        var catalog = new T3OpenCodeSetup(manager==null ? "" : manager.Origin+"/api/t3-code/inference/"+OpenCodeId+"/v1",manager?.Certificate??"",
            revoked ? null : existing?.KeyId,null,entries,legacy.Select(c=>c.Id).ToArray());
        Task<T3SetupState> Apply(T3OpenCodeSetup value) => setup(new("sync-models","opencode",Catalog:value));
        // The runtime keeps the token. Ask it to reuse the matching private file
        // before minting a credential, including after a manager restart.
        var result = await Apply(catalog);
        if (revoked && entries.Length==0)
            return new("Revoked","OpenCode’s inference key was revoked. Reconnect with a running model to issue a new key.");
        ApiKeyCreated? created = null;
        try
        {
            if (result.State=="MissingKey" && entries.Length!=0)
            {
                created = keys.Create(new("T3 · OpenCode Xur models","coding",0));
                result = await Apply(catalog with {KeyId=created.Key.Id,ApiKey=created.Token});
            }
            if (result.State!="Succeeded") return new(result.State,result.Message);
            if (created!=null || legacy.Length!=0)
            {
                var keep = created==null ? existing : new T3Connection(OpenCodeId,"","","","opencode",created.Key.Id,"OpenCode · Xur",true);
                Save("opencode",keep==null ? [] : [keep]);
                created = null;
                foreach (var old in previous.Where(c=>c!=keep)) keys.Revoke(old.KeyId);
            }
            return new("Succeeded",result.Message);
        }
        finally { if (created!=null) keys.Revoke(created.Key.Id); }
    }
}
