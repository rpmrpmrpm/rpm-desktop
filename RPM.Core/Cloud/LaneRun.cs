using System.Runtime.ExceptionServices;

namespace RPM.Core.Cloud;

/// <summary>
/// Works through a queue in the lanes of <see cref="UploadLanes"/>: the next track starts as soon as a lane
/// is free, so one large file does not hold the others back.
///
/// <para>The queue is not held here. It is asked for one track at a time, with the ids of the tracks that
/// are under way, so it can change while the run goes on.</para>
/// </summary>
public static class LaneRun
{
    /// <summary>How soon the queue is asked again when it had nothing to give and tracks are still under
    /// way. A track queued in the meantime starts then, and does not wait for one of the others to
    /// end.</summary>
    internal static readonly TimeSpan AskAgain = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Runs until the queue is empty and every track has ended, or until something stops the run.
    ///
    /// <para>An exception from <paramref name="next"/> or <paramref name="work"/> stops the run: nothing new
    /// starts, the tracks under way finish, and the first exception is thrown then. Work that fails for one
    /// track only must handle that itself.</para>
    ///
    /// <para>A cancelled token stops it the same way, and nothing is thrown for it. The caller checks the
    /// token.</para>
    /// </summary>
    /// <param name="next">Gives the next track and its id, or null when nothing is due now. It is called on
    /// one thread at a time, and never gives a track whose id is in the set.</param>
    /// <param name="work">Sends one track. It holds a lane until its task ends. The part before its first
    /// await runs before <paramref name="next"/> is asked again.</param>
    public static async Task RunAsync<T>(
        UploadLanes lanes,
        Func<IReadOnlyCollection<long>, CancellationToken, Task<(long Id, T Track)?>> next,
        Func<T, Task> work,
        TimeProvider clock,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(lanes);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(work);

        var under = new Dictionary<long, Task>();
        ExceptionDispatchInfo? stop = null;

        // The tracks that have ended leave the set. The first exception among them is the one that is kept.
        void Collect()
        {
            foreach (var (id, task) in under.Where(t => t.Value.IsCompleted).ToList())
            {
                under.Remove(id);
                if (task.Exception is { } failed)
                    stop ??= ExceptionDispatchInfo.Capture(failed.InnerException ?? failed);
                else if (task.IsCanceled && !ct.IsCancellationRequested)
                    stop ??= ExceptionDispatchInfo.Capture(new TaskCanceledException(task));
            }
        }

        while (await lanes.EnterAsync(ct).ConfigureAwait(false) is { } lane)
        {
            Collect();
            (long Id, T Track)? due = null;
            if (stop is null)
                try
                {
                    due = await next(under.Keys, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    stop = ExceptionDispatchInfo.Capture(ex);
                }

            if (due is { } track)
            {
                under.Add(track.Id, InLaneAsync(lane, work, track.Track));
                continue;
            }

            lane.Dispose();
            if (stop is not null || under.Count == 0)
                break;

            await Task.WhenAny(under.Values.Append(Task.Delay(AskAgain, clock, CancellationToken.None)))
                .ConfigureAwait(false);
        }

        // Not thrown here: Collect reads the failures, and keeps the first one of the whole run.
        await Task.WhenAll(under.Values).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        Collect();

        if (stop?.SourceException is OperationCanceledException && ct.IsCancellationRequested)
            return;
        stop?.Throw();
    }

    private static async Task InLaneAsync<T>(UploadLanes.Lane lane, Func<T, Task> work, T track)
    {
        using (lane)
            await work(track).ConfigureAwait(false);
    }
}
