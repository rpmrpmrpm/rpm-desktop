using RPM.Core.Library;

namespace RPM.Core.Cloud;

/// <summary>How one copy ended. See <see cref="CloudCopies.MakeAsync"/>.</summary>
public enum CopyOutcome
{
    /// <summary>The store lists the copy. The row has its new id (<see cref="LibraryDatabase.CompleteCopy"/>).</summary>
    Made,

    /// <summary>The copy does not fit the account's storage. The mark stays, and the step stops.</summary>
    Full,

    /// <summary>The store does not list the source any more. The mark is cleared and the row keeps its id:
    /// there is nothing to copy from.</summary>
    SourceGone,

    /// <summary>The store refused the copy (the id is listed with other audio, the source has no sidecar,
    /// or its audio is gone). The mark stays.</summary>
    Refused,

    /// <summary>The request failed (network, or a refusal of the request itself). The mark stays.</summary>
    Failed,
}

/// <summary>One row the step asked about.</summary>
/// <param name="Due">The row, its copy and where the copy is filed.</param>
/// <param name="Error">What was thrown, for <see cref="CopyOutcome.Failed"/>. Null otherwise.</param>
public sealed record CopyResult(CopyDue Due, CopyOutcome Outcome, Exception? Error);

/// <summary>
/// The sync step that lists each row marked for a copy (<see cref="LibraryDatabase.QueryDueForCopy"/>) as a
/// copy of the same audio, under the row's new id, and then gives the row that id.
///
/// <para>The mark is the only record that a row still needs a listing, so it goes only when the store has
/// made one (<see cref="LibraryDatabase.CompleteCopy"/>), or when the source is gone and there is nothing to
/// copy from (<see cref="LibraryDatabase.ClearCopyMark"/>). A refusal, a full account or a failed request
/// keeps it, and the next pass asks again. Until then the row keeps the shared id, which plays. An error
/// is never counted as done.</para>
///
/// <para><b>Safe to run twice at once.</b> A copy that the store has made already is answered 200 and not
/// charged again, so two steps that ask for the same row make one listing. Each change to the row asks
/// the mark first, so the second step changes nothing.</para>
///
/// <para>Run it before the catalogue is read for the metadata pass. The new listing has the row's place
/// and names from the start, and the metadata pass sends the rest of the row's tags to it.</para>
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
        foreach (var due in db.QueryDueForCopy())
        {
            ct.ThrowIfCancellationRequested();

            CopyAnswer answer;
            try
            {
                answer = await cloud.CopyTrackAsync(due.From, due.To, due.Listing, ct).ConfigureAwait(false);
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
                results.Add(new CopyResult(due, CopyOutcome.Failed, ex));
                continue;
            }

            var outcome = answer switch
            {
                CopyAnswer.Copied => CopyOutcome.Made,
                CopyAnswer.SourceGone => CopyOutcome.SourceGone,
                CopyAnswer.Full => CopyOutcome.Full,
                _ => CopyOutcome.Refused,
            };
            results.Add(new CopyResult(due, outcome, null));

            // A mark that no longer applies changes nothing here. The next mirror pass clears it.
            if (outcome == CopyOutcome.Made)
                db.CompleteCopy(due);
            else if (outcome == CopyOutcome.SourceGone)
                db.ClearCopyMark(due);

            // The rest would not fit either. Asking would only collect the same refusal once per row.
            if (outcome == CopyOutcome.Full)
                break;
        }

        return results;
    }
}
