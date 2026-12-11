using RPM.Core.Cloud;
using RPM.Core.Library;

namespace RPM.Desktop.Services.Cloud;

public sealed partial class CloudSyncService
{
    /// <summary>
    /// Lists each row marked for a copy as a copy of the same audio (<see cref="CloudCopies.MakeAsync"/>), and
    /// says what happened: one log line with the counts, and one entry per row in the cloud activity log. A
    /// copy that was not made then shows on the Errors card, and a later copy that was made takes it off,
    /// in the same way as an upload. A source that is gone is only logged: the row keeps playing as it
    /// did, and there is nothing the person can do about it.
    ///
    /// <para>Run it before the catalogue is read for the metadata pass, so that the pass finds the new
    /// listings and sends each row's own tags to its own listing.</para>
    /// </summary>
    /// <returns>How many listings were made.</returns>
    private async Task<int> MakeListingsForCopiesAsync(LibraryDatabase db, CancellationToken ct)
    {
        if (!_auth.IsLoggedIn) return 0;

        var results = await CloudCopies.MakeAsync(db, _cloud, ct);
        if (results.Count == 0) return 0;

        var now = DateTime.UtcNow.Ticks;
        foreach (var result in results)
            Record(result);

        var made = Count(CopyOutcome.Made);

        // The rows that were copied have new ids and their own album details.
        if (made > 0)
            _library.NotifyChanged();

        if (made == results.Count)
            _log.LogInformation("[Cloud] {Made} track(s) listed as copies of audio the store already holds", made);
        else
            _log.LogWarning(
                "[Cloud] Copies of stored audio: {Made} made, {Full} did not fit, {Gone} had no source left, {Refused} refused, {Failed} failed",
                made, Count(CopyOutcome.Full), Count(CopyOutcome.SourceGone), Count(CopyOutcome.Refused), Count(CopyOutcome.Failed));

        return made;

        int Count(CopyOutcome outcome) => results.Count(r => r.Outcome == outcome);

        void Record(CopyResult result)
        {
            var due = result.Due;
            if (result.Outcome is CopyOutcome.SourceGone)
            {
                _log.LogInformation("[Cloud] {From} is no longer listed, so {To} is not made as its copy", due.From, due.To);
                return;
            }

            if (db.FindById(due.TrackId) is not { } row) return;

            var (outcome, sentence, fullError) = result.Outcome switch
            {
                CopyOutcome.Made => (CloudOutcome.Done, (string?)null, (string?)null),
                CopyOutcome.Full => (CloudOutcome.Failed, Loc.Get("Cloud_StorageFull"),
                    $"A copy of {due.From} as {due.To} does not fit the account's storage."),
                CopyOutcome.Refused => (CloudOutcome.Failed, Loc.Get("Cloud_FailUnknown"),
                    $"The store refused to list {due.From} again as {due.To}."),
                _ => (CloudOutcome.Failed, Loc.Get("Cloud_FailUnknown"),
                    result.Error is { } error ? CloudFailure.InFull(error) : null),
            };

            if (result.Outcome is CopyOutcome.Failed && result.Error is { } thrown)
                _log.LogWarning(thrown, "[Cloud] Could not list {To} as a copy of {From}", due.To, due.From);

            // The log is a courtesy. The copy it describes has already happened, or is already marked to
            // be asked again.
            try
            {
                db.AddCloudActivity(
                    CloudOp.Upload, row.Title ?? row.FileName, row.Album, outcome, sentence, fullError, 0, now);
            }
            catch (Exception ex)
            {
                _log.LogDebug(ex, "[Cloud] Could not write the activity entry for a copy");
            }
        }
    }
}
