namespace RPM.Core.Library;

/// <summary>The free space on the disk a folder is on.</summary>
public static class DiskRoom
{
    /// <summary>
    /// The free bytes, or null when they cannot be read. Null is not "no space". The folder does not have to
    /// be the top folder of the disk.
    ///
    /// <para>On macOS and Linux the system is asked about the folder itself. The root of every path there is
    /// <c>/</c>, so asking about the root gives the free space of the system disk, also for a library on an
    /// external drive. On Windows only a drive letter can be asked about.</para>
    /// </summary>
    public static long? FreeBytes(string folder)
    {
        try
        {
            var full = Path.GetFullPath(folder);
            return new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(full)! : full).AvailableFreeSpace;
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
