using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace RPM.Desktop.Services.Platform;

/// <summary>
/// Keeps the app's own HarfBuzz (libHarfBuzzSharp.so, which SkiaSharp shapes text with) apart from the
/// system's libharfbuzz.so.0 on Linux.
///
/// <para>FreeType 2.13 and later opens the system libharfbuzz.so.0 by itself, for the auto-hinter, the
/// first time it loads a font that needs it. libHarfBuzzSharp.so exports the same hb_* functions and is
/// not linked with -Bsymbolic, so its calls to its own functions go to whichever copy the dynamic
/// linker finds first. When the system copy was opened first, an object made by one copy is freed by
/// the other, and the process aborts with "free(): invalid pointer". Whether that happens depends on
/// which thread loads a font first, so it is rare and never the same twice. See SkiaSharp issue 3038.</para>
///
/// <para>The fix is the one that issue gives: the app opens libHarfBuzzSharp.so itself, first, with
/// RTLD_DEEPBIND, so that the library finds its own functions before any other copy. When SkiaSharp
/// loads it later, the dynamic linker hands back this copy, with this binding. So this must run before
/// anything that can load a font: it is called at the start of Program.Main.</para>
///
/// <para>RTLD_DEEPBIND is a glibc feature. Every Linux build of rpm is a glibc build.</para>
/// </summary>
[SupportedOSPlatform("linux")]
internal static class LinuxHarfBuzz
{
    private const int RtldNow = 0x002;
    private const int RtldDeepBind = 0x008;

    /// <summary>Opens the app's libHarfBuzzSharp.so with its own functions first. Best effort: when the
    /// file is not next to the binary, or the open fails, SkiaSharp loads it as it always does.</summary>
    public static void BindToItself()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "libHarfBuzzSharp.so");
        if (!File.Exists(path))
            return;

        try
        {
            if (dlopen(path, RtldNow | RtldDeepBind) == IntPtr.Zero)
                Console.Error.WriteLine($"[fonts] libHarfBuzzSharp.so did not open with its own binding: {Marshal.PtrToStringAnsi(dlerror())}");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // No libdl.so.2: not a glibc system. SkiaSharp loads the library itself.
        }
    }

    // libdl.so.2 is still installed by every glibc, which moved these into libc.so.6.
    [DllImport("libdl.so.2")] private static extern IntPtr dlopen(string fileName, int flags);
    [DllImport("libdl.so.2")] private static extern IntPtr dlerror();
}
