using System.Text;
using System.Text.RegularExpressions;
using RPM.Core.Cloud;

namespace RPM.Core.Library;

/// <summary>The album details a library path names, in the form <c>Artist/Album/NN - Title.ext</c>.</summary>
/// <param name="AlbumArtist">The first folder.</param>
/// <param name="Album">The second folder.</param>
/// <param name="TrackNumber">The number before " - " in the file name.</param>
/// <param name="Title">The rest of the file name, without the extension.</param>
public sealed record PathDetails(string AlbumArtist, string Album, int TrackNumber, string Title);

/// <summary>
/// The rules for splitting rows of this library's own that share one rpm id.
///
/// <para>An rpm id is one cloud listing, with one set of tags. Rows that share it are copies of the same
/// audio on different releases, and each sync sent one row's tags to the listing and the next sync the
/// other's. The row that the listing describes keeps the id (<see cref="Keeper"/>). Each other row is
/// given an id of its own and listed as a copy of the same audio. Its tags hold the other release's
/// details, so its own are read back from its path (<see cref="DetailsFromPath"/>).</para>
/// </summary>
public static partial class SharedIdSplit
{
    /// <summary>
    /// The album artist, album, track number and title that <paramref name="relativePath"/> names, or
    /// null when the path is not <c>Artist/Album/NN - Title.ext</c>: another number of folders, no
    /// number, a disc and track number (<c>1-05 - Title</c>), or no title.
    /// </summary>
    public static PathDetails? DetailsFromPath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        var parts = relativePath.Split('/');
        if (parts.Length != 3 || parts.Any(string.IsNullOrWhiteSpace))
            return null;

        var match = NumberAndTitle().Match(Path.GetFileNameWithoutExtension(parts[2]));
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out var number))
            return null;

        var title = match.Groups[2].Value.Trim();
        return title.Length == 0 ? null : new PathDetails(parts[0].Trim(), parts[1].Trim(), number, title);
    }

    /// <summary>
    /// The id of the row in <paramref name="group"/> that keeps the shared id: the row that the listing
    /// describes.
    ///
    /// <para>In this order: the row whose album folder and number agree with the listing's album and
    /// track number; then the row at the listing's path, which is where the last sync that wrote it put
    /// it; then the lowest row id, so every pass picks the same row. The folder is compared without the
    /// characters a file system refuses and without case, because a folder name is the album name with
    /// those taken out. A listing that does not know its track number agrees with any number.</para>
    /// </summary>
    public static long Keeper(IReadOnlyList<LibraryTrack> group, CloudTrack listing)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(listing);
        if (group.Count == 0) throw new ArgumentException("A group has at least one row.", nameof(group));

        var album = Plain(listing.Album);
        var number = listing.Tags?.TrackNumber ?? 0;
        var path = CloudLibraryMirror.PathFor(listing);

        return group
            .OrderByDescending(row => AgreesWithListing(row))
            .ThenByDescending(row => string.Equals(row.RelativePath, path, StringComparison.OrdinalIgnoreCase))
            .ThenBy(row => row.Id)
            .First()
            .Id;

        bool AgreesWithListing(LibraryTrack row)
        {
            if (album.Length == 0) return false;

            var folder = row.Folder ?? "";
            var albumFolder = folder[(folder.LastIndexOf('/') + 1)..];
            if (!string.Equals(Plain(albumFolder), album, StringComparison.OrdinalIgnoreCase))
                return false;

            if (number <= 0) return true;
            var prefix = LeadingNumber().Match(row.FileName ?? "");
            return prefix.Success && int.TryParse(prefix.Value, out var mine) && mine == number;
        }
    }

    /// <summary>A name without the characters a file system refuses, with runs of spaces made one.</summary>
    private static string Plain(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";

        var kept = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            if (":/?*\"<>|\\".Contains(c)) continue;
            if (char.IsWhiteSpace(c) && (kept.Length == 0 || kept[^1] == ' ')) continue;
            kept.Append(char.IsWhiteSpace(c) ? ' ' : c);
        }

        return kept.ToString().TrimEnd();
    }

    [GeneratedRegex(@"^(\d+) - (.+)$")]
    private static partial Regex NumberAndTitle();

    [GeneratedRegex(@"^\d+")]
    private static partial Regex LeadingNumber();
}
