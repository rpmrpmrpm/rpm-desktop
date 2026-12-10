using System.Net;
using RPM.Core.Library;

namespace RPM.Core.Cloud;

/// <summary>What <see cref="LinkedPushSender.SendAsync"/> did.</summary>
/// <param name="Sent">Rows the store took. Each is marked in step with the stamp it handed back.</param>
/// <param name="Gone">Rows the store answered 404 for: it no longer links them (the person unlinked the
/// account, or a scan removed the file). They are left as they are; the next listing says what
/// happened.</param>
/// <param name="Failed">Rows that could not be sent, with why. They are left as they are and sent again on
/// the next pass.</param>
public sealed record LinkedPushOutcome(int Sent, int Gone, IReadOnlyList<(string RpmId, Exception Error)> Failed);

/// <summary>
/// Sends the changes to linked tracks (<see cref="CloudSyncDecision.Linked"/>): tag edits to
/// <c>PUT cloud/linked/edits/{rpmId}</c>, the favourite to <c>PUT cloud/track-mark/{rpmId}</c>.
/// </summary>
public static class LinkedPushSender
{
    /// <param name="rows">The library rows the pushes were made from, so each one sent can be marked.</param>
    /// <param name="readAt">When the rows were read (this machine's clock). A row is marked as agreeing
    /// with the store as of then, not as of now, so an edit made while this runs still reads as not
    /// sent. See <see cref="LibraryDatabase.NoteCloudInStep"/>.</param>
    public static async Task<LinkedPushOutcome> SendAsync(
        RpmCloudClient cloud,
        LibraryDatabase db,
        IEnumerable<LibraryTrack> rows,
        IReadOnlyList<LinkedPush> pushes,
        long readAt,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(pushes);

        var byId = new Dictionary<string, LibraryTrack>(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row.RpmId is { Length: > 0 } id)
                byId.TryAdd(id, row);

        int sent = 0, gone = 0;
        var failed = new List<(string, Exception)>();

        foreach (var push in pushes)
        {
            ct.ThrowIfCancellationRequested();
            if (!byId.TryGetValue(push.RpmId, out var row))
                continue;

            try
            {
                // Each route hands back the stamp it wrote. The later write's stamp is the row's stamp now.
                long stamp = 0;
                if (push.Edits is { } edits)
                    stamp = await cloud.PutLinkedEditsAsync(push.RpmId, edits, ct);
                if (push.Favorite is { } favourite)
                    stamp = Math.Max(stamp, await cloud.PutTrackMarkAsync(push.RpmId, favourite, push.FavoritedAt, ct));

                db.NoteCloudInStep(row.Id, stamp, readAt);
                sent++;
            }
            catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                gone++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add((push.RpmId, ex));
            }
        }

        return new LinkedPushOutcome(sent, gone, failed);
    }

    /// <summary>
    /// Marks the rows in <see cref="CloudSyncDecision.LinkedSettled"/> in step with the store, with the
    /// stamp each row already holds. They were edited here but have nothing to send, so nothing is sent.
    /// </summary>
    /// <param name="rows">The library rows the decision was made from.</param>
    /// <param name="readAt">When the rows were read, as in <see cref="SendAsync"/>.</param>
    public static void Settle(LibraryDatabase db, IEnumerable<LibraryTrack> rows, IReadOnlyList<string> settled, long readAt)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(rows);
        ArgumentNullException.ThrowIfNull(settled);
        if (settled.Count == 0)
            return;

        var ids = settled.ToHashSet(StringComparer.Ordinal);
        foreach (var row in rows)
            if (row.RpmId is { Length: > 0 } id && ids.Remove(id))
                db.NoteCloudInStep(row.Id, row.CloudUpdatedAt, readAt);
    }
}
