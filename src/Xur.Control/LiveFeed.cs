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

    public void Add(string name, TimeSpan period, Func<CancellationToken, Task<object?>> read) =>
        topics.Add(name, new Topic(name, period, read, log));

    public bool Contains(string name) => topics.ContainsKey(name);

    public void Refresh(params string[] names)
    {
        foreach (var name in names) topics[name].Refresh();
    }

    public IAsyncEnumerable<Frame> Watch(string name, CancellationToken stop) => topics[name].Watch(stop);

    sealed class Topic(string name, TimeSpan period, Func<CancellationToken, Task<object?>> read, ILogger log)
    {
        readonly HashSet<ChannelWriter<Frame>> viewers = [];
        CancellationTokenSource? source;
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
                    using (ExecutionContext.SuppressFlow()) _ = Task.Run(() => Sample(run));
                }
            }
            try
            {
                await foreach (var frame in queue.Reader.ReadAllAsync(stop)) yield return frame;
            }
            finally
            {
                Task? cancelled = null;
                lock (viewers)
                {
                    viewers.Remove(queue.Writer);
                    if (viewers.Count == 0)
                    {
                        cancelled = source!.CancelAsync();
                        source = null;
                        refresh = null;
                        current = null;
                    }
                }
                if (cancelled != null) await cancelled;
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
                    Task signal;
                    lock (viewers)
                    {
                        if (source != run) return;
                        refresh = new(TaskCreationOptions.RunContinuationsAsynchronously);
                        signal = refresh.Task;
                    }
                    Frame frame;
                    byte[]? digest = null;
                    string? failure = null;
                    try
                    {
                        var value = await read(run.Token);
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
                        if (signal.IsCompleted) continue;
                        if (current == null || !digest.AsSpan().SequenceEqual(previous))
                        {
                            current = frame;
                            previous = digest;
                            foreach (var viewer in viewers) viewer.TryWrite(frame);
                        }
                        else failure = null;
                    }
                    if (failure != null) log.LogWarning("Live read failed for {Topic} ({Reason})", name, failure);
                    await Task.WhenAny(signal, Task.Delay(period, run.Token));
                }
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested) { }
            finally { run.Dispose(); }
        }
    }
}

// Signing out deletes the browser cookie. Already-connected circuits do not
// make another HTTP request until reconnect, so stop those sessions explicitly.
public sealed class LiveSessions
{
    public const string ClaimType = "xur.browser";
    public event Action<string>? SignedOut;
    public void End(string cookie) => SignedOut?.Invoke(Xur.Domain.Canonical.Hash(cookie));
}

// A retained circuit can survive a network interruption. Pause its reads immediately.
public sealed class LiveConnection(AuthenticationStateProvider authentication) : CircuitHandler
{
    public string? Browser { get; private set; }
    public event Action<bool>? Changed;

    public override async Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        authentication.AuthenticationStateChanged += StateChanged;
        await SetBrowser(authentication.GetAuthenticationStateAsync());
    }

    public override Task OnCircuitClosedAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        authentication.AuthenticationStateChanged -= StateChanged;
        return Task.CompletedTask;
    }

    void StateChanged(Task<AuthenticationState> state) => _ = SetBrowser(state);

    async Task SetBrowser(Task<AuthenticationState> state) =>
        Browser = (await state).User.FindFirst(LiveSessions.ClaimType)?.Value;

    public override Task OnConnectionDownAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        Changed?.Invoke(false);
        return Task.CompletedTask;
    }
    public override Task OnConnectionUpAsync(Circuit circuit, CancellationToken cancellationToken)
    {
        Changed?.Invoke(true);
        return Task.CompletedTask;
    }
}
