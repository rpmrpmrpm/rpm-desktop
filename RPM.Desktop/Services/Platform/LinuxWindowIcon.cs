using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.UI.Xaml;
using SkiaSharp;

namespace RPM.Desktop.Services.Platform;

/// <summary>Gives a window the app icon on Linux: the icon in the native title bar, the task bar and the
/// window switcher.
///
/// <para>Uno's X11 backend sets <c>_NET_WM_ICON</c> only from the Logo in a Package.appxmanifest, and the
/// desktop head has no manifest. Without the property, KWin draws its own fallback icon in the title bar.
/// So this class writes the property itself, from <c>Assets/Icons/window-icon.ico</c>, the same file the
/// Windows head uses (see <c>App.TrySetWindowIcon</c>). Every size in the .ico is written, and the window
/// manager picks the one it needs. The small sizes in that file are drawn for small sizes, so they stay
/// sharp.</para>
///
/// <para>This is best effort. With no X11 session, a missing libX11 or a missing icon file, the window keeps
/// the fallback icon. It never throws into the caller.</para>
/// </summary>
[SupportedOSPlatform("linux")]
internal static class LinuxWindowIcon
{
    /// <summary>The sizes that are written, if the .ico has them. A size that the .ico does not have is
    /// scaled down from the largest one.</summary>
    private static readonly int[] Sizes = { 16, 24, 32, 48, 64, 128, 256 };

    private const int PropModeReplace = 0;

    /// <summary>Fire and forget: reads the icon and writes it to the window off the interface thread.
    /// Call it once the window exists.</summary>
    public static void Apply(Window window)
    {
        if (XWindowId(window) is not { } xid)
            return;

        _ = Task.Run(() =>
        {
            try { Write(xid); }
            catch { /* The icon is cosmetic. A failure must never break the launch. */ }
        });
    }

    /// <summary>The X11 window behind a XAML window, or null when the head is not X11.</summary>
    private static IntPtr? XWindowId(Window window)
    {
#if RPM_WINUI
        return null;
#else
        try
        {
            return Uno.UI.Xaml.WindowHelper.GetNativeWindow(window)
                is Uno.UI.NativeElementHosting.X11NativeWindow { WindowId: var id } && id != IntPtr.Zero
                ? id
                : null;
        }
        catch { return null; }
#endif
    }

    private static void Write(IntPtr xid)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", "Icons", "window-icon.ico");
        if (!File.Exists(path))
            return;

        var data = IconData(path);
        if (data.Length == 0)
            return;

        // A connection of its own. X11 lets any client change a property on any window, and a second
        // connection keeps this code out of the way of Uno's.
        var display = XOpenDisplay(null);
        if (display == IntPtr.Zero)
            return;
        try
        {
            var netWmIcon = XInternAtom(display, "_NET_WM_ICON", false);
            var cardinal = XInternAtom(display, "CARDINAL", false);
            _ = XChangeProperty(display, xid, netWmIcon, cardinal, 32, PropModeReplace, data, data.Length);
            _ = XFlush(display);
        }
        finally
        {
            _ = XCloseDisplay(display);
        }
    }

    /// <summary>
    /// The icon in the <c>_NET_WM_ICON</c> layout: for each size, the width, the height, then one ARGB pixel
    /// per item, row by row.
    ///
    /// <para>Xlib takes format-32 data as C longs, which are 64 bits on a 64-bit system. So each item is an
    /// <c>nint</c>, with the value in its low 32 bits.</para>
    /// </summary>
    private static nint[] IconData(string path)
    {
        using var stream = File.OpenRead(path);
        using var codec = SKCodec.Create(stream);
        if (codec is null)
            return [];

        // Skia's .ico codec reports the largest image in the file, and decodes another image in the file
        // when it is asked for that image's size.
        using var largest = Decode(codec, codec.Info.Width, codec.Info.Height);
        if (largest is null)
            return [];

        var data = new List<nint>();
        foreach (var size in Sizes.Where(s => s <= Math.Min(largest.Width, largest.Height)))
        {
            using var bitmap = Decode(codec, size, size)
                ?? largest.Resize(Info(size, size), new SKSamplingOptions(SKCubicResampler.Mitchell));
            if (bitmap is null)
                continue;

            data.Add(bitmap.Width);
            data.Add(bitmap.Height);
            foreach (var p in bitmap.Pixels)
                data.Add((nint)(uint)(p.Alpha << 24 | p.Red << 16 | p.Green << 8 | p.Blue));
        }
        return data.ToArray();
    }

    /// <summary>One image from the file at the given size, or null when the file has no image of that
    /// size.</summary>
    private static SKBitmap? Decode(SKCodec codec, int width, int height)
    {
        var bitmap = new SKBitmap(Info(width, height));
        if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) == SKCodecResult.Success)
            return bitmap;
        bitmap.Dispose();
        return null;
    }

    private static SKImageInfo Info(int width, int height)
        => new(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);

    // ── libX11 ──
    [DllImport("libX11.so.6")] private static extern IntPtr XOpenDisplay(string? name);
    [DllImport("libX11.so.6")] private static extern int XCloseDisplay(IntPtr display);
    [DllImport("libX11.so.6")] private static extern nint XInternAtom(IntPtr display, string name, bool onlyIfExists);
    [DllImport("libX11.so.6")] private static extern int XFlush(IntPtr display);

    [DllImport("libX11.so.6")]
    private static extern int XChangeProperty(
        IntPtr display, IntPtr window, nint property, nint type, int format, int mode,
        nint[] data, int nelements);
}
