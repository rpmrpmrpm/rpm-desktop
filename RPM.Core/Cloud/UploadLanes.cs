using RPM.Core.Threading;

namespace RPM.Core.Cloud;

/// <summary>
/// How many tracks are sent at the same time. The number follows the measured speed: two more are tried,
/// and kept only when the whole line got faster.
///
/// <para>A fixed number is wrong on most connections. On a slow one, three tracks already fill the line,
/// and more only make each of them take longer. On a fast one, the time between two files is what costs,
/// so more tracks at once are needed to use it.</para>
///
/// <para>The web app has the same rule in <c>src/import/upload-lanes.ts</c>, with the same numbers. It has
/// a limit on memory as well, because a browser holds each file it sends. This class does not need one: the
/// files are sent from the disk.</para>
///
/// <para>Safe to use from several threads.</para>
/// </summary>
public sealed class UploadLanes
{
    /// <summary>How many tracks a run starts with.</summary>
    public const int Start = 3;

    /// <summary>The most tracks under way at once. The storage client allows this many connections and a
    /// few more. See <see cref="RPM.Core.Net.Wire.Storage"/>.</summary>
    public const int Most = 12;

    /// <summary>The wait after a change of the number, before bytes are counted.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(3);

    /// <summary>How long bytes are counted before the speed is judged.</summary>
    private static readonly TimeSpan Window = TimeSpan.FromSeconds(8);

    /// <summary>How long a number that was not worth raising stays, before a raise is tried again.</summary>
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(60);

    private const int Step = 2;

    /// <summary>How much faster the line has to be for two more lanes to stay.</summary>
    private const double Worth = 1.1;

    /// <summary>The part of a window in which the number of tracks under way may differ from the number of
    /// lanes: a lane with no track, or a track that still finishes after the number fell. Above it, the
    /// speed says nothing about the number.</summary>
    private const double Off = 0.1;

    private readonly Lock _gate = new();
    private readonly TimeProvider _clock;
    private readonly long _started;
    private readonly Queue<TaskCompletionSource<Lane?>> _waiting = new();

    private int _allowed = Start;
    private int _under;

    // The window: when it starts to count (in the future while a change settles), the bytes sent in it, and
    // how long the tracks under way were not as many as the lanes. _offSince is since when they are not, or
    // null while they are.
    private TimeSpan _from;
    private long _sent;
    private TimeSpan _off;
    private TimeSpan? _offSince = TimeSpan.Zero;

    // The number of lanes and the speed before the raise that is being tried, or null when none is.
    private (int Lanes, double Speed)? _trial;
    private TimeSpan _holdUntil;
    private TimeSpan? _halvedAt;

    public UploadLanes(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
        _started = clock.GetTimestamp();
    }

    /// <summary>How many tracks may be under way now.</summary>
    public int Allowed
    {
        get { lock (_gate) return _allowed; }
    }

    /// <summary>One track's place. Disposing it lets the next track in. A second call does nothing.</summary>
    public sealed class Lane : IDisposable
    {
        private UploadLanes? _lanes;

        internal Lane(UploadLanes lanes) => _lanes = lanes;

        public void Dispose() => Interlocked.Exchange(ref _lanes, null)?.Leave();
    }

    /// <summary>Waits for a free lane, in the order of asking. Null when the token was cancelled first; no
    /// lane is taken then.</summary>
    public async Task<Lane?> EnterAsync(CancellationToken ct)
    {
        if (ct.IsCancellationRequested)
            return null;

        var place = new TaskCompletionSource<Lane?>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            _waiting.Enqueue(place);
            Admit();
        }

        // Whichever comes first gives the answer: Admit, or the cancellation. Admit passes over a place that
        // is answered already.
        await using var registration = ct.Register(static state =>
            ((TaskCompletionSource<Lane?>)state!).TrySetResult(null), place).ConfigureAwait(false);
        return await place.Task.ConfigureAwait(false);
    }

    /// <summary>Bytes that reached the store. A track the store had already counts with its size: it is done
    /// just the same.</summary>
    public void Sent(long bytes)
    {
        lock (_gate)
        {
            var at = Now;
            if (at < _from)
                return;

            _sent += bytes;
            var span = at - _from;
            if (span < Window)
                return;

            var off = _off + (_offSince is { } since ? at - Later(since, _from) : TimeSpan.Zero);

            // A window that is much too long had a pause in it: the computer slept, or nothing was sent.
            if (off > span * Off || span > Window * 2)
                MeasureFrom(at);
            else
                Judge(_sent / span.TotalSeconds, at);
        }
    }

    /// <summary>A request got no answer, or the service said it is too busy. Several fail together when the
    /// line drops, so only the first of them halves the number.</summary>
    public void NoAnswer()
    {
        lock (_gate)
        {
            var at = Now;
            if (_halvedAt is { } halved && at - halved < Settle)
                return;

            _halvedAt = at;
            _trial = null;
            _holdUntil = at + Hold;
            Change(Math.Max(1, _allowed / 2), at);
        }
    }

    // ── below: only with the gate held ──

    private TimeSpan Now => _clock.GetElapsedTime(_started);

    private static TimeSpan Later(TimeSpan a, TimeSpan b) => a > b ? a : b;

    private void Judge(double speed, TimeSpan at)
    {
        if (_trial is { } before && speed < before.Speed * Worth)
        {
            _trial = null;
            _holdUntil = at + Hold;
            Change(before.Lanes, at);
        }
        else if (_allowed < Most && at >= _holdUntil)
        {
            _trial = (_allowed, speed);
            Change(Math.Min(Most, _allowed + Step), at);
        }
        else
        {
            _trial = null;
            MeasureFrom(at);
        }
    }

    /// <summary>Fewer lanes let the tracks under way finish. More lanes take waiting tracks at once.</summary>
    private void Change(int lanes, TimeSpan at)
    {
        _allowed = lanes;
        MeasureFrom(at + Settle);
        Admit();
    }

    private void MeasureFrom(TimeSpan at)
    {
        _from = at;
        _sent = 0;
        _off = TimeSpan.Zero;
    }

    private void Admit()
    {
        while (_under < _allowed && _waiting.TryDequeue(out var place))
            if (place.TrySetResult(new Lane(this)))
                _under++;

        var at = Now;
        if (_under != _allowed)
            _offSince ??= at;
        else if (_offSince is { } since)
        {
            _off += Later(at - Later(since, _from), TimeSpan.Zero);
            _offSince = null;
        }
    }

    private void Leave()
    {
        lock (_gate)
        {
            _under--;
            Admit();
        }
    }
}
