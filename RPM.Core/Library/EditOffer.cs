namespace RPM.Core.Library;

/// <summary>
/// Whether the menus offer the editors for some tracks: Edit track, Edit album, the edit of several
/// tracks, Recognise, Name tracks and Split, and the track step of a release lookup. All of them change
/// the tags. Every menu asks this one rule, so the album menu, the song menu and the library table
/// cannot disagree.
/// </summary>
/// <remarks>
/// <para>Not offered on a borrowed shelf: the files are on another computer.</para>
/// <para>Not offered when any of the tracks is in linked storage. rpm only reads the person's Dropbox or
/// OneDrive, and the tags of those tracks are not edited in rpm. One linked track is enough, so an edit
/// never changes only part of a record.</para>
/// </remarks>
public static class EditOffer
{
    /// <param name="borrowed">The tracks are on somebody else's shelf.</param>
    /// <param name="linked">For each track, whether its file is in the person's linked storage
    /// (<see cref="LibraryTrack.IsLinked"/>).</param>
    public static bool For(bool borrowed, IEnumerable<bool> linked)
    {
        ArgumentNullException.ThrowIfNull(linked);
        return !borrowed && !linked.Any(isLinked => isLinked);
    }
}
