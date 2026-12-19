namespace Xur.Agent;

// Coalesce concurrent page reads. A disconnected browser only cancels its own
// wait. Failed probes and results from before an invalidation cannot be reused.
internal sealed class DisplaySnapshot<T>(TimeSpan lifetime, TimeProvider? clock = null)
{
    readonly TimeProvider time = clock ?? TimeProvider.System;
    readonly object sync = new();
    Task<T>? current;
    object? key;
    long started;

    public Task<T> Read(Func<Task<T>> probe, CancellationToken stop = default, object? identity = null)
    {
        stop.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (current == null || !Equals(identity, key) || current.IsFaulted || current.IsCanceled ||
                current.IsCompleted && time.GetElapsedTime(started) >= lifetime)
            {
                started = time.GetTimestamp();
                key = identity;
                current = probe();
            }
            return current.WaitAsync(stop);
        }
    }

    public void Invalidate() { lock (sync) current = null; }
}
