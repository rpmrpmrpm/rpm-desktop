namespace RPM.Core.Library;

/// <summary>
/// The drive a file is on, and whether that drive is connected. The sync asks this about a file kept outside
/// the library folder that is not at its path. On a connected drive the file was deleted or moved, or rpm
/// may not open it, and its row is removed. On a drive that is not connected the file is only out of reach, and its row is hidden
/// until the drive is back.
///
/// <para>Three things name a drive. The system's list of mounted drives (<see cref="MountedNow"/>) names the
/// drives connected now. The drives that have held kept files are recorded in the library
/// (<c>LibraryDatabase.KeptDrives</c>), so a drive mounted at any folder is still known when it is
/// unplugged. The usual mount folders (<see cref="UnixRootOf"/>) name a drive that was never seen
/// connected.</para>
/// </summary>
internal static class DriveRoots
{
    private static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    /// <summary>
    /// The mount folder of every drive connected now. On macOS and Linux this is every mounted file system
    /// (.NET reads the system's mount table); on Windows it is the drive letters. Empty when the list cannot
    /// be read, which makes every recorded drive count as not connected: the safe direction.
    /// </summary>
    public static IReadOnlySet<string> MountedNow()
    {
        try
        {
            return DriveInfo.GetDrives().Select(d => Trimmed(d.RootDirectory.FullName)).ToHashSet(Paths);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return new HashSet<string>(Paths);
        }
    }

    /// <summary>
    /// The root of the drive <paramref name="fullPath"/> is on: the longest of the mount folder the path
    /// rule gives, the <paramref name="known"/> drives and the <paramref name="mounted"/> drives that the
    /// path is in. Without any of them it is the system disk: <c>/</c>, or on Windows the drive or share
    /// (<c>D:\</c>, <c>\\server\share</c>).
    /// </summary>
    public static string RootOf(string fullPath, IEnumerable<string> known, IEnumerable<string> mounted)
    {
        var best = OperatingSystem.IsWindows()
            ? Path.GetPathRoot(fullPath) ?? fullPath
            : UnixRootOf(fullPath);
        foreach (var root in known.Concat(mounted))
        {
            if (root.Length > best.Length && IsIn(fullPath, root))
                best = root;
        }
        return best;
    }

    /// <summary>
    /// The mount folder of a path on macOS or Linux by the usual places: <c>/Volumes/&lt;name&gt;</c> (macOS),
    /// <c>/media/&lt;user&gt;/&lt;name&gt;</c> and <c>/run/media/&lt;user&gt;/&lt;name&gt;</c> (Linux
    /// desktops), <c>/mnt/&lt;name&gt;</c>, and a GNOME network share,
    /// <c>/run/user/&lt;id&gt;/gvfs/&lt;share&gt;</c>, where one mount holds every share. Any other path is
    /// <c>/</c>.
    /// </summary>
    internal static string UnixRootOf(string fullPath)
    {
        var parts = fullPath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        // Each rule needs the mount folder and at least one name below it.
        string? root = parts switch
        {
            ["Volumes", var name, _, ..] => $"/Volumes/{name}",
            ["media", var user, var name, _, ..] => $"/media/{user}/{name}",
            ["run", "media", var user, var name, _, ..] => $"/run/media/{user}/{name}",
            ["run", "user", var id, "gvfs", var share, _, ..] => $"/run/user/{id}/gvfs/{share}",
            ["mnt", var name, _, ..] => $"/mnt/{name}",
            _ => null,
        };
        return root ?? "/";
    }

    /// <summary>
    /// Whether the drive at <paramref name="root"/> (from <see cref="RootOf"/>) is connected.
    /// <list type="bullet">
    /// <item>Mounted now: connected when it can be listed, or when rpm may not list it. A drive that refuses
    /// rpm is there; the refusal is about rpm's access, and a kept file rpm may not open counts as gone.
    /// A listing that fails for another reason (a network share that dropped) is not connected.</item>
    /// <item>Not mounted now, and recorded as a drive that held kept files: not connected.</item>
    /// <item>Otherwise (a usual mount folder never seen mounted, the system disk, a Windows share): connected
    /// when its folder is there and rpm may not list it, or it can be listed and is not empty. A mount folder
    /// with nothing mounted on it is empty on Linux, and the folder of an unplugged drive is gone on macOS
    /// and Windows.</item>
    /// </list>
    /// </summary>
    public static bool IsConnected(string root, IReadOnlySet<string> mounted, IReadOnlySet<string> known)
    {
        if (mounted.Contains(root))
            return CanList(root, needsEntries: false);
        if (known.Contains(root))
            return false;
        return CanList(root, needsEntries: true);
    }

    /// <summary>The drive to record for a kept file that is there: its mounted drive, when that is not the
    /// system disk. A usual mount folder that is only a folder on the system disk is not recorded, because
    /// it never becomes "not mounted".</summary>
    public static string? ToRecord(string fullPath, IReadOnlySet<string> mounted)
    {
        string? best = null;
        foreach (var root in mounted)
        {
            if (root.Length > (best?.Length ?? 0) && IsIn(fullPath, root))
                best = root;
        }
        return best is null || best == "/" || IsSystemDrive(best) ? null : best;
    }

    private static bool IsSystemDrive(string root) =>
        OperatingSystem.IsWindows()
        && Path.GetPathRoot(Environment.SystemDirectory) is { } system
        && Paths.Equals(system, root);

    /// <summary>Whether <paramref name="fullPath"/> is inside the folder <paramref name="root"/>. A root may
    /// end with a separator (<c>/</c>, <c>D:\</c>) or not (<c>/Volumes/X</c>).</summary>
    private static bool IsIn(string fullPath, string root)
    {
        if (root == "/")
            return true;
        if (fullPath.Length <= root.Length || !fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            return false;
        return root[^1] is '/' or '\\' || fullPath[root.Length] is '/' or '\\';
    }

    private static bool CanList(string root, bool needsEntries)
    {
        try
        {
            if (!Directory.Exists(root))
                return false;
            var any = Directory.EnumerateFileSystemEntries(root).Any();
            return any || !needsEntries;
        }
        catch (UnauthorizedAccessException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>A macOS or Linux mount folder without a trailing separator, except <c>/</c> itself, so
    /// the forms compare equal. A Windows root is kept as it is: <c>D:\</c> without its separator is a
    /// path relative to the folder last used on that drive.</summary>
    internal static string Trimmed(string root)
    {
        if (OperatingSystem.IsWindows())
            return root;
        var trimmed = root.TrimEnd('/');
        return trimmed.Length == 0 ? "/" : trimmed;
    }
}
