using RPM.Core.Cloud;

namespace RPM.Core.Tests;

/// <summary>
/// How many tracks are sent at once (<see cref="UploadLanes"/>). The web app has the same rule and the same
/// tests (<c>test/unit/upload-lanes.test.ts</c>).
/// </summary>
public class UploadLanesTests
{
    /// <summary>
    /// A line that carries <c>Whole</c> bytes a second, of which one track gets at most <c>Each</c>. The
    /// tracks hold their lanes for as long as the lanes allow it. When there are more than that, one ends
    /// every second.
    /// </summary>
    private sealed class Line
    {
        private readonly ManualClock _clock = new();
        private readonly Queue<UploadLanes.Lane> _held = new();
        private readonly int _supply;
        private Task<UploadLanes.Lane?>? _asked;

        public Line(double whole, double each, int supply = int.MaxValue)
        {
            (Whole, Each, _supply) = (whole, each, supply);
            Lanes = new UploadLanes(_clock);
            Fill();
        }

        public UploadLanes Lanes { get; }
        public double Whole { get; set; }
        public double Each { get; }
        public int Under => _held.Count;

        /// <summary>Takes every lane that is free, as long as there are tracks.</summary>
        private void Fill()
        {
            while (Under < _supply)
            {
                _asked ??= Lanes.EnterAsync(CancellationToken.None);
                // A free lane is given inside the call. The task ends a moment later, on another thread.
                if (Under >= Lanes.Allowed)
                    return;
                _held.Enqueue(_asked.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult()!);
                _asked = null;
            }
        }

        public void Run(int seconds)
        {
            for (var tick = 0; tick < seconds * 4; tick++)
            {
                _clock.Advance(TimeSpan.FromMilliseconds(250));
                if (tick % 4 == 3 && Under > Lanes.Allowed)
                    _held.Dequeue().Dispose();
                Lanes.Sent((long)(Math.Min(Whole, Under * Each) / 4));
                Fill();
            }
        }
    }

    [Fact]
    public void Adds_lanes_while_each_one_makes_the_line_faster_up_to_the_most()
    {
        var wide = new Line(whole: 1e9, each: 1e6);
        Assert.Equal(UploadLanes.Start, wide.Under);

        wide.Run(60);
        Assert.Equal((UploadLanes.Most, UploadLanes.Most), (wide.Lanes.Allowed, wide.Under));

        wide.Run(300);
        Assert.Equal(UploadLanes.Most, wide.Lanes.Allowed);
    }

    [Fact]
    public void Stays_at_the_number_that_fills_the_line()
    {
        // 3 lanes carry 3, 5 carry 5, and 7 carry no more than 5.
        var narrow = new Line(whole: 5e6, each: 1e6);
        narrow.Run(40);
        Assert.Equal(5, narrow.Lanes.Allowed);
    }

    [Fact]
    public void Keeps_the_start_on_a_line_that_three_tracks_fill_and_tries_again_about_once_a_minute()
    {
        var full = new Line(whole: 1e6, each: 1e6);
        full.Run(25);
        Assert.Equal(3, full.Lanes.Allowed);

        // The line got wider. The next try finds it.
        full.Whole = 1e9;
        full.Run(40);
        Assert.Equal(3, full.Lanes.Allowed);
        full.Run(60);
        Assert.True(full.Lanes.Allowed > 5, $"{full.Lanes.Allowed} lanes");
    }

    [Fact]
    public void Does_not_judge_the_speed_while_a_lane_has_no_track()
    {
        var slow = new Line(whole: 1e9, each: 1e6, supply: 2);
        slow.Run(120);
        Assert.Equal(3, slow.Lanes.Allowed);
    }

    [Fact]
    public void Halves_the_number_once_when_several_requests_get_no_answer_and_never_below_one()
    {
        var wide = new Line(whole: 1e9, each: 1e6);
        wide.Run(60);
        for (var i = 0; i < 10; i++)
            wide.Lanes.NoAnswer();
        Assert.Equal(6, wide.Lanes.Allowed);

        foreach (var allowed in new[] { 3, 1, 1 })
        {
            wide.Run(4);
            wide.Lanes.NoAnswer();
            Assert.Equal(allowed, wide.Lanes.Allowed);
        }
    }

    [Fact]
    public void Lets_the_tracks_under_way_finish_when_the_number_falls()
    {
        var wide = new Line(whole: 1e9, each: 1e6);
        wide.Run(60);
        wide.Lanes.NoAnswer();
        Assert.Equal(12, wide.Under);
        wide.Run(3);
        Assert.Equal(9, wide.Under);
        wide.Run(4);
        Assert.Equal(6, wide.Under);
    }

    [Fact]
    public async Task Does_not_judge_the_speed_while_more_tracks_are_under_way_than_there_are_lanes()
    {
        var clock = new ManualClock();
        var lanes = new UploadLanes(clock);
        for (var i = 0; i < 3; i++)
            await lanes.EnterAsync(CancellationToken.None);
        lanes.NoAnswer();
        Assert.Equal(1, lanes.Allowed);

        // The three tracks of before still send, long after the wait for another try is over.
        for (var tick = 0; tick < 800; tick++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(250));
            lanes.Sent(1000);
        }
        Assert.Equal(1, lanes.Allowed);
    }

    [Fact]
    public async Task Forgets_a_pause_because_a_window_with_nothing_sent_in_it_says_nothing()
    {
        var clock = new ManualClock();
        var lanes = new UploadLanes(clock);
        for (var i = 0; i < UploadLanes.Start; i++)
            await lanes.EnterAsync(CancellationToken.None);

        clock.Advance(TimeSpan.FromSeconds(3));
        lanes.Sent(1);
        clock.Advance(TimeSpan.FromHours(1));
        lanes.Sent(1);
        Assert.Equal(UploadLanes.Start, lanes.Allowed);
    }

    [Fact]
    public async Task A_cancelled_wait_takes_no_lane()
    {
        var lanes = new UploadLanes(new ManualClock());
        var held = new List<UploadLanes.Lane>();
        for (var i = 0; i < UploadLanes.Start; i++)
            held.Add((await lanes.EnterAsync(CancellationToken.None))!);

        using var stop = new CancellationTokenSource();
        var given = lanes.EnterAsync(stop.Token);
        var next = lanes.EnterAsync(CancellationToken.None);
        await stop.CancelAsync();
        Assert.Null(await given);
        Assert.False(next.IsCompleted);

        // The lane goes to the one that still waits. A second dispose does not let another one in.
        held[0].Dispose();
        held[0].Dispose();
        Assert.NotNull(await next.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.False(lanes.EnterAsync(CancellationToken.None).IsCompleted);
        Assert.Null(await lanes.EnterAsync(stop.Token));
    }

    [Fact]
    public async Task Never_lets_more_in_than_it_allows_when_many_threads_ask()
    {
        var lanes = new UploadLanes(TimeProvider.System);
        var under = 0;
        var most = 0;
        await Task.WhenAll(Enumerable.Range(0, 200).Select(_ => Task.Run(async () =>
        {
            using var lane = await lanes.EnterAsync(CancellationToken.None);
            var now = Interlocked.Increment(ref under);
            InterlockedMax(ref most, now);
            await Task.Yield();
            Interlocked.Decrement(ref under);
        }))).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.InRange(most, 1, UploadLanes.Start);
        Assert.Equal(0, under);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        for (var seen = target; value > seen;)
        {
            var before = Interlocked.CompareExchange(ref target, value, seen);
            if (before == seen) return;
            seen = before;
        }
    }
}
