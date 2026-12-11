using RPM.Core.Library;

namespace RPM.Core.Cloud;

/// <summary>How one copy ended. See <see cref="CloudCopies.MakeAsync"/>.</summary>
public enum CopyOutcome
{
    /// <summary>The store lists the row's id now. The mark is cleared.</summary>
    Made,

    /// <summary>The copy does not fit the account's storage. The mark stays, and the step stops.</summary>
    Full,

    /// <summary>The store does not list the source any more. The mark is cleared: the next mirror pass
    /// looks again for a listing of the same audio.</summary>
    SourceGone,

    /// <summary>The store refused the copy (the id is listed with other audio, the source has no sidecar,
    /// or its audio is gone). The mark stays.</summary>
    Refused,

    /// <summary>The request failed (network, or a refusal of the request itself). The mark stays.</summary>
    Failed,
}

/// <summary>One row the step asked about.</summary>
/// <param name="TrackId">The row.</param>
/// <param name="RpmId">The id the copy was asked for.</param>
/// <param name="From">The listing it was copied from.</param>
/// <param name="Error">What was thrown, for <see cref="CopyOutcome.Failed"/>. Null otherwise.</param>
public sealed record CopyResult(long TrackId, string RpmId, string From, CopyOutcome Outcome, Exception? Error);

/// <summary>
/// The sync step that lists each row marked for a copy (<see cref="LibraryDatabase.QueryDueForCopy"/>) as a
/// copy of the same audio, under the row's own id.
///
/// <para>The mark is the only record that a row still needs a listing, so it is cleared only when the store
/// has made one, or when the source is gone and there is nothing to copy from. A refusal, a full account or
/// a failed request keeps it, and the next pass asks again. An error is never counted as done.</para>
///
/// <para><b>Safe to run twice at once.</b> A copy that the store has made already is answered 200 and not
/// charged again, so two steps that ask for the same row make one listing. The mark is cleared only while
/// the row still has the id the copy was made for (<see cref="LibraryDatabase.ClearCopyMark"/>).</para>
///
/// <para>Run it before the catalogue is read for the metadata pass. The new listing starts with the
/// source's tags, and the metadata pass then sends the row's own tags to it.</para>
/// </summary>
public static class CloudCopies
{
    /// <returns>One result per row asked about, in the order asked. A full account stops the step, so
    /// the rows after it are not in the list and keep their marks.</returns>
    /// <exception cref="CloudOfflineException">The app is offline. Nothing was sent for the row, and the
    /// rows from it on keep their marks.</exception>
    public static async Task<IReadOnlyList<CopyResult>> MakeAsync(
        LibraryDatabase db, RpmCloudClient cloud, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(cloud);

        var results = new List<CopyResult>();
        foreach (var (id, rpmId, from) in db.QueryDueForCopy())
        {
            ct.ThrowIfCancellationRequested();

            CopyAnswer answer;
            try
            {
                answer = await cloud.CopyTrackAsync(from, rpmId, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (CloudOfflineException)
            {
                throw;
            }
            catch (Exception ex)
            {
                results.Add(new CopyResult(id, rpmId, from, CopyOutcome.Failed, ex));
                continue;
            }

            var outcome = answer switch
            {
                CopyAnswer.Copied => CopyOutcome.Made,
                CopyAnswer.SourceGone => CopyOutcome.SourceGone,
                CopyAnswer.Full => CopyOutcome.Full,
                _ => CopyOutcome.Refused,
            };
            results.Add(new CopyResult(id, rpmId, from, outcome, null));

            if (outcome is CopyOutcome.Made or CopyOutcome.SourceGone)
                db.ClearCopyMark(id, rpmId);

            // The rest would not fit either. Asking would only collect the same refusal once per row.
            if (outcome == CopyOutcome.Full)
                break;
        }

        return results;
    }
}
