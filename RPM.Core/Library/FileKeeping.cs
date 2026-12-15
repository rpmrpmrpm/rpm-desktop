using System.Security.Cryptography;
using System.Text;
using RPM.Core.Diagnostics;

namespace RPM.Core.Library;

/// <summary>What rpm may do with the files that are in a library folder.</summary>
public enum FileHandling
{
    /// <summary>rpm names and files the music under the naming template, writes tags and ids into the
    /// files, and may move, replace and delete them. This is every library rpm made itself.</summary>
    Organised,

    /// <summary>The folder held music before rpm, and the person chose to keep it as it is. rpm never
    /// writes, renames, moves, replaces or deletes a file in it. It may add new files, and it keeps its
    /// own data in <c>.rpm</c>.</summary>
    Kept,
}

/// <summary>
/// Where a library's <see cref="FileHandling"/> is stored: the marker <c>.rpm/files.json</c> in the music
/// folder, and the key <see cref="MetaKey"/> in the database. Both are written, because a library on a
/// network volume has one database per computer, and each computer must respect the choice. The library
/// is kept when either says kept.
/// </summary>
public static class FileKeeping
{
    public const string MetaKey = "files";
    public const string MarkerName = "files.json";
    private const string KeptValue = "kept";

    /// <summary>What the marker holds. Written as text: it never changes, and the published build cannot serialize a
    /// dictionary by reflection.</summary>
    private const string MarkerText = $$"""{"files":"{{KeptValue}}"}""";

    public static string MarkerPath(string libraryRoot) =>
        Path.Combine(libraryRoot, LibraryDatabase.DataFolderName, MarkerName);

    /// <summary>
    /// The library's mode. <b>This fails closed.</b> A marker that is there but cannot be read, or that
    /// holds anything other than the kept value, is read as kept: a library that should be kept and is
    /// treated as organised would have its files changed, and that cannot be undone.
    /// </summary>
    public static FileHandling Read(string libraryRoot, LibraryDatabase? db)
    {
        if (db?.GetMeta(MetaKey) == KeptValue)
            return FileHandling.Kept;

        // The folders are listed rather than asked File.Exists: File.Exists answers false when a folder
        // cannot be read, and that would read a kept library as organised.
        try
        {
            if (!Directory.EnumerateDirectories(libraryRoot, LibraryDatabase.DataFolderName).Any())
                return FileHandling.Organised;
            return Directory.EnumerateFiles(Path.Combine(libraryRoot, LibraryDatabase.DataFolderName), MarkerName).Any()
                ? FileHandling.Kept
                : FileHandling.Organised;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return FileHandling.Kept;
        }
    }

    /// <summary>Stores the mode. Kept writes the marker and the database key. Organised removes both.</summary>
    public static void Write(string libraryRoot, LibraryDatabase? db, FileHandling mode)
    {
        var marker = MarkerPath(libraryRoot);
        if (mode == FileHandling.Kept)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(marker)!);
            File.WriteAllText(marker, MarkerText + "\n");
            db?.SetMeta(MetaKey, KeptValue);
        }
        else
        {
            db?.SetMeta(MetaKey, null);
            File.Delete(marker);
        }
    }
}

/// <summary>A change to a file in a kept library folder was refused. Nothing was written.</summary>
public sealed class KeptFileException(string path, string action)
    : IOException($"{path} is in a folder whose files are kept as they are, so it was not {action}.")
{
    public string FilePath { get; } = path;
}

/// <summary>
/// The guard that keeps the files of a kept library unchanged. The roots of the kept libraries that are
/// open are registered here, and every primitive that changes a file or a folder in place asks
/// <see cref="Refuse"/> first. It is a backstop: the code above it is also told the library is kept and
/// does not try. A path it missed fails here, with nothing written, and not in the person's collection.
///
/// <para>rpm's own data under a kept root is allowed: anything in <c>.rpm/</c>, and the hidden temporary
/// names (<c>.rpm-copy-*</c>, <c>.rpm-part-*</c>) that a new file is written under before it is renamed
/// into place. Creating a file where none exists is also allowed, through <see cref="RefuseReplace"/>.</para>
///
/// <para>The folders that hold files kept outside the library folder (<see cref="LibraryTrack.OutsidePath"/>)
/// are registered too, each folder on its own and not with the folders under it. rpm never creates, moves,
/// renames, replaces or splits a file in one (<see cref="Fixes"/>). A file registered without tags is not
/// written either (<see cref="Covers"/>). Moving a file to the operating system's trash is allowed there,
/// because the person asked for it; in a kept library it is not.</para>
///
/// <para>Outside files are registered for one library, and a folder is an outside folder while at least one
/// registered file is in it. A file is let go when its row stops naming it (<see cref="LetGo"/>: the row was
/// removed, or a download made it an ordinary row), so its folder stops ruling later imports once the last
/// such file is gone. All of a library's files are let go when its database is disposed, so a library
/// opened later is not ruled by the folders of one that is closed. A closed library cannot register files
/// again. A file registered without tags stays in <see cref="Covers"/> until the app quits, also after it is
/// let go: a pass that read its row earlier may still be on its way to write it, and such a file is never
/// written.</para>
///
/// <para>Paths are compared without regard to case, on every system. On a case-sensitive disk this can
/// refuse a change outside the kept folder whose path differs only in case. That direction is safe.</para>
/// </summary>
public static class KeptFiles
{
    private static readonly object Gate = new();
    private static string[] _roots = [];

    /// <summary>The outside folders (normalised, ending with a separator), each with whether every outside
    /// file registered in it takes tags, over every library that has registered files. Replaced whole on
    /// each change, so a reader never sees it half changed.</summary>
    private static Dictionary<string, bool> _outside = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Each library's own outside files (full paths), each with whether rpm may write its tags. The
    /// folders in <see cref="_outside"/> are worked out from these. Read and written under
    /// <see cref="Gate"/>.</summary>
    private static readonly Dictionary<LibraryDatabase, Dictionary<string, bool>> OutsideByLibrary =
        new(ReferenceEqualityComparer.Instance);

    /// <summary>The outside files rpm may not write (full paths). Replaced whole, as above.</summary>
    private static HashSet<string> _untagged = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Registers files of <paramref name="library"/> kept outside the library folder, which makes
    /// the folders they are in outside folders: when the library opens (<c>LibraryDatabase.OutsideFiles</c>),
    /// before an import writes the rows of files it left where they are, and after each scan for the kept
    /// files it found. A file registered without tags is never written (<see cref="Covers"/>). A folder takes
    /// tags only if every file registered in it, by any library, does. Nothing is registered for a library
    /// whose database is closed: its folders were let go when it closed, and must not come back.</summary>
    public static void HoldOutside(LibraryDatabase library, IEnumerable<(string File, bool Tags)> files)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(files);
        lock (Gate)
        {
            // Read under the lock. Dispose closes the gates before it calls ReleaseOutside, which takes this
            // lock, so either this sees the library closed or ReleaseOutside comes after it.
            if (library.IsClosed)
                return;
            var mine = OutsideByLibrary.TryGetValue(library, out var had)
                ? new Dictionary<string, bool>(had, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            var untagged = new HashSet<string>(_untagged, StringComparer.OrdinalIgnoreCase);
            foreach (var (file, tags) in files)
            {
                var full = Path.GetFullPath(file);
                if (Path.GetDirectoryName(full) is not { Length: > 0 })
                    continue;
                mine[full] = tags;
                if (!tags)
                    untagged.Add(full);
            }
            OutsideByLibrary[library] = mine;
            _outside = AllOutsideFolders();
            _untagged = untagged;
        }
    }

    /// <summary>Lets go of files of <paramref name="library"/> whose rows no longer name them: the row was
    /// removed, or it became an ordinary row. A folder stops being an outside folder when its last file is
    /// let go. Files registered without tags stay in <see cref="Covers"/> (see the class remarks).</summary>
    public static void LetGo(LibraryDatabase library, IEnumerable<string> files)
    {
        ArgumentNullException.ThrowIfNull(library);
        ArgumentNullException.ThrowIfNull(files);
        lock (Gate)
        {
            if (!OutsideByLibrary.TryGetValue(library, out var had))
                return;
            var mine = new Dictionary<string, bool>(had, StringComparer.OrdinalIgnoreCase);
            var changed = false;
            foreach (var file in files)
                changed |= mine.Remove(Path.GetFullPath(file));
            if (!changed)
                return;
            OutsideByLibrary[library] = mine;
            _outside = AllOutsideFolders();
        }
    }

    /// <summary>Lets go of every file of <paramref name="library"/>. Called when its database is disposed.
    /// Its files registered without tags stay in <see cref="Covers"/> (see the class remarks).</summary>
    public static void ReleaseOutside(LibraryDatabase library)
    {
        ArgumentNullException.ThrowIfNull(library);
        lock (Gate)
        {
            if (OutsideByLibrary.Remove(library))
                _outside = AllOutsideFolders();
        }
    }

    /// <summary>Every library's outside folders in one map, from their files. A folder takes tags only if
    /// every file registered in it does, for every library. Called under <see cref="Gate"/>.</summary>
    private static Dictionary<string, bool> AllOutsideFolders()
    {
        var all = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        foreach (var files in OutsideByLibrary.Values)
            foreach (var (file, tags) in files)
            {
                var folder = Normal(Path.GetDirectoryName(file)!);
                all[folder] = all.TryGetValue(folder, out var before) ? before && tags : tags;
            }
        return all;
    }

    /// <summary>Whether the outside folder that holds <paramref name="path"/> (a file directly in it, or the
    /// folder itself) takes tags: true when every outside file registered in it does. Null when it is not an
    /// outside folder. For a file that is not in the library yet, this is how its folder's files are kept.</summary>
    public static bool? OutsideTagsAt(string path)
    {
        var outside = _outside;
        if (outside.Count == 0)
            return null;
        var full = Normal(path);
        if (outside.TryGetValue(full, out var folderItself))
            return folderItself;
        return Path.GetDirectoryName(full.TrimEnd(Path.DirectorySeparatorChar)) is { } parent
               && outside.TryGetValue(Normal(parent), out var tags)
            ? tags
            : null;
    }

    /// <summary>Whether rpm must not create, move, rename, replace or split anything at
    /// <paramref name="path"/>: it is in a kept library (<see cref="Covers"/>) or in an outside folder.</summary>
    public static bool Fixes(string path) => Covers(path) || OutsideTagsAt(path) is not null;

    /// <summary>Throws <see cref="KeptFileException"/> when <paramref name="path"/> is <see cref="Fixes"/>.
    /// Call it before creating, moving, renaming or splitting a file at the path.</summary>
    public static void RefuseFixed(string path, string action)
    {
        if (!Fixes(path))
            return;
        Said.Line("kept", $"refused: {action} {path}");
        throw new KeptFileException(path, action);
    }

    /// <summary>For the trash: true, and a log line, when the path is in a kept library. A file in an
    /// outside folder may be trashed, because the person asked for it.</summary>
    public static bool DeclinesTrash(string path)
    {
        if (!InKeptLibrary(path))
            return false;
        Said.Line("kept", $"declined: moved to the trash {path}");
        return true;
    }

    /// <summary>Registers a kept library root. Called when the library is opened.</summary>
    public static void Open(string libraryRoot)
    {
        var root = Normal(libraryRoot);
        lock (Gate)
        {
            if (!_roots.Contains(root, StringComparer.OrdinalIgnoreCase))
                _roots = [.. _roots, root];
        }
    }

    /// <summary>Removes a root. Called when the library is closed.</summary>
    public static void Close(string libraryRoot)
    {
        var root = Normal(libraryRoot);
        lock (Gate)
            _roots = [.. _roots.Where(r => !string.Equals(r, root, StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>Whether rpm must not write the file or folder at the path: it is inside a kept library and is
    /// not rpm's own data, or it is a file kept outside the library folder without tags.</summary>
    public static bool Covers(string path) =>
        InKeptLibrary(path) || (_untagged is { Count: > 0 } untagged && untagged.Contains(Path.GetFullPath(path)));

    private static bool InKeptLibrary(string path)
    {
        var full = Normal(path);
        foreach (var root in _roots)
        {
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                continue;
            var relative = full[root.Length..];
            if (relative.Length == 0)
                return true;
            var first = relative.Split(Path.DirectorySeparatorChar)[0];
            if (string.Equals(first, LibraryDatabase.DataFolderName, StringComparison.OrdinalIgnoreCase))
                return false;
            return !Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar))
                .StartsWith(".rpm-", StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    /// <summary>
    /// Where the pictures chosen in rpm for an album folder of a kept library are kept:
    /// <c>&lt;root&gt;/.rpm/art/&lt;album folder&gt;</c>. A kept folder's own pictures cannot be replaced or
    /// removed, so an edit is stored here and read before them (see <c>FolderArtWriter</c>). The folder
    /// travels with the library, so every computer and the NAS daemon read the same pictures. Null for a
    /// folder outside a kept library.
    /// </summary>
    public static string? ArtFolderFor(string albumFolder)
    {
        var full = Normal(albumFolder);
        foreach (var root in _roots)
        {
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                continue;
            var inside = full[root.Length..].TrimEnd(Path.DirectorySeparatorChar);
            if (inside.Split(Path.DirectorySeparatorChar)[0]
                .Equals(LibraryDatabase.DataFolderName, StringComparison.OrdinalIgnoreCase))
                return null;
            return Path.Combine(root, LibraryDatabase.DataFolderName, ArtFolderName, inside);
        }

        return null;
    }

    /// <summary>The folder under <c>.rpm</c> that holds a kept library's chosen pictures.</summary>
    public const string ArtFolderName = "art";

    /// <summary>Throws <see cref="KeptFileException"/> when <paramref name="path"/> is in a kept folder.
    /// Call it before writing, moving, renaming or deleting the file or folder at the path.</summary>
    public static void Refuse(string path, string action)
    {
        if (!Covers(path))
            return;
        Said.Line("kept", $"refused: {action} {path}");
        throw new KeptFileException(path, action);
    }

    /// <summary>Like <see cref="Refuse"/>, but only when something is already at the path. A new file
    /// may be created in a kept folder; an existing one may not be replaced.</summary>
    public static void RefuseReplace(string path, string action)
    {
        if (File.Exists(path) || Directory.Exists(path))
            Refuse(path, action);
    }

    // The root ends with a separator, so /music does not cover /music-old.
    private static string Normal(string path)
    {
        var full = Path.GetFullPath(path);
        return full.EndsWith(Path.DirectorySeparatorChar) ? full : full + Path.DirectorySeparatorChar;
    }
}

/// <summary>
/// Track ids for a kept library, where no id may be written into a file. The id is derived from the
/// library id and the file's path, so every computer that opens the same folder gets the same ids without
/// writing anything. A file that is moved outside rpm gets a new id.
/// </summary>
public static class KeptIds
{
    /// <summary>A name-based GUID (RFC 9562 version 8) from SHA-256 of
    /// <c>rpm-kept-track\n&lt;library id&gt;\n&lt;relative path&gt;</c>. The path uses forward slashes and
    /// Unicode form C, so a Mac and a Windows computer give the same id.</summary>
    public static string For(string libraryId, string relativePath)
    {
        var path = relativePath.Replace('\\', '/').Normalize(NormalizationForm.FormC);
        return Named($"rpm-kept-track\n{libraryId}\n{path}");
    }

    /// <summary>
    /// The id of a file kept outside the library folder whose tags rpm does not write
    /// (<see cref="LibraryTrack.OutsideTags"/> false): from SHA-256 of
    /// <c>rpm-outside-track\n&lt;library id&gt;\n&lt;absolute path&gt;</c>, in Unicode form C. The path is
    /// this computer's, so the id is the same on every scan here and changes when the file is moved.
    /// </summary>
    public static string ForOutside(string libraryId, string absolutePath) =>
        Named($"rpm-outside-track\n{libraryId}\n{absolutePath.Normalize(NormalizationForm.FormC)}");

    private static string Named(string name)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name));
        var bytes = hash.AsSpan(0, 16).ToArray();
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes, bigEndian: true).ToString("D");
    }
}
