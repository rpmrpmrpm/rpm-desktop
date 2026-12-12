namespace RPM.Core.Migration;

/// <summary>An artist among the most played, or among those with the most tracks.</summary>
public sealed record ArtistTally(string Name, int Tracks, long Plays);

/// <summary>How many tracks are from the ten years that start at <paramref name="Decade"/> (1990 for the
/// nineties).</summary>
public sealed record DecadeTally(int Decade, int Tracks);

/// <summary>A playlist folder of the other app, with the folders and playlists directly in it, in the order
/// the other app gave them. The top of the tree has no name.</summary>
public sealed record PlaylistFolder(string Name, IReadOnlyList<PlaylistFolder> Folders, IReadOnlyList<SourcePlaylist> Playlists)
{
    /// <summary>The playlists in this folder and in every folder inside it.</summary>
    public int Count => Playlists.Count + Folders.Sum(f => f.Count);
}

/// <summary>
/// What the import window shows about a library: how big it is, what comes along with the tracks, who is
/// played most, the playlists in their folders, and the years of the music. Everything is counted from what
/// the reader found; nothing is read again.
///
/// <para><paramref name="LastPlayed"/> and <paramref name="Added"/> count the tracks that have that date.</para>
///
/// <para>The web app counts the same way (src/migration/facts.ts); change both.</para>
/// </summary>
public sealed record LibraryFacts(
    int Tracks,
    int Albums,
    int Artists,
    double Seconds,
    long Bytes,
    IReadOnlyList<string> Formats,
    int Rated,
    int Favourites,
    long Plays,
    int LastPlayed,
    int Added,
    int Playlists,
    IReadOnlyList<ArtistTally> TopArtists,
    bool TopByPlays,
    IReadOnlyList<DecadeTally> Decades,
    PlaylistFolder PlaylistFolders)
{
    /// <summary>The most formats named, and the most artists listed.</summary>
    private const int FormatsShown = 3;
    private const int ArtistsShown = 5;

    /// <summary>A year before this is a mistake in the tags, not a recording.</summary>
    private const int FirstYear = 1900;

    /// <summary>The facts of the whole library.</summary>
    public static LibraryFacts Of(SourceLibrary library)
    {
        ArgumentNullException.ThrowIfNull(library);
        return Of(library, library.Tracks);
    }

    /// <summary>The facts of the tracks in <paramref name="sourceIds"/> only, such as the tracks that are in
    /// rpm after an import. The playlists are the library's.</summary>
    public static LibraryFacts Of(SourceLibrary library, IReadOnlySet<string> sourceIds)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(sourceIds);
        return Of(library, library.Tracks.Where(t => sourceIds.Contains(t.SourceId)).ToList());
    }

    private static LibraryFacts Of(SourceLibrary library, IReadOnlyList<SourceTrack> tracks)
    {
        var albums = new HashSet<string>(StringComparer.Ordinal);
        var artists = new Dictionary<string, (string Name, int Tracks, long Plays)>(StringComparer.Ordinal);
        var formats = new Dictionary<string, int>(StringComparer.Ordinal);
        var decades = new SortedDictionary<int, int>();
        double seconds = 0;
        long bytes = 0, plays = 0;
        int rated = 0, favourites = 0, lastPlayed = 0, added = 0;

        foreach (var track in tracks)
        {
            seconds += track.DurationSeconds;
            bytes += track.SizeBytes;
            plays += track.Plays;
            if (track.Rating > 0)
                rated++;
            if (track.Favorite)
                favourites++;
            if (track.LastPlayed is not null)
                lastPlayed++;
            if (track.Added is not null)
                added++;

            var album = Key(track.Album);
            if (album.Length > 0)
                albums.Add(Key(Blank(track.AlbumArtist) ? track.Artist : track.AlbumArtist) + "|" + album);

            var artist = Key(track.Artist);
            if (artist.Length > 0)
            {
                var seen = artists.TryGetValue(artist, out var tally) ? tally : (track.Artist.Trim(), 0, 0L);
                artists[artist] = (seen.Item1, seen.Item2 + 1, seen.Item3 + track.Plays);
            }

            if (Format(track.File) is { Length: > 0 } format)
                formats[format] = formats.GetValueOrDefault(format) + 1;

            if (track.Year >= FirstYear)
                decades[track.Year / 10 * 10] = decades.GetValueOrDefault(track.Year / 10 * 10) + 1;
        }

        var byPlays = plays > 0;
        var top = artists.Values
            .Where(a => !byPlays || a.Plays > 0)
            .OrderByDescending(a => byPlays ? a.Plays : a.Tracks)
            .ThenByDescending(a => a.Tracks)
            .ThenBy(a => a.Name, StringComparer.Ordinal)
            .Take(ArtistsShown)
            .Select(a => new ArtistTally(a.Name, a.Tracks, a.Plays))
            .ToList();

        return new LibraryFacts(
            tracks.Count,
            albums.Count,
            artists.Count,
            seconds,
            bytes,
            formats.OrderByDescending(f => f.Value).ThenBy(f => f.Key, StringComparer.Ordinal).Take(FormatsShown).Select(f => f.Key).ToList(),
            rated,
            favourites,
            plays,
            lastPlayed,
            added,
            library.Playlists.Count,
            top,
            byPlays,
            Columns(decades),
            Tree(library.Playlists));
    }

    /// <summary>Every decade from the first to the last with music, so a chart of them has no holes.</summary>
    private static List<DecadeTally> Columns(SortedDictionary<int, int> decades)
    {
        if (decades.Count == 0)
            return [];
        var columns = new List<DecadeTally>();
        for (var decade = decades.Keys.First(); decade <= decades.Keys.Last(); decade += 10)
            columns.Add(new DecadeTally(decade, decades.GetValueOrDefault(decade)));
        return columns;
    }

    private static PlaylistFolder Tree(IReadOnlyList<SourcePlaylist> playlists)
    {
        var root = new Node("");
        foreach (var playlist in playlists)
        {
            var node = root;
            foreach (var name in playlist.Folder)
                node = node.Child(name);
            node.Playlists.Add(playlist);
        }
        return root.Freeze();
    }

    // A folder while the tree is built. Folders of the same name in one folder are one folder.
    private sealed class Node(string name)
    {
        private readonly List<Node> _folders = [];

        public List<SourcePlaylist> Playlists { get; } = [];

        public Node Child(string folder)
        {
            if (_folders.Find(f => f.Name == folder) is { } found)
                return found;
            var made = new Node(folder);
            _folders.Add(made);
            return made;
        }

        public string Name => name;

        public PlaylistFolder Freeze() => new(name, _folders.Select(f => f.Freeze()).ToList(), Playlists);
    }

    /// <summary>The file's extension in capitals, without the dot, or "" when it has none.</summary>
    private static string Format(SourceFile file)
    {
        var extension = file switch
        {
            LocalFile local => Path.GetExtension(local.Path),
            RemoteFile remote => remote.Extension,
            _ => "",
        };
        return extension.TrimStart('.').ToUpperInvariant();
    }

    private static bool Blank(string value) => string.IsNullOrWhiteSpace(value);

    private static string Key(string value) => value.Trim().ToLowerInvariant();
}
