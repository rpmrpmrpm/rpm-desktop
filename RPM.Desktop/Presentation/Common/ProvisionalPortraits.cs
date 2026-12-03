namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// The artists whose picture on screen was chosen from a partial artwork answer (see ArtistPortraits). That
/// choice is shown and not kept: the source still being asked may have a better photograph, or the only one.
/// When the whole answer for one of these artists is kept, <see cref="Rechosen"/> tells the screens that show
/// the artist, and they choose again and move to the new picture.
///
/// <para>Each artist is told once per partial choice. The mark and the whole answer can arrive in either order
/// (the choice measures pictures, which can take longer than the re-ask), so a mark made when the whole answer
/// is already kept tells at once.</para>
/// </summary>
internal sealed class ProvisionalPortraits(Func<string, string?, bool> wholeKept)
{
    private readonly HashSet<string> _artists = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The artist's whole artwork answer is kept now, and the picture shown for them was chosen from a
    /// part. Raised on a worker thread.</summary>
    public event Action<string>? Rechosen;

    /// <summary>The picture shown for this artist was chosen from a partial answer about this artist and
    /// album. Call it after the choice is finished, so a screen told at once does not get the same choice
    /// again.</summary>
    public void Mark(string artist, string? album)
    {
        lock (_artists) _artists.Add(artist);
        if (wholeKept(artist, album))
            Arrived(artist);
    }

    /// <summary>The whole artwork answer for this artist is kept.</summary>
    public void Arrived(string artist)
    {
        bool marked;
        lock (_artists) marked = _artists.Remove(artist);
        if (marked)
            Rechosen?.Invoke(artist);
    }
}
