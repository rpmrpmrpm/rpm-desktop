using System.Runtime.InteropServices;

namespace RPM.Core.Files;

/// <summary>
/// Whether rpm may read a file, asked without reading it.
///
/// <para>On macOS and Linux this is <c>access(2)</c>: one call that opens nothing, so it never starts the
/// download of a cloud placeholder and holds no file handle. macOS privacy protection refuses it as it
/// refuses an open (<c>EPERM</c>). Windows has no call like it that checks the file's access list, so there
/// the file is opened and closed, except a cloud placeholder (see <see cref="CloudFile"/>).</para>
/// </summary>
internal static partial class ReadAccess
{
    private const int ReadOk = 4;       // R_OK
    private const int NotPermitted = 1; // EPERM: macOS privacy protection
    private const int NoEntry = 2;      // ENOENT
    private const int Denied = 13;      // EACCES: the file's mode or access list
    private const int NotAFolder = 20;  // ENOTDIR

    /// <summary>
    /// False when rpm may not read the file, or the file is gone. True otherwise, also when the answer is
    /// not known (a lock, a share that does not answer): only a refusal or a missing file counts.
    /// </summary>
    public static bool Allowed(string path)
    {
        if (OperatingSystem.IsWindows())
            return OpensForReading(path);
        if (Access(path, ReadOk) == 0)
            return true;
        return Marshal.GetLastPInvokeError() is not (NotPermitted or NoEntry or Denied or NotAFolder);
    }

    private static bool OpensForReading(string path)
    {
        if (CloudFile.IsDataless(path))
            return true;
        try
        {
            using var opened = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1);
            return true;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    [LibraryImport("libc", EntryPoint = "access", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Access(string path, int mode);
}
