using RPM.Core.Threading;

namespace RPM.Core.Cloud;

/// <summary>
/// The room left in the account while several tracks are sent at once. A track under way keeps its size
/// reserved, so two tracks do not both count on the same free space.
///
/// <para>Safe to use from several threads.</para>
/// </summary>
/// <param name="space">The account's space as it is known now. It is asked each time, because every
/// confirmed upload changes it.</param>
public sealed class UploadRoom(Func<CloudSpace> space)
{
    private readonly Lock _gate = new();
    private long _reserved;
    private TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The room one track holds. Disposing it gives the room back. A second call does
    /// nothing.</summary>
    /// <remarks>For a track that was stored, the account's new usage must be known before this is disposed.
    /// The other way round, its size is counted nowhere for a moment, and another track could take
    /// it.</remarks>
    public sealed class Place : IDisposable
    {
        private readonly long _bytes;
        private UploadRoom? _room;

        internal Place(UploadRoom room, long bytes) => (_room, _bytes) = (room, bytes);

        public void Dispose() => Interlocked.Exchange(ref _room, null)?.Release(_bytes);
    }

    /// <summary>
    /// Reserves room for a track. A track that fits only when another one under way fails waits for that
    /// one to end. Null when the token was cancelled first.
    /// </summary>
    /// <exception cref="CloudQuotaExceededException">The track does not fit, whatever happens to the others.
    /// Space that is not known refuses nothing: the server decides then.</exception>
    public async Task<Place?> ReserveAsync(long bytes, CancellationToken ct)
    {
        while (true)
        {
            Task released;
            lock (_gate)
            {
                var now = space();
                if (now.Fits(_reserved + bytes))
                {
                    _reserved += bytes;
                    return new Place(this, bytes);
                }
                if (!now.Fits(bytes))
                    throw new CloudQuotaExceededException(now.UsedBytes, now.QuotaBytes);
                released = _released.Task;
            }

            if (!await Cancellable.WaitAsync(released, ct).ConfigureAwait(false))
                return null;
        }
    }

    private void Release(long bytes)
    {
        TaskCompletionSource waiting;
        lock (_gate)
        {
            _reserved -= bytes;
            waiting = _released;
            _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        waiting.SetResult();
    }
}
