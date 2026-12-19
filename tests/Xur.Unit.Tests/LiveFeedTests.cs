using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Xur.Control;

static class LiveFeedTests
{
    public static async Task Run(Action<bool,string> check)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var stop = deadline.Token;
        var feed = new LiveFeed(NullLogger<LiveFeed>.Instance);
        var reads = Channel.CreateUnbounded<int>();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        async Task WaitForRead(int number)
        {
            while (Volatile.Read(ref count) < number) await Task.Delay(1, stop);
        }
        feed.Add("test", TimeSpan.FromMilliseconds(1), async token =>
        {
            Interlocked.Increment(ref count);
            try
            {
                var value = await reads.Reader.ReadAsync(token);
                if (value < 0) throw new IOException();
                return new { value };
            }
            catch (OperationCanceledException) { stopped.TrySetResult(); throw; }
        });
        check(!feed.Contains("/api/updates"), "Live subscriptions only accept registered topics");
        var first = feed.Watch("test", stop).GetAsyncEnumerator();
        var second = feed.Watch("test", stop).GetAsyncEnumerator();
        reads.Writer.TryWrite(1);
        await first.MoveNextAsync();
        await second.MoveNextAsync();
        check(ReferenceEquals(first.Current, second.Current), "Concurrent viewers reuse the current live snapshot");

        reads.Writer.TryWrite(1);
        reads.Writer.TryWrite(-1);
        await first.MoveNextAsync();
        check(first.Current.Failed, "Unchanged values are suppressed and an outage is delivered");
        reads.Writer.TryWrite(-1);
        reads.Writer.TryWrite(1);
        await first.MoveNextAsync();
        // The first consumer can resume before the publisher writes to the
        // second queue. Starting the next read guarantees fan-out is complete.
        await WaitForRead(6);
        await second.MoveNextAsync();
        check(!first.Current.Failed && ReferenceEquals(first.Current, second.Current),
            "Slow viewers receive the latest snapshot and recovery publishes even an unchanged value");
        await first.DisposeAsync();
        reads.Writer.TryWrite(2);
        await second.MoveNextAsync();
        check(!stopped.Task.IsCompleted, "A remaining viewer keeps the shared read alive");
        await WaitForRead(7);
        var lastValue = second.Current;
        await second.DisposeAsync();
        await stopped.Task.WaitAsync(stop);
        check(count == 7, "The final unsubscribe cancels the in-flight read");
        await using var next = feed.Watch("test", stop).GetAsyncEnumerator();
        reads.Writer.TryWrite(3);
        await next.MoveNextAsync();
        check(!ReferenceEquals(lastValue, next.Current) && count >= 8, "A new viewer starts a fresh read");

        var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var revision = 0;
        feed.Add("jobs", TimeSpan.FromHours(1), async token =>
        {
            if (Interlocked.Increment(ref revision) != 2) return revision;
            started.SetResult();
            return await pending.Task.WaitAsync(token);
        });
        await using var tab = feed.Watch("jobs", stop).GetAsyncEnumerator();
        await tab.MoveNextAsync();
        feed.Refresh("jobs");
        await started.Task.WaitAsync(stop);
        feed.Refresh("jobs");
        await using var other = feed.Watch("jobs", stop).GetAsyncEnumerator();
        var initial = other.MoveNextAsync();
        pending.SetResult(2);
        await initial;
        await tab.MoveNextAsync();
        check(other.Current.Value is 3 && tab.Current.Value is 3,
            "Accepted actions wake subscribers and discard cached and in-flight stale reads");

        var jobReads = 0;
        feed.Add("file-moves", TimeSpan.FromMilliseconds(2), _ =>
        {
            var read = Interlocked.Increment(ref jobReads);
            return Task.FromResult<object?>(read == 1 ? null : read == 2 ? "Moving" : "Complete");
        }, idle: value => value is not "Moving");
        await using var files = feed.Watch("file-moves", stop).GetAsyncEnumerator();
        await files.MoveNextAsync();
        await Task.Delay(25, stop);
        check(files.Current.Value == null && jobReads == 1, "An idle Files page waits for a move without sampling the agent");
        feed.Refresh("file-moves");
        await files.MoveNextAsync();
        await Task.Delay(25, stop);
        if (files.Current.Value is "Moving") await files.MoveNextAsync();
        check(files.Current.Value is "Complete" && jobReads == 3, "A move wakes the live feed and its final snapshot stops further reads");
    }
}
