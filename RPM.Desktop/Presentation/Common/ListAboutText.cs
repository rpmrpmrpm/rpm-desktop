using RPM.Core.Library;

using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// What a list is and who is on it, in one sentence: a mood's sentence (<see cref="MoodBlurbText"/>), then
/// "Featuring" and the first artists, with the rest counted.
///
/// <para><b>Two screens write it, and they must word it the same way.</b> The main window's playlist page
/// prints it under the list's name, and Pegasus's list page prints it over the keys, as the TV and the
/// phones do. Both read it from the rows they show, not from the library again: the rows are the list, and
/// a second reading could disagree with the tracklist on the same screen.</para>
/// </summary>
public static class ListAboutText
{
    /// <summary>
    /// The sentence, or null when there is nothing to say: no mood sentence, and no song that names an
    /// artist. An untagged folder added to a list has titles and no credits, which is a normal state.
    /// </summary>
    /// <param name="blurb">The mood's sentence, or null for a list that has none.</param>
    /// <param name="artists">The artist of each song, in list order.</param>
    /// <param name="named">How many artists are named before the rest are counted.</param>
    public static string? Of(string? blurb, IEnumerable<string?> artists, int named)
    {
        // Ask for exactly the names that the sentence prints. The count at the end does not depend on
        // this: asking for more names only moves artists from the "more" side of the total to the named
        // side.
        var featured = PlaylistFeatures.Of(artists, named);
        if (featured.Named.Count == 0)
            return blurb;

        var names = featured.Named.Take(named).ToList();
        var more = featured.Named.Count + featured.More - names.Count;

        var joined = string.Join(", ", names);
        var featuring = more > 0
            ? Loc.Format("Playlists_FeaturingMore", joined, more)
            : Loc.Format("Playlists_Featuring", joined);

        // The description comes first and the credits after it: what the list is matters more than who
        // is on it, and a reader who wants the names reads on.
        return blurb is null ? featuring : $"{blurb} {featuring}";
    }
}
