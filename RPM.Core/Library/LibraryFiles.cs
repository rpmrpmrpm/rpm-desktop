namespace RPM.Core.Library;

/// <summary>
/// Where the file of a library row is, and which row a file belongs to.
///
/// <para>A row is keyed by <see cref="LibraryTrack.RelativePath"/>, a path under the library folder. For
/// most rows the file is there. A file imported with "Keep files in their current location" stays where
/// it was (<see cref="LibraryTrack.OutsidePath"/>), and its key is the path the naming template gives it.
/// So a key alone does not say where a file is, and a file's path does not always give its key.</para>
///
/// <para><b>Every conversion between a key and a file goes through here.</b> Code that joins the library
/// folder and a key opens a file that is not there for an outside row; code that takes a path relative to
/// the library folder gets "../.." for one. Analyzer rule RPM020 refuses both outside this class.</para>
/// </summary>
public sealed class LibraryFiles
{
    private readonly LibraryDatabase _db;

    internal LibraryFiles(LibraryDatabase db) => _db = db;

    /// <summary>The library folder.</summary>
    public string Root => _db.Root;

    /// <summary>The row's file on this computer: <see cref="LibraryTrack.OutsidePath"/> for a file kept
    /// outside the library folder, and its place in the folder otherwise. For a cloud-only row this is
    /// where the file would be; callers ask <see cref="File.Exists"/> as they do for any row.</summary>
    public string PathOf(LibraryTrack row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return PathOf(Root, row);
    }

    /// <summary>The same as <see cref="PathOf(LibraryTrack)"/>, for code that has the root of the row's
    /// library and not the library (a row already read for a list).</summary>
    public static string PathOf(string root, LibraryTrack row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return row.OutsidePath ?? InFolder(root, row.RelativePath);
    }

    /// <summary>The file of the row at <paramref name="relativePath"/>. Asks the database, because only the
    /// row knows whether its file is outside the folder. A key with no row gives its place in the
    /// folder.</summary>
    public string PathOf(string relativePath) =>
        _db.OutsidePathOf(relativePath) ?? InFolder(Root, relativePath);

    /// <summary>The file of the row at <paramref name="relativePath"/> when that file is kept outside the
    /// library folder, or null. The import's planner asks it, because such a key is taken with no file at
    /// it in the folder.</summary>
    public string? OutsideFileOf(string relativePath) => _db.OutsidePathOf(relativePath);

    /// <summary>The place in the library folder for a key, whether or not a row or a file is there. For
    /// code that writes a file INTO the folder (a download, a re-file), where the outside file is not the
    /// target.</summary>
    public string InFolder(string relativePath) => InFolder(Root, relativePath);

    /// <summary>
    /// The key of the row whose file is at <paramref name="path"/>: its path relative to the library folder
    /// when it is in the folder, or the key of the outside row that names it. Null when the path is outside
    /// the folder and no row names it (a dragged-in file, a radio stream, another library).
    /// </summary>
    public string? KeyOf(string path)
    {
        if (string.IsNullOrEmpty(path))
            return null;
        return RelativeTo(Root, path) ?? _db.KeyOfOutsidePath(path);
    }

    /// <summary>The row whose file is at <paramref name="path"/>, found as <see cref="KeyOf"/> finds its
    /// key. Null when no row has that file.</summary>
    public LibraryTrack? RowOf(string path) =>
        KeyOf(path) is { } key ? _db.FindByRelativePath(key) : null;

    /// <summary>
    /// The album folder (the folder part of <see cref="KeyOf"/>) of the file at <paramref name="path"/>. For
    /// a file in the library folder this is its own folder, "" at the top level; for an outside file it is
    /// the folder of its row's key, which is not the folder the file is in. Null when <see cref="KeyOf"/>
    /// is null.
    /// </summary>
    public string? AlbumFolderOf(string path)
    {
        if (KeyOf(path) is not { } key)
            return null;
        var slash = key.LastIndexOf('/');
        return slash < 0 ? "" : key[..slash];
    }

    /// <summary>
    /// The folder where the album pictures (cover.jpg, disc.png) of the file at <paramref name="path"/> are
    /// kept: the folder of its row's key in the library folder. For a file in the library folder that is the
    /// folder the file is in. For a file kept outside it, rpm writes the album's pictures into the key's
    /// folder and never beside the file, so the two folders differ, and two albums kept in one folder each
    /// have their own. A file that no row has gives its own folder.
    /// </summary>
    public string? PictureFolderOf(string path) =>
        KeyOf(path) is { } key ? Path.GetDirectoryName(InFolder(Root, key)) : Path.GetDirectoryName(path);

    /// <summary>
    /// The library folder key of a FOLDER on disk, or null when the folder is outside the library folder.
    /// Only for folders: an outside file's album folder is not the folder it is in, so code that starts
    /// from a track uses <see cref="AlbumFolderOf"/>.
    /// </summary>
    public string? FolderKeyOf(string directory) => RelativeTo(Root, directory);

    /// <summary>
    /// The row as its file says now: the tags in <paramref name="info"/>, read from
    /// <see cref="PathOf(LibraryTrack)"/>, at the same key and in the same place as <paramref name="row"/>.
    /// For a write that changed a row's file and reads it back.
    /// </summary>
    public LibraryTrack RowFromFile(LibraryTrack row, Models.TrackInfo info)
    {
        ArgumentNullException.ThrowIfNull(row);
        ArgumentNullException.ThrowIfNull(info);
        return row.IsOutside
            ? LibraryDatabase.FromOutsideFile(info, row.RelativePath, row.OutsideTags)
            : LibraryDatabase.FromTrackInfo(info, Root);
    }

    /// <summary>The place in <paramref name="root"/> for a key: the key's slashes turned into this
    /// system's separators.</summary>
    public static string InFolder(string root, string relativePath) =>
        Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>
    /// The key of <paramref name="path"/> in <paramref name="root"/>: relative, with forward slashes. Null
    /// when the path is not inside the root. For code that has a folder and no library, such as the scan
    /// of the library folder itself and the import's planning.
    /// </summary>
    public static string? RelativeTo(string root, string path)
    {
        var relative = Path.GetRelativePath(root, path);
        if (relative == ".")
            return "";   // the root itself, as a folder: the folder key of a file at the top level
        if (relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative))
            return null;
        return relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>Whether <paramref name="path"/> is inside <paramref name="root"/>.</summary>
    public static bool IsInside(string root, string path) => RelativeTo(root, path) is not null;
}
