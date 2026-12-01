using RPM.Core.Library;

namespace RPM.Desktop.Services.Library;

/// <summary>
/// The one door through which a play of a LIST is counted, whichever surface started it: the playlists tree and
/// its tiles, the list's own page (Play, Shuffle, Mix, a song in it, Start DJ here), Pegasus's list screens and
/// RPaMp's library pane. One door, so they cannot drift apart about what counts or what it is counted under.
///
/// <para><b>What counts.</b> The listener STARTS a list: its Play key, Shuffle, a mix or DJ set of it, or a song
/// inside its own page that plays the list on from there. One play per start. Opening the page, Add to queue,
/// Play next and adding songs to a list are not plays, and their callers do not come here.</para>
///
/// <para><b>Only the listener's own collection.</b> A borrowed shelf's lists are somebody else's, and their node
/// ids name rows in that computer's tree, not this one's. So nothing is counted while one is on screen, and the
/// count is always written to the own mirror (<see cref="LibraryService.Db"/>), never to the shelf.</para>
///
/// <para><b>Quietly, after the music has started.</b> The write goes to the pool, so a mirror busy with a long
/// pass cannot hold up the press; and a count that cannot be written is dropped, because a list must never fail
/// to play over housekeeping. The time is taken at the press, not at the write.</para>
///
/// <para>The count is this library's own running total (<see cref="LibraryDatabase.NotePlaylistPlayed"/>). The
/// cloud pass sends it to the listener's other devices and takes theirs in (CloudSyncService.ListPlays).</para>
/// </summary>
public static class ListPlayCounter
{
    /// <summary>Counts a play of one of the library's generated lists.</summary>
    public static void Generated(LibraryService library, SmartPlaylistId id) =>
        Note(library, PlaylistPlayKind.Generated, LibraryDatabase.PlaylistKey(id));

    /// <summary>Counts a play of a list the listener made, by its node in the own tree.</summary>
    public static void Kept(LibraryService library, long nodeId) =>
        Note(library, PlaylistPlayKind.Kept, nodeId.ToString(System.Globalization.CultureInfo.InvariantCulture));

    private static void Note(LibraryService? library, PlaylistPlayKind kind, string key)
    {
        if (library is null || !library.IsOpen || library.IsPeerView || string.IsNullOrWhiteSpace(key))
            return;

        LibraryDatabase db;
        try
        {
            db = library.Db;
        }
        catch (InvalidOperationException)
        {
            return;   // a collection that closed between the check and the read
        }

        var at = DateTime.UtcNow.Ticks;
        _ = Task.Run(() =>
        {
            try
            {
                db.NotePlaylistPlayed(kind, key, at);
            }
            catch
            {
                // A count that cannot be written is not a reason for anything to go wrong. The mirror may have
                // been closed under the write by a collection change.
            }
        });
    }
}
