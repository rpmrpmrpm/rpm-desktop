using RPM.Core.Library;
using RPM.Core.Models;

namespace RPM.Core.Import;

/// <summary>
/// Turns analysed tracks into rename/move suggestions under a destination root,
/// resolving name collisions within the plan and against files already on disk.
/// </summary>
public static class RenamePlanner
{
    /// <summary>For a plan made where no row of a library can hold a key without a file: a library that
    /// has none of its files outside its folder, or a plan that is not filed into a library.</summary>
    public static readonly Func<string, string?> NoOutsideFiles = _ => null;

    /// <param name="outsideFileAt">Given a library-relative path, returns the file of the row that holds it
    /// when that file is kept outside the library folder (see <c>LibraryFiles</c>), or null. Such a key has
    /// no file in the folder, and is still taken. Every caller states it:
    /// <see cref="NoOutsideFiles"/> where nothing can hold one.</param>
    /// <param name="albumFolderOverride">Given a track, returns a library-relative folder its file must
    /// land in instead of the one the template would build. This is used to file a new disc of a
    /// multi-disc set into the album folder the earlier discs already occupy. Return null to let the
    /// template decide. The template still names the file; only its folder is replaced.</param>
    /// <param name="namingView">Given a track, returns the version of it the TEMPLATE reads. The file
    /// still carries the original's tags and moves from the original's path. This only changes what it
    /// is called. It exists for merged multi-disc filing, where disc 2 track 1 is named 9 while its tags
    /// keep saying disc 2, track 1 (see <see cref="Analysis.DiscNumbering"/>).</param>
    public static IReadOnlyList<TrackSuggestion> Plan(
        IEnumerable<TrackInfo> tracks,
        NamingTemplate template,
        string destinationRoot,
        Func<string, string?> outsideFileAt,
        Func<TrackInfo, string?>? albumFolderOverride = null,
        Func<TrackInfo, TrackInfo>? namingView = null)
    {
        var suggestions = new List<TrackSuggestion>();
        var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var track in tracks)
        {
            string relative = template.Render(namingView?.Invoke(track) ?? track);

            if (albumFolderOverride?.Invoke(track) is { Length: > 0 } folder)
            {
                int slash = relative.LastIndexOf('/');
                string file = slash >= 0 ? relative[(slash + 1)..] : relative;
                relative = folder.Replace('\\', '/').TrimEnd('/') + "/" + file;
            }
            string full = Path.GetFullPath(LibraryFiles.InFolder(destinationRoot, relative));

            // In place: the file is at this path, or it is kept outside the folder and its row already has
            // this key.
            bool alreadyInPlace = string.Equals(full, Path.GetFullPath(track.FilePath), StringComparison.OrdinalIgnoreCase)
                || IsSame(outsideFileAt(relative), track.FilePath);
            if (!alreadyInPlace)
            {
                relative = ResolveCollision(relative, destinationRoot, claimed, track.FilePath, outsideFileAt);
                full = LibraryFiles.InFolder(destinationRoot, relative);
            }
            claimed.Add(Path.GetFullPath(full));

            suggestions.Add(new TrackSuggestion
            {
                Track = track,
                ProposedRelativePath = relative,
                IsAlreadyInPlace = alreadyInPlace,
            });
        }

        return suggestions;
    }

    /// <summary>The most names tried for one file. A library never holds this many files under one name, so
    /// reaching it means the lookup says every name is taken, and the plan stops instead of looping.</summary>
    private const int MostNames = 10_000;

    /// <summary>Appends " (2)", " (3)", … before the extension until the path is free.</summary>
    private static string ResolveCollision(
        string relative, string destinationRoot, HashSet<string> claimed, string sourcePath, Func<string, string?> outsideFileAt)
    {
        string candidate = relative;
        int n = 2;
        while (true)
        {
            if (n > MostNames)
                throw new InvalidOperationException($"No free name for {relative} after {MostNames} tries.");
            string full = Path.GetFullPath(Path.Combine(destinationRoot, candidate.Replace('/', Path.DirectorySeparatorChar)));
            bool takenOnDisk = File.Exists(full)
                && !string.Equals(full, Path.GetFullPath(sourcePath), StringComparison.OrdinalIgnoreCase);
            // A row whose file is kept outside the folder holds its key with no file at it.
            bool takenByOutside = outsideFileAt(candidate) is { } outside && !IsSame(outside, sourcePath);
            if (!claimed.Contains(full) && !takenOnDisk && !takenByOutside)
                return candidate;

            string ext = Path.GetExtension(relative);
            string stem = relative[..^ext.Length];
            candidate = $"{stem} ({n}){ext}";
            n++;
        }
    }

    private static bool IsSame(string? path, string other) =>
        path is not null
        && string.Equals(Path.GetFullPath(path), Path.GetFullPath(other), StringComparison.OrdinalIgnoreCase);
}
