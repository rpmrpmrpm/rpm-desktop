using RPM.Core.Cloud;
using RPM.Core.Library;

namespace RPM.Desktop.Services.Cloud;

public sealed partial class CloudSyncService
{
    /// <summary>
    /// Lists each row marked for a copy as a copy of the same audio (<see cref="CloudCopies.MakeAsync"/>), and
    /// says what happened: one log line with the counts, and one entry per row in the cloud activity log. A
    /// copy that was not made then shows on the Errors card, and a later copy that was made takes it off,
    /// in the same way as an upload.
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
            if (db.FindById(result.TrackId) is not { } row) return;

            var (outcome, sentence, fullError) = result.Outcome switch
            {
                CopyOutcome.Made => (CloudOutcome.Done, (string?)null, (string?)null),
                CopyOutcome.Full => (CloudOutcome.Failed, Loc.Get("Cloud_StorageFull"),
                    $"A copy of {result.From} as {result.RpmId} does not fit the account's storage."),
                CopyOutcome.SourceGone => (CloudOutcome.Failed, Loc.Get("Cloud_FailUnknown"),
                    $"The store no longer lists {result.From}, the audio to copy as {result.RpmId}."),
                CopyOutcome.Refused => (CloudOutcome.Failed, Loc.Get("Cloud_FailUnknown"),
                    $"The store refused to list {result.From} again as {result.RpmId}."),
                _ => (CloudOutcome.Failed, Loc.Get("Cloud_FailUnknown"),
                    result.Error is { } error ? CloudFailure.InFull(error) : null),
            };

            if (result.Outcome is CopyOutcome.Failed && result.Error is { } thrown)
                _log.LogWarning(thrown, "[Cloud] Could not list {RpmId} as a copy of {From}", result.RpmId, result.From);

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
