using System.Diagnostics;

namespace RPM.Core.Cloud;

/// <summary>
/// One read of the account's own catalogue, with the moment it was asked for. The mirror takes this type and
/// not a bare list, so every listing it acts on is checked against the deletes this app made
/// (<see cref="CloudDeletions"/>).
/// </summary>
/// <param name="Tracks">The catalogue as the store listed it.</param>
/// <param name="AskedAt">When the request was sent (<see cref="Stopwatch.GetTimestamp"/>).</param>
public sealed record CloudListing(IReadOnlyList<CloudTrack> Tracks, long AskedAt)
{
    /// <summary>Reads a listing. The time is taken before the request is sent.</summary>
    public static async Task<CloudListing> ReadAsync(
        Func<CancellationToken, Task<IReadOnlyList<CloudTrack>>> list, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(list);
        var asked = Stopwatch.GetTimestamp();
        return new CloudListing(await list(ct).ConfigureAwait(false), asked);
    }
}

/// <summary>
/// The tracks whose cloud copy this app deleted, while it runs.
///
/// <para>A listing can still hold a deleted track. One asked for before the delete returned does. The store
/// does not read its list with strong consistency, so one asked for just after can too. The mirror would
/// then add the track back as a cloud row with no audio behind it, and the next listing would drop it
/// again. <see cref="Fresh"/> leaves those tracks out.</para>
///
/// <para>A listed track is the deleted one when the listing was asked for before the delete returned, or
/// when its row is not newer than the row that was deleted: the store's own stamp
/// (<see cref="CloudTrack.UpdatedAt"/>) against the stamp this machine last accepted for it. Both are the
/// store's clock. A track uploaded again under the same id after the delete has a newer stamp and is
/// kept.</para>
/// </summary>
public sealed class CloudDeletions
{
    private readonly object _gate = new();
    private readonly Dictionary<string, (long At, long Stamp)> _deleted = new(StringComparer.Ordinal);

    /// <summary>Notes a track whose cloud copy was deleted. Call it when the delete has returned.</summary>
    /// <param name="stamp">The store's stamp on the row as this machine last accepted it
    /// (<c>LibraryTrack.CloudUpdatedAt</c>), read before the row's cloud state is cleared.</param>
    public void Deleted(string rpmId, long stamp) => Deleted(rpmId, stamp, Stopwatch.GetTimestamp());

    /// <summary>The same, with the time given (for tests).</summary>
    internal void Deleted(string rpmId, long stamp, long at)
    {
        ArgumentException.ThrowIfNullOrEmpty(rpmId);
        lock (_gate)
            _deleted[rpmId] = (at, stamp);
    }

    /// <summary>The listing without the tracks this app has deleted (see the class remarks).</summary>
    public IReadOnlyList<CloudTrack> Fresh(CloudListing listing)
    {
        ArgumentNullException.ThrowIfNull(listing);
        lock (_gate)
        {
            if (_deleted.Count == 0)
                return listing.Tracks;

            var kept = new List<CloudTrack>(listing.Tracks.Count);
            foreach (var track in listing.Tracks)
            {
                var deleted = _deleted.TryGetValue(track.RpmId, out var d)
                              && (listing.AskedAt < d.At || track.UpdatedAt <= d.Stamp);
                if (!deleted)
                    kept.Add(track);
            }
            return kept;
        }
    }
}
