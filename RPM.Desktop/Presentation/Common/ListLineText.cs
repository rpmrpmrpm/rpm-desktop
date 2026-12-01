using RPM.Core.Library;

using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// The words of the line under a playlist's name on a wall of playlists (<see cref="ListLine"/>).
///
/// <para>The playlists pane's grid and Pegasus's playlists screen both print it. The rule that picks the line
/// is in the core, beside the other rules about lists. This class only holds the wording, which is
/// localised.</para>
/// </summary>
public static class ListLineText
{
    /// <summary>The words for a line, or null for <see cref="ListLineKind.Holding"/>. That line is about how
    /// much the list holds, and each screen says it in its own way: the playlists pane with
    /// <see cref="Holding"/>, Pegasus with the song count alone, as the television does.</summary>
    public static string? For(ListLine line) => line.Kind switch
    {
        ListLineKind.Folder => Loc.Get("Playlists_RowFolder"),
        ListLineKind.Playlist => Loc.Get("Home_QuickPlaylist"),
        ListLineKind.PlaylistBy => Loc.Format("Playlists_RowBy", line.Text ?? ""),
        ListLineKind.Genre => line.Text ?? "",
        ListLineKind.MoodList => Loc.Get("Playlists_RowMood"),
        _ => null,
    };

    /// <summary>
    /// How much a list holds. Example: "24 songs  ·  1 hour, 32 minutes". This is the phones' wording
    /// (<c>PlaylistWords.holding</c> on the iPhone, <c>holding</c> on Android). The length is left out when it
    /// is not known.
    /// </summary>
    public static string Holding(int songs, double seconds)
    {
        var said = Songs(songs);
        var minutes = PaneStats.WholeMinutes(seconds);
        if (minutes <= 0)
            return said;

        var hours = minutes / 60;
        var rest = minutes % 60;
        var length = hours < 1
            ? minutes == 1 ? Loc.Get("Rpm_Playlists_LenMinuteOne") : Loc.Format("Playlists_LenMinutes", minutes)
            : hours == 1 ? Loc.Format("Rpm_Playlists_LenHourOne", rest) : Loc.Format("Playlists_LenHours", hours, rest);
        return said + "  ·  " + length;
    }

    /// <summary>
    /// The name of the person whose collection is shown, for the line under a list somebody made: the
    /// lender's on a borrowed shelf (<see cref="Services.Sharing.PeerNames.Lender"/>), the signed-in account's
    /// own name otherwise. Null when it is not known, for example when nobody is signed in.
    /// </summary>
    /// <remarks>UI thread: it asks the services.</remarks>
    /// <param name="borrowed">Whether the collection shown is somebody else's.</param>
    public static string? Owner(bool borrowed)
    {
        if (borrowed)
            return Services.Sharing.PeerNames.Lender() is { Length: > 0 } lender ? lender : null;

        return App.Services.GetService<Services.Account.AuthService>()?.DisplayName is { Length: > 0 } name
            ? name
            : null;
    }

    /// <summary>"1 song", "24 songs".</summary>
    public static string Songs(int songs) =>
        songs == 1 ? Loc.Get("Stats_SongsOne") : Loc.Format("Stats_Songs", songs);
}
