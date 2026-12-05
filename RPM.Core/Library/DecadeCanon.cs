using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace RPM.Core.Library;

/// <summary>One song of a decade's best-of list, as it was written down: who made it, what it is called,
/// and the year it first came out.</summary>
public readonly record struct CanonSong(string Artist, string Title, int Year);

/// <summary>
/// One song on the shelf, as the decade lists read it.
/// </summary>
/// <param name="RelativePath">Where it is. This is what a composed list is made of.</param>
/// <param name="Folder">The record it is on, for the turn-taking.</param>
/// <param name="Artist">The track's credit, or null.</param>
/// <param name="AlbumArtist">The record's credit, or null. It is read where the track names nobody.</param>
/// <param name="Title">The song's title as tagged, or null.</param>
/// <param name="Year">The year on the tag, or zero.</param>
/// <param name="WorldPlays">How much of the world plays it. Null is a song nobody has asked about yet,
/// which is not the same as zero. See <c>LibraryDatabase.SaveWorldPlays</c>.</param>
/// <param name="Composer">The composer, or null. A canon names a classical piece by its composer, while
/// the track is credited to the orchestra that plays it.</param>
public sealed record DecadeTrack(
    string RelativePath, string Folder, string? Artist, string? AlbumArtist, string? Title, int Year, long? WorldPlays,
    string? Composer = null);

/// <summary>
/// The best-of lists of each decade, and of each genre within a decade, and how they are matched against a
/// collection.
///
/// <para><b>Why a written list, and not only the chart.</b> The chart ranks a collection's songs of one decade
/// by how much the world plays them (<c>tracks.world_plays</c>). That is a good answer for the songs it has
/// figures for, but it knows nothing about which songs DEFINED a decade. "Best of the 80's" should open on the
/// songs everybody means by the eighties. So each list starts with its canon, the songs written down in
/// <c>scripts/decade-canon.json</c> in the <c>rpm</c> repo, in the order they were written. Only the songs this
/// collection holds are played. The chart fills the rest of the list.</para>
///
/// <para><b>The artist stands in for a missing song.</b> When a collection holds an artist from the canon
/// but not the song that was named, it plays another song by that artist from the same decade: the one the
/// world plays most. A listener who owns the band's other record still hears the band where the list says
/// it belongs.</para>
///
/// <para>A genre in a decade is offered only where a canon was written for it. A genre that did not exist yet
/// (trap in the sixties) has no canon, so it has no list, and no article that would have to pretend
/// otherwise.</para>
/// </summary>
public static partial class DecadeCanon
{
    /// <summary>The canon of one decade, or of one genre in it, most essential first. Empty where none was
    /// written.</summary>
    /// <param name="decade">The first year of the decade.</param>
    /// <param name="genre">One of <see cref="Metadata.Genres.All"/>, or null for the whole decade.</param>
    public static IReadOnlyList<CanonSong> For(int decade, string? genre)
        => Lists.TryGetValue(Key(decade, genre), out var songs) ? songs : [];

    /// <summary>Whether a list was written for this decade, or for this genre in it.</summary>
    public static bool HasList(int decade, string? genre) => Lists.ContainsKey(Key(decade, genre));

    /// <summary>The genres a list was written for in one decade, in the order of
    /// <see cref="Metadata.Genres.All"/>.</summary>
    public static IReadOnlyList<string> GenresIn(int decade)
        => [.. Metadata.Genres.All.Where(genre => HasList(decade, genre))];

    /// <summary>
    /// The string key of the article about one decade, or about one genre in it.
    ///
    /// <para>The articles are interface text, so they live in <c>strings.json</c> with every other string, in
    /// every language the apps speak. Every head computes the same key from the decade and the genre. The
    /// phones compute it in their own code too; change all three together.</para>
    /// </summary>
    public static string ArticleKey(int decade, string? genre)
        => genre is null
            ? string.Create(CultureInfo.InvariantCulture, $"DecadeArticle_{decade}")
            : string.Create(CultureInfo.InvariantCulture, $"DecadeArticle_{decade}_{Slug(genre)}");

    /// <summary>A genre as a part of a string key: its letters and digits, each word starting with a capital.
    /// "Hip-Hop / Rap" is "HipHopRap", and "R&amp;B" is "RB".</summary>
    public static string Slug(string genre)
    {
        ArgumentNullException.ThrowIfNull(genre);

        var slug = new StringBuilder(genre.Length);
        var wordStart = true;
        foreach (var c in genre)
        {
            if (!char.IsAsciiLetterOrDigit(c))
            {
                wordStart = true;
                continue;
            }
            slug.Append(wordStart ? char.ToUpperInvariant(c) : c);
            wordStart = false;
        }
        return slug.ToString();
    }

    private static (int, string) Key(int decade, string? genre) => (decade, genre ?? "");

    /// <summary>
    /// Whether a genre's canon names its pieces by their composers: classical and new music, film and game scores.
    /// A composer may stand in for a missing piece there. See the <c>composers</c> argument of
    /// <see cref="Compose"/>.
    /// </summary>
    public static bool NamesComposers(string? genre)
        => genre is "Classical" or "Neo-Classical" or "Opera" or "Avant-Garde" or "Soundtrack" or "Video Game";

    /// <summary>
    /// One list: the canon songs the collection holds, then the chart.
    ///
    /// <para><b>The canon, in its own order.</b> For each song: the collection's copy of it, wherever it is
    /// filed. A remaster on a later compilation is still the song, so the year on the tag is not asked here.
    /// If there are several copies, the plain one wins over a live take or a remix, a copy dated in the decade
    /// wins over a later reissue, and then the one the world plays most. Where the collection holds the artist
    /// but not the song, the artist's most-played song of the same decade stands in. That one must be dated in
    /// the decade, because nothing else says it belongs there.</para>
    ///
    /// <para><b>Then the chart</b>, up to <paramref name="most"/>: the decade's songs that the world plays, with
    /// the records taking turns (<see cref="RecordTurns"/>). In a genre's list only that genre's records
    /// count. A song already played from the canon is not played again from another record.</para>
    /// </summary>
    /// <param name="canon">The canon, most essential first.</param>
    /// <param name="shelf">The collection, read by <see cref="DecadeShelf"/>.</param>
    /// <param name="decade">The first year of the decade.</param>
    /// <param name="chartFolders">The records the chart may draw from, or null for every record.</param>
    /// <param name="most">How long the list may be.</param>
    /// <param name="composers">Whether a composer may stand in for a missing piece with another of their works,
    /// as a performer does. Only on the lists whose canon names composers (see <see cref="NamesComposers"/>). On
    /// every other list a composer credit finds the named song and nothing else: songwriter tags are often wrong,
    /// and a cover by somebody else would otherwise stand in for the artist.</param>
    /// <returns>The paths, in list order.</returns>
    public static IReadOnlyList<string> Compose(
        IReadOnlyList<CanonSong> canon, DecadeShelf shelf, int decade,
        IReadOnlySet<string>? chartFolders, int most, bool composers = false)
    {
        ArgumentNullException.ThrowIfNull(canon);
        ArgumentNullException.ThrowIfNull(shelf);

        bool InDecade(DecadeTrack t) => t.Year >= decade && t.Year < decade + 10;

        var taken = new List<string>(most);
        var usedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var usedSongs = new HashSet<(string Artist, string Title)>();

        // Each line of the canon folded once, as both loops below read every line.
        var lines = new (IReadOnlyList<string> Artists, string Title)[canon.Count];
        for (var i = 0; i < canon.Count; i++)
            lines[i] = (ArtistKeys(canon[i].Artist), TitleKey(canon[i].Title));

        // The canon's own songs, so a stand-in does not take a song that a later line of the canon names.
        var named = new HashSet<(string, string)>();
        foreach (var (artists, title) in lines)
            foreach (var artist in artists)
                named.Add((artist, title));

        foreach (var (artists, title) in lines)
        {
            if (taken.Count >= most)
                break;

            if (title.Length == 0)
                continue;

            // The whole credit first, then the main artist without the guests.
            var (artist, tracks) = artists
                .Select(key => (key, tracks: shelf.ByArtist(key)))
                .FirstOrDefault(found => found.tracks.Count > 0);
            if (tracks is null || usedSongs.Contains((artist, title)))
                continue;

            // The artist's own copy before one found only through its composer credit.
            var copy = tracks
                .Where(t => t.TitleKey == title && !usedPaths.Contains(t.Track.RelativePath))
                .OrderBy(t => t.PerformerKeys.Contains(artist) ? 0 : 1)
                .ThenBy(t => t.IsVersion ? 1 : 0)
                .ThenBy(t => InDecade(t.Track) ? 0 : 1)
                .ThenByDescending(t => t.Track.WorldPlays ?? -1)
                .ThenBy(t => t.Track.RelativePath, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            copy ??= tracks
                .Where(t => InDecade(t.Track)
                            && (composers || t.PerformerKeys.Contains(artist))
                            && t.TitleKey.Length > 0
                            && !usedPaths.Contains(t.Track.RelativePath)
                            && !usedSongs.Contains((artist, t.TitleKey)))
                .OrderBy(t => named.Contains((artist, t.TitleKey)) ? 1 : 0)
                .ThenBy(t => t.IsVersion ? 1 : 0)
                .ThenByDescending(t => t.Track.WorldPlays ?? -1)
                .ThenBy(t => t.Track.RelativePath, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            if (copy is null)
                continue;

            taken.Add(copy.Track.RelativePath);
            usedPaths.Add(copy.Track.RelativePath);
            usedSongs.Add((artist, title));
            usedSongs.Add((artist, copy.TitleKey));
        }

        if (taken.Count >= most)
            return taken;

        // "world_plays > 0", as the chart has always asked: zero is a song the world does not play, and null
        // is a song nobody has asked about yet. Neither is a chart entry.
        var chart = shelf.SongsIn(decade)
            .Where(t => t.Track.WorldPlays > 0
                        && (chartFolders is null || chartFolders.Contains(t.Track.Folder))
                        && !usedPaths.Contains(t.Track.RelativePath)
                        && !t.ArtistKeys.Any(artist => usedSongs.Contains((artist, t.TitleKey))))
            .OrderByDescending(t => t.Track.WorldPlays)
            .ThenBy(t => t.Track.RelativePath, StringComparer.Ordinal);

        foreach (var t in RecordTurns.Taken(chart, t => t.Track.Folder))
        {
            if (taken.Count >= most)
                break;
            taken.Add(t.Track.RelativePath);
        }

        return taken;
    }

    // ── how a credit and a title are compared ──

    /// <summary>Where a guest list starts in a credit: "feat.", "ft.", "featuring" and "with".</summary>
    [GeneratedRegex(@"\s+(feat\.?|ft\.?|featuring|with)\s+.*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Guests();

    /// <summary>Anything in brackets: "(Remastered 2009)", "[Live]", and the "(I Can't Get No)" that some
    /// titles start with. It is removed on both sides, so the two still agree.</summary>
    [GeneratedRegex(@"\([^)]*\)|\[[^\]]*\]", RegexOptions.CultureInvariant)]
    private static partial Regex Bracketed();

    /// <summary>A suffix after a spaced dash: "Song - 2011 Remaster", "Song - Single Version".</summary>
    [GeneratedRegex(@"\s+[-–—]\s+.*$", RegexOptions.CultureInvariant)]
    private static partial Regex DashSuffix();

    /// <summary>Words in a title that mark another take of a song rather than the song as it is known.</summary>
    [GeneratedRegex(
        @"\b(live|demo|remix|mix|edit|instrumental|karaoke|acoustic|version|session|take|mono|unplugged)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VersionWords();

    /// <summary>
    /// The keys a credit is found under: the whole credit, then the main artist without the guests. Both are
    /// folded: case, accents, punctuation and a leading "The" are dropped, and "&amp;" reads as "and". So "The
    /// Beatles" is "Beatles", and "Simon &amp; Garfunkel" is "Simon and Garfunkel".
    /// </summary>
    public static IReadOnlyList<string> ArtistKeys(string? credit)
    {
        if (string.IsNullOrWhiteSpace(credit))
            return [];

        var whole = FoldArtist(credit);
        var main = FoldArtist(Guests().Replace(credit, ""));
        return whole.Length == 0 ? []
            : main.Length == 0 || main == whole ? [whole]
            : [whole, main];
    }

    /// <summary>A title, folded so that two taggings of one song agree: brackets and a dashed suffix are
    /// removed, then case, accents and punctuation.</summary>
    public static string TitleKey(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return "";

        var bare = DashSuffix().Replace(Bracketed().Replace(title, " "), "");
        var key = Fold(bare);

        // A title that is all brackets ("(Untitled)") keeps what is in them, so it is not an empty key.
        return key.Length > 0 ? key : Fold(title);
    }

    /// <summary>Whether a title marks a live take, a remix, a demo and the like. Only the brackets and the
    /// dashed suffix are read, so a song called "Live Forever" is not a live take.</summary>
    internal static bool IsVersion(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return false;

        foreach (Match part in Bracketed().Matches(title))
            if (VersionWords().IsMatch(part.Value))
                return true;
        return DashSuffix().Match(title) is { Success: true } suffix && VersionWords().IsMatch(suffix.Value);
    }

    private static string FoldArtist(string credit)
    {
        var text = credit.Trim();
        if (text.StartsWith("the ", StringComparison.OrdinalIgnoreCase))
            text = text[4..];
        return Fold(text.Replace("&", " and ", StringComparison.Ordinal)
                        .Replace("+", " and ", StringComparison.Ordinal));
    }

    /// <summary>The letters and digits of a text in lower case, with accents taken off their letters.</summary>
    private static string Fold(string value)
    {
        // Decomposing (FormD) splits an accented letter into the letter and its accent, which the loop then
        // drops. It changes nothing in plain ASCII, which most tags are, so that text is not decomposed.
        var text = Ascii.IsValid(value) ? value : value.Normalize(NormalizationForm.FormD);
        Span<char> folded = text.Length <= 256 ? stackalloc char[text.Length] : new char[text.Length];
        var length = 0;
        foreach (var c in text)
            if (char.IsLetterOrDigit(c))
                folded[length++] = char.ToLowerInvariant(c);
        return new string(folded[..length]);
    }
}

/// <summary>
/// The collection as the decade lists read it: every song with its credit and title already folded, and an
/// index by artist and by decade.
///
/// <para>Built once from one read of the track rows, and composed from many times: the pane and the push ask
/// for every decade and every genre in it, and each of those is a pass over this, not a query. A list's chart
/// reads only the songs of its own decade, as there are more than a hundred lists.</para>
/// </summary>
public sealed class DecadeShelf
{
    /// <summary>One song, with the keys it is compared by.</summary>
    /// <param name="ArtistKeys">Every name it is found under: the performers' and the composer's.</param>
    /// <param name="PerformerKeys">The track's and the record's credits only.</param>
    public sealed record Song(
        DecadeTrack Track, IReadOnlyList<string> ArtistKeys, IReadOnlyList<string> PerformerKeys, string TitleKey,
        bool IsVersion);

    private readonly Dictionary<string, List<Song>> _byArtist = new(StringComparer.Ordinal);
    private readonly Dictionary<int, List<Song>> _byDecade = [];

    /// <summary>Folds every song once.</summary>
    public DecadeShelf(IEnumerable<DecadeTrack> tracks)
    {
        ArgumentNullException.ThrowIfNull(tracks);

        var songs = new List<Song>();
        foreach (var track in tracks)
        {
            // Every name the song can be found under: the track's credit, the record's, and the composer's.
            // A canon names a band by the band, a guest track by its main artist, and a classical piece by
            // the composer.
            var performers = DecadeCanon.ArtistKeys(track.Artist)
                .Concat(DecadeCanon.ArtistKeys(track.AlbumArtist))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var keys = performers
                .Concat(DecadeCanon.ArtistKeys(track.Composer))
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var song = new Song(
                track, keys, performers, DecadeCanon.TitleKey(track.Title), DecadeCanon.IsVersion(track.Title));
            songs.Add(song);

            foreach (var key in keys)
            {
                if (!_byArtist.TryGetValue(key, out var list))
                    _byArtist[key] = list = [];
                list.Add(song);
            }

            var decade = DecadeOf(track.Year);
            if (!_byDecade.TryGetValue(decade, out var inDecade))
                _byDecade[decade] = inDecade = [];
            inDecade.Add(song);
        }
        Songs = songs;
    }

    /// <summary>Every song.</summary>
    public IReadOnlyList<Song> Songs { get; }

    /// <summary>The songs credited to one folded artist key, or none.</summary>
    public IReadOnlyList<Song> ByArtist(string key)
        => _byArtist.TryGetValue(key, out var songs) ? songs : [];

    /// <summary>The songs dated in the ten years that start at <paramref name="decade"/>, or none.</summary>
    /// <param name="decade">The first year of the decade, which ends in 0.</param>
    public IReadOnlyList<Song> SongsIn(int decade)
    {
        if (DecadeOf(decade) != decade)
            throw new ArgumentOutOfRangeException(nameof(decade), decade, "A decade starts in a year that ends in 0.");
        return _byDecade.TryGetValue(decade, out var songs) ? songs : [];
    }

    /// <summary>The first year of the decade a year is in. Rounds down, also below zero.</summary>
    private static int DecadeOf(int year) => year - (((year % 10) + 10) % 10);
}
