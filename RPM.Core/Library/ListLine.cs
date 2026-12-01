using RPM.Core.Metadata;

namespace RPM.Core.Library;

/// <summary>What the quiet line under a playlist's name says. See <see cref="ListLine"/>.</summary>
public enum ListLineKind
{
    /// <summary>"Folder".</summary>
    Folder,

    /// <summary>"Playlist": a list somebody made, when the name of the collection's owner is not known.</summary>
    Playlist,

    /// <summary>"Playlist by {0}": a list somebody made, with the name of the collection's owner.</summary>
    PlaylistBy,

    /// <summary>The genre a mood list is cut to, as the genres wall names it.</summary>
    Genre,

    /// <summary>"Mood playlist": a mood, or a decade, cut across every genre.</summary>
    MoodList,

    /// <summary>How much the list holds: its songs, and how long they play. The lists about listening say
    /// this, because their names already say what they are.</summary>
    Holding,
}

/// <summary>
/// The line under a playlist's name on a wall of playlists, where a record shows its artist. It says what kind
/// of row it is. The iPhone (<c>PlaylistRow.byline</c>), the Android phone and the Android TV playlist walls
/// (<c>listKindLine</c>) show the same line, decided by the same rule:
///
/// <list type="bullet">
/// <item>A folder says that it is a folder.</item>
/// <item>A list somebody made names the person whose collection is shown. With no name known, it says only
/// that it is a playlist.</item>
/// <item>A mood list names the genre it is cut to. A list cut across all genres (a whole mood, or a decade)
/// says that it is a mood list.</item>
/// <item>Every other generated list is about listening, not about sound. It says how much it holds.</item>
/// </list>
///
/// <para>The desktop generates more lists about listening than it sends to the phones (Most played, Recently
/// added and others). They are all outside <see cref="SmartPlaylists.Moods"/>, so they get the same line as
/// the listening lists the phones know.</para>
///
/// <para>This decides the kind of line only. The words are interface text, and the caller writes them.</para>
/// </summary>
/// <param name="Kind">What the line says.</param>
/// <param name="Text">The name the line carries: the owner for <see cref="ListLineKind.PlaylistBy"/>, the
/// genre for <see cref="ListLineKind.Genre"/>. Null for every other kind.</param>
public readonly record struct ListLine(ListLineKind Kind, string? Text = null)
{
    /// <summary>The line under a folder of any kind: one somebody made, or one of the app's own.</summary>
    public static ListLine Folder { get; } = new(ListLineKind.Folder);

    /// <summary>The line under one list.</summary>
    /// <param name="generated">Which generated list this is, or null for a list somebody made. A borrowed copy of
    /// the owner's generated list passes the list it is a copy of.</param>
    /// <param name="owner">The name of the person whose collection is shown: the listener's own name on their
    /// own collection, the lender's on a borrowed one. Null or empty when it is not known.</param>
    public static ListLine Of(SmartPlaylistId? generated, string? owner)
    {
        if (generated is not { } id)
            return owner?.Trim() is { Length: > 0 } name
                ? new ListLine(ListLineKind.PlaylistBy, name)
                : new ListLine(ListLineKind.Playlist);

        if (!SmartPlaylists.Moods.Contains(id.Kind) && !id.IsWithinDecade)
            return new ListLine(ListLineKind.Holding);

        // The genres wall's name for it, so a list and the wall call the same music by the same name.
        if (id.Genre?.Trim() is { Length: > 0 } genre)
            return new ListLine(ListLineKind.Genre, Genres.Match(genre) ?? genre);

        return new ListLine(ListLineKind.MoodList);
    }
}
