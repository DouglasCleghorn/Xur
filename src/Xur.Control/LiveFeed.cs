using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Microsoft.AspNetCore.Components.Authorization;

namespace Xur.Control;

// Only explicitly registered, manager-wide reads may be shared between circuits.
// A page never supplies a URL, query, credentials or a sampling interval.
public sealed class LiveFeed(ILogger<LiveFeed> log)
{
    public sealed record Frame(object? Value, bool Failed = false);
    readonly Dictionary<string, Topic> topics = new(StringComparer.Ordinal);

    public void Add(string name, TimeSpan period, Func<CancellationToken, Task<object?>> read, Func<object?,bool>? idle = null) =>
        topics.Add(name, new Topic(name, period, read, log, idle));

    public bool Contains(string name) => topics.ContainsKey(name);

    public void Refresh(params string[] names)
    {
        foreach (var name in names) topics[name].Refresh();
    }

    public IAsyncEnumerable<Frame> Watch(string name, CancellationToken stop) => topics[name].Watch(stop);

    sealed class Topic(string name, TimeSpan period, Func<CancellationToken, Task<object?>> read, ILogger log, Func<object?,bool>? idle)
    {
        readonly HashSet<ChannelWriter<Frame>> viewers = [];
        CancellationTokenSource? source;
        Task? worker;
        Frame? current;
        TaskCompletionSource? refresh;

        public void Refresh()
        {
            lock (viewers)
            {
                // A new subscriber following a successful action must not see
                // the preceding job, even if an older read is still in flight.
                current = null;
                refresh?.TrySetResult();
            }
        }

        public async IAsyncEnumerable<Frame> Watch([EnumeratorCancellation] CancellationToken stop)
        {
            // A slow tab only needs the latest complete snapshot.
            var queue = Channel.CreateBounded<Frame>(new BoundedChannelOptions(1)
            {
                FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true
            });
            lock (viewers)
            {
                viewers.Add(queue.Writer);
                if (current != null) queue.Writer.TryWrite(current);
                if (source == null)
                {
                    var run = source = new();
                    // The shared reader must not retain the first viewer's circuit.
                    using (ExecutionContext.SuppressFlow()) worker = Task.Run(() => Sample(run));
                }
            }
            try
            {
                await foreach (var frame in queue.Reader.ReadAllAsync(stop)) yield return frame;
            }
            finally
            {
                CancellationTokenSource? run = null;
                Task? pending = null;
                lock (viewers)
                {
                    viewers.Remove(queue.Writer);
                    if (viewers.Count == 0)
                    {
                        run = source;
                        pending = worker;
                        refresh?.TrySetResult();
                        source = null;
                        worker = null;
                        refresh = null;
                        current = null;
                    }
                }
                // A new viewer can start another worker while this one drains.
                // Dispose only after the read and all cancellation callbacks end.
                if (run != null)
                    using (run) await Task.WhenAll(run.CancelAsync(), pending!);
            }
        }

        static byte[] Digest(object? value)
        {
            // History and inventory responses can be large. Hash incrementally
            // without allocating a second full snapshot on every sample.
            using var hash = SHA256.Create();
            using var sink = new CryptoStream(Stream.Null, hash, CryptoStreamMode.Write);
            JsonSerializer.Serialize(sink, value, JsonSerializerOptions.Web);
            sink.FlushFinalBlock();
            return hash.Hash!;
        }

        async Task Sample(CancellationTokenSource run)
        {
            byte[]? previous = null;
            try
            {
                while (!run.IsCancellationRequested)
                {
                    TaskCompletionSource signal;
                    lock (viewers)
                    {
                        if (source != run) return;
                        signal = refresh = new(TaskCreationOptions.RunContinuationsAsynchronously);
                    }
                    Frame frame;
                    var delay = period;
                    byte[]? digest = null;
                    string? failure = null;
                    try
                    {
                        var value = await read(run.Token);
                        // Some jobs can only start through a manager action. After
                        // a successful idle snapshot, wait for that action's Refresh.
                        if (idle?.Invoke(value) == true) delay = Timeout.InfiniteTimeSpan;
                        digest = Digest(value);
                        frame = new(value);
                    }
                    catch (Exception) when (run.IsCancellationRequested) { return; }
                    catch (Exception e)
                    {
                        failure = e.GetType().Name;
                        frame = new(null, true);
                    }
                    lock (viewers)
                    {
                        if (source != run) return;
                        if (signal.Task.IsCompleted) continue;
                        if (current == null || !digest.AsSpan().SequenceEqual(previous))
                        {
                            current = frame;
                            previous = digest;
                            foreach (var viewer in viewers) viewer.TryWrite(frame);
                        }
                        else failure = null;
                    }
                    if (failure != null) log.LogWarning("Live read failed for {Topic} ({Reason})", name, failure);
                    using var timer = new Timer(static state => ((TaskCompletionSource)state!).TrySetResult(),
                        signal, delay, Timeout.InfiniteTimeSpan);
                    await signal.Task;
                }
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested) { }
        }
    }
}

// Signing out deletes the browser cookie. Already-connected circuits do not
// make another HTTP request until reconnect, so stop those sessions explicitly.
public sealed class LiveSessions(ILogger<LiveSessions> log)
{
    public const string ClaimType = "xur.browser";
    public event Action<string>? SignedOut;
    public void End(string cookie) => SignedOut?.Invoke(Xur.Domain.Canonical.Hash(cookie));

    readonly System.Collections.Concurrent.ConcurrentDictionary<Circuit, TaskCompletionSource> connected = new();
    public void Connected(Circuit circuit) => connected.TryAdd(circuit, new(TaskCreationOptions.RunContinuationsAsynchronously));
    public void Disconnected(Circuit circuit)
    {
        if (connected.TryRemove(circuit, out var closed)) closed.TrySetResult();
    }

    // The host's synchronous stopping callback must finish before Blazor tears
    // down circuits. Ask all clients together and bound the entire wait.
    public void Pause()
    {
        if (connected.IsEmpty) return;
        using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var stop = grace.Token;
        async Task RequestPause(Circuit circuit, TaskCompletionSource closed)
        {
            try
            {
                if (await circuit.RequestCircuitPauseAsync(stop))
                    await closed.Task.WaitAsync(stop);
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            catch (Exception e) { log.LogWarning(e, "Could not pause a live manager connection"); }
        }
        var pending = connected.ToArray().Select(pair => RequestPause(pair.Key, pair.Value));
        try { Task.WhenAll(pending).Wait(stop); }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }
}

// A retained circuit can survive a network interruption. Pause its reads immediately.
public sealed class LiveConnection(AuthenticationStateProvider authentication, LiveSessions sessions) : CircuitHandler
{
    // Sign-out arrives on the HTTP request thread, outside the circuit.
    volatile string? browser;
    volatile bool signedOut;
    public bool Connected { get; private set; }
    public bool SignedOut => signedOut;
    public event Action? Changed;
    public bool Visible { get; private set; } = true;
    public event Action? VisibilityChanged;

    public void SetVisible(bool visible)
    {
        if (Visible == visible) return;
        Visible = visible;
        VisibilityChanged?.Invoke();
    }

    void EndSession(string id)
    {
        if (id != browser) return;
        signedOut = true;
        Changed?.Invoke();
    }

    public override async Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        authentication.AuthenticationStateChanged += StateChanged;
        await SetBrowser(authentication.GetAuthenticationStateAsync());
        sessions.SignedOut += EndSession;
    }

    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        sessions.Disconnected(circuit);
        sessions.SignedOut -= EndSession;
        authentication.AuthenticationStateChanged -= StateChanged;
        return Task.CompletedTask;
    }

    void StateChanged(Task<AuthenticationState> state) => _ = SetBrowser(state);

    async Task SetBrowser(Task<AuthenticationState> state) =>
        browser = (await state).User.FindFirst(LiveSessions.ClaimType)?.Value;

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        sessions.Disconnected(circuit);
        Connected = false;
        Changed?.Invoke();
        return Task.CompletedTask;
    }
    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        sessions.Connected(circuit);
        Connected = true;
        Changed?.Invoke();
        return Task.CompletedTask;
    }
}
