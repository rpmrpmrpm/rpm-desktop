using RPM.Core.Cloud;

namespace RPM.Core.Tests;

/// <summary>The loop that takes tracks from a queue as lanes come free (<see cref="LaneRun"/>).</summary>
public class LaneRunTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);

    /// <summary>A queue the way the database has it: a track stays due until its work is done, so the loop
    /// must leave out the ones that are under way.</summary>
    private sealed class Queue(int tracks)
    {
        private readonly Lock _gate = new();
        private readonly SortedSet<long> _due = [.. Enumerable.Range(1, tracks).Select(i => (long)i)];

        public UploadLanes Lanes { get; } = new(TimeProvider.System);
        public List<long> Started { get; } = [];
        public int Most { get; private set; }

        public Task<(long, long)?> Next(IReadOnlyCollection<long> under, CancellationToken ct)
        {
            lock (_gate)
            {
                Most = Math.Max(Most, under.Count);
                var next = _due.FirstOrDefault(id => !under.Contains(id));
                if (next == 0) return Task.FromResult<(long, long)?>(null);
                Started.Add(next);
                return Task.FromResult<(long, long)?>((next, next));
            }
        }

        public void Add(long id) { lock (_gate) _due.Add(id); }
        public void Done(long id) { lock (_gate) _due.Remove(id); }

        public Task Run(Func<long, Task> work, TimeProvider clock, CancellationToken ct = default) =>
            LaneRun.RunAsync<long>(Lanes, Next, work, clock, ct);
    }

    [Fact]
    public async Task Sends_every_track_once_and_ends()
    {
        var queue = new Queue(40);
        await queue.Run(async id =>
        {
            await Task.Yield();
            queue.Done(id);
        }, TimeProvider.System).WaitAsync(Soon);

        Assert.Equal(Enumerable.Range(1, 40).Select(i => (long)i), queue.Started);
        Assert.InRange(queue.Most, 1, UploadLanes.Start);
    }

    [Fact]
    public async Task A_slow_track_does_not_hold_the_others_back()
    {
        var queue = new Queue(20);
        var slow = new TaskCompletionSource();
        var others = 0;
        var run = queue.Run(async id =>
        {
            if (id == 1) await slow.Task;
            else if (Interlocked.Increment(ref others) == 19) slow.SetResult();
            queue.Done(id);
        }, TimeProvider.System);

        await run.WaitAsync(Soon);
        Assert.Equal(20, queue.Started.Count);
    }

    [Fact]
    public async Task A_track_queued_while_others_are_under_way_starts_before_they_end()
    {
        var clock = new ManualClock();
        var queue = new Queue(1);
        var first = new TaskCompletionSource();
        var second = new TaskCompletionSource();
        var run = queue.Run(async id =>
        {
            if (id == 1) await first.Task;
            else second.SetResult();
            queue.Done(id);
        }, clock);

        // The loop has found nothing more and waits.
        while (clock.Waiting == 0) await Task.Delay(5);
        queue.Add(2);
        clock.Advance(LaneRun.AskAgain);

        await second.Task.WaitAsync(Soon);
        first.SetResult();
        await run.WaitAsync(Soon);
    }

    [Fact]
    public async Task The_first_failure_stops_the_run_after_the_tracks_under_way_have_ended()
    {
        var queue = new Queue(50);
        var rest = new TaskCompletionSource();
        var third = new TaskCompletionSource();
        var ended = 0;
        var run = queue.Run(async id =>
        {
            if (id == 2)
            {
                await third.Task;
                throw new CloudQuotaExceededException(9, 10);
            }
            if (id == 3) third.SetResult();
            await rest.Task;
            Interlocked.Increment(ref ended);
            if (id == 1) throw new InvalidOperationException("a later failure");
        }, TimeProvider.System);

        await Task.Delay(50);
        Assert.False(run.IsCompleted);
        rest.SetResult();

        var full = await Assert.ThrowsAsync<CloudQuotaExceededException>(() => run.WaitAsync(Soon));
        Assert.Equal(9, full.UsedBytes);
        Assert.Equal(2, ended);
        Assert.Equal([1, 2, 3], queue.Started);
    }

    [Fact]
    public async Task A_failure_of_the_queue_itself_stops_the_run_the_same_way()
    {
        var lanes = new UploadLanes(TimeProvider.System);
        var asked = 0;
        var ended = false;
        var run = LaneRun.RunAsync<long>(lanes, (_, _) => ++asked == 1
                ? Task.FromResult<(long, long)?>((1, 1))
                : throw new CloudOfflineException(),
            async _ =>
            {
                await Task.Delay(50);
                ended = true;
            }, TimeProvider.System, CancellationToken.None);

        await Assert.ThrowsAsync<CloudOfflineException>(() => run.WaitAsync(Soon));
        Assert.True(ended);
    }

    [Fact]
    public async Task A_cancel_ends_it_without_an_exception_once_the_tracks_under_way_have_stopped()
    {
        using var stop = new CancellationTokenSource();
        var queue = new Queue(50);
        var stopped = 0;
        var run = queue.Run(async id =>
        {
            try { await Task.Delay(Timeout.Infinite, stop.Token); }
            finally { Interlocked.Increment(ref stopped); }
        }, TimeProvider.System, stop.Token);

        while (queue.Started.Count < UploadLanes.Start) await Task.Delay(5);
        await stop.CancelAsync();
        await run.WaitAsync(Soon);
        Assert.Equal(UploadLanes.Start, stopped);
        Assert.Equal(UploadLanes.Start, queue.Started.Count);
    }
}
