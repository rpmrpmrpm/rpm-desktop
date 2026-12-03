namespace RPM.Desktop.Services.Platform;

/// <summary>The app's local data folder. It holds settings.json, and the secrets folder where SessionStore
/// keeps the sign-in sealed.
///
/// <para>In a Debug build, <c>RPM_LOCAL_DATA</c> names another folder for all of it. A test run then has its
/// own settings (and through them its own library) and no sign-in, and does not touch the user's. HOME does
/// not do this on macOS: .NET asks the system for Application Support, which does not read HOME.</para>
/// </summary>
public static class LocalData
{
    /// <summary>Where this computer keeps the database of a library whose music folder is on a network
    /// volume, one folder per library id (see <see cref="RPM.Core.Library.MirrorLocation"/>).</summary>
    public static string Libraries => Path.Combine(Dir, RPM.Core.Library.MirrorLocation.LibrariesFolderName);

    public static string Dir
    {
        get
        {
            var dir = RPM.Core.Diagnostics.DevSwitch.Read("RPM_LOCAL_DATA") is { Length: > 0 } elsewhere
                ? elsewhere
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RPM");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}
