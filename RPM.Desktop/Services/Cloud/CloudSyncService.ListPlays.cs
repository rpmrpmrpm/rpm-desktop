using System.Globalization;
using RPM.Core.Cloud;
using RPM.Core.Library;

namespace RPM.Desktop.Services.Cloud;

/// <summary>
/// How often each list has been played, kept in step between the listener's computers, phones and televisions,
/// so the home screen's quick selection offers the list played last ANYWHERE.
///
/// <para>The same leg as <see cref="SyncPlaysAsync"/>, over the lists instead of the songs. Pull first, then
/// push. What is pushed is this library's own totals, under the same device id as its play totals and its
/// listens (<see cref="LibraryDatabase.PlaysDevice"/>). What is pulled is kept beside this library's own rows,
/// and the quick selection reads the two added up (see LibraryDatabase.PlaylistPlaysShared).</para>
///
/// <para>A failure either way is logged and left for the next pass. A count is housekeeping: nothing waits on
/// it, and no list ever fails to play over it.</para>
/// </summary>
public sealed partial class CloudSyncService
{
    /// <summary>Reports per pass. A library with more changed lists than one report holds sends the rest over a
    /// few, which a listener's lists never come near.</summary>
    private const int ListPlayReportsPerPass = 5;

    /// <summary>Runs after <see cref="SyncListensAsync"/>, at the same moments and on the same own library.</summary>
    private async Task SyncListPlaysAsync(LibraryDatabase db, CancellationToken ct)
    {
        var mine = db.PlaysDevice;

        // ── in ──
        try
        {
            var cursor = long.TryParse(
                db.GetMeta(LibraryDatabase.ListPlaysCursorKey), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var seen) ? seen : 0;

            var theirs = await _cloud.ListListPlaysAsync(cursor, ct);

            var taken = db.ApplyForeignListPlays(
                mine,
                [.. theirs.Select(r => new ForeignListPlay(
                    r.Key, r.DeviceId, (int)Math.Clamp(r.Plays, 0, int.MaxValue), ListPlayKeys.Ticks(r.LastPlayedAt)))]);

            // The cursor moves on what ARRIVED, as the plays leg's does. Most of it is this library's own rows, which
            // are dropped, and a cursor that waited for an applied row would ask for them again on every pass.
            if (theirs.Count > 0)
                db.SetMeta(
                    LibraryDatabase.ListPlaysCursorKey,
                    theirs.Max(r => r.UpdatedAt).ToString(CultureInfo.InvariantCulture));

            if (taken > 0)
                _log.LogInformation("[Cloud] {Count} list play counts arrived from other devices", taken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The push still runs: this library's own totals do not wait on reading the others'.
            _log.LogDebug(ex, "[Cloud] Could not read the list play counts");
        }

        // ── out ──
        for (var report = 0; report < ListPlayReportsPerPass && !ct.IsCancellationRequested; report++)
        {
            var due = db.ListPlaysToSend(RpmCloudClient.ListPlaysPerReport);
            if (due.Count == 0)
                return;

            try
            {
                await _cloud.PutListPlaysAsync(
                    mine,
                    [.. due.Select(r => (r.Key, r.Plays, ListPlayKeys.UnixMs(r.LastPlayedUtcTicks)))],
                    ct);

                // The rows as they were SENT. A play counted since the read is still unsent and goes next pass.
                db.NoteListPlaysSent(due);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Kept unsent and sent again on the next pass. Totals make a second send harmless.
                _log.LogDebug(ex, "[Cloud] Could not send the list play counts");
                return;
            }

            if (due.Count < RpmCloudClient.ListPlaysPerReport)
                return;
        }
    }
}
