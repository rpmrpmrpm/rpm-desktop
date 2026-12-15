namespace RPM.Core.Migration;

/// <summary>
/// How many of a source library's files this computer can open where they are. The import offers to keep
/// files in their current location only when some can be opened. A media server's files can be on this
/// computer too: the server runs here, or its music folder is shared and mounted at the same path.
/// </summary>
public static class FilesOnThisComputer
{
    /// <summary>The most tracks looked at. A library can be large, and its folders can be on a network
    /// disk where each look takes time.</summary>
    public const int Sample = 32;

    /// <summary>
    /// The share, from 0 to 1, of a sample of the tracks whose file this computer can open at the path the
    /// source gives. The sample is spread over the whole list. A media server's track with no path counts
    /// as not here. Reads the disk: call it off the UI thread.
    /// </summary>
    public static double Share(SourceLibrary library) =>
        Share(library, path => LocalPaths.Find(path) is not null);

    /// <summary>The same, with the file lookup replaced (for tests).</summary>
    internal static double Share(SourceLibrary library, Func<string, bool> found)
    {
        ArgumentNullException.ThrowIfNull(library);
        var tracks = library.Tracks;
        var looked = Math.Min(Sample, tracks.Count);
        if (looked == 0)
            return 0;

        var here = 0;
        for (var i = 0; i < looked; i++)
        {
            var path = tracks[(int)((long)i * tracks.Count / looked)].File switch
            {
                LocalFile local => local.Path,
                RemoteFile remote => remote.ServerPath,
                _ => null,
            };
            if (path is not null && found(path))
                here++;
        }
        return (double)here / looked;
    }
}
