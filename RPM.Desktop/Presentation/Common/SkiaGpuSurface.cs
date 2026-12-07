#if RPM_WINUI
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using SkiaSharp;
using SkiaSharp.Views.Windows;
using Windows.Foundation;

namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// A Skia canvas drawn by the graphics card, for the WinUI head. Use it for a picture that changes on
/// every frame and fills a large part of the screen. <see cref="SkiaSurface"/> is the canvas for
/// everything else. The Skia head does not need this type: its <c>SKCanvasElement</c> already draws
/// with the graphics card. See the <c>using</c> alias in AlbumCarouselView for how a caller picks the
/// right type on each head.
///
/// <para><b>Why it exists.</b> <see cref="SkiaSurface"/> on this head is <c>SKXamlCanvas</c>. It draws
/// with the processor, at the screen's resolution, on the UI thread. That is fine for the library grid,
/// which repaints a few rows. It is not fine for the album carousel in Pegasus: twelve covers drawn in
/// perspective with their shadows, over a full screen of gradients, take about 70 ms a frame at
/// 2560x1440. That is about 14 frames a second, and the processor cannot be made fast enough for 30.
/// Here the same drawing goes to the graphics card and costs the UI thread little more than the calls
/// that describe it.</para>
///
/// <para><b>How.</b> The base class, SkiaSharp's <see cref="AngleSwapChainPanel"/>, is a XAML
/// <c>SwapChainPanel</c> with an OpenGL ES context from ANGLE, which runs on Direct3D 11. The frame goes
/// straight to the compositor: nothing is read back or copied. The DLLs it needs (libEGL, libGLESv2
/// and SkiaSharp.Views.WinUI.Native) come with the SkiaSharp.Views.WinUI package.</para>
///
/// <para><b>Traps.</b></para>
/// <list type="bullet">
/// <item>The interface is made with <see cref="GRGlInterface.CreateAngle()"/>, never
/// <see cref="GRGlInterface.Create()"/>. Create tries the desktop OpenGL of the context that is current
/// on the thread first. Pegasus's room and the visualizers make a WGL context current on this same
/// thread (see WinGlCanvas). If one were current when the first frame is drawn, Skia would draw with
/// the wrong library into the wrong context. SkiaSharp's own SKSwapChainPanel uses Create, which is why
/// this class does not derive from it.</item>
/// <item>The base class draws at once, on the calling thread, when <c>Invalidate</c> is called.
/// <see cref="Redraw"/> therefore queues one frame and drops the requests that come before it is drawn.
/// Without this, every caller's request in one frame would draw and present a whole frame.</item>
/// <item>The swap chain is not transparent in the way a XAML element is. Draw a full background.</item>
/// <item>A canvas is not a hit-test target. Put a transparent <c>Border</c> over it for the pointer, as
/// for <see cref="SkiaSurface"/>.</item>
/// </list>
/// </summary>
internal sealed partial class SkiaGpuSurface : AngleSwapChainPanel
{
    private const int FramebufferBinding = 0x8CA6;   // GL_FRAMEBUFFER_BINDING
    private const int StencilBits = 0x0D57;          // GL_STENCIL_BITS
    private const int Samples = 0x80A9;              // GL_SAMPLES
    private const uint Rgba8 = 0x8058;               // GL_RGBA8

    private GRGlInterface? _gl;
    private GRContext? _context;
    private GRBackendRenderTarget? _target;
    private SKSurface? _surface;
    private SKSizeI _size;
    private bool _queued;

    public SkiaGpuSurface()
    {
        // Both false: a frame is drawn only when it is asked for, and on the UI thread, where the state
        // that the picture is drawn from is changed.
        DrawInBackground = false;
        EnableRenderLoop = false;
    }

    /// <summary>What to draw. The size is in logical pixels.</summary>
    public Action<SKCanvas, Size>? Draw { get; init; }

    /// <summary>How long the last frame took on the UI thread, in milliseconds: the drawing calls, the
    /// flush to the graphics card and the present.</summary>
    public double LastFrameMs { get; private set; }

    /// <summary>Asks for a repaint, once, after the code running now. Asking again before it is drawn
    /// has no further effect.</summary>
    public void Redraw()
    {
        if (_queued)
            return;
        _queued = DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
        {
            _queued = false;
            Invalidate();
        });
    }

    protected override void OnRenderFrame(Rect rect)
    {
        var started = Stopwatch.GetTimestamp();
        if (_context is null)
        {
            _gl = GRGlInterface.CreateAngle();
            _context = _gl is null ? null : GRContext.CreateGl(_gl);
            if (_context is null)
            {
                RPM.Core.Diagnostics.Said.Line("gl", "skia on ANGLE: no context");
                return;
            }
        }

        var size = new SKSizeI((int)rect.Width, (int)rect.Height);
        if (size.Width <= 0 || size.Height <= 0)
            return;

        if (_surface is null || _target is null || !_target.IsValid || size != _size)
        {
            _surface?.Dispose();
            _target?.Dispose();
            glGetIntegerv(FramebufferBinding, out var framebuffer);
            glGetIntegerv(StencilBits, out var stencil);
            glGetIntegerv(Samples, out var samples);
            samples = Math.Min(samples, _context.GetMaxSurfaceSampleCount(SKColorType.Rgba8888));
            _target = new GRBackendRenderTarget(size.Width, size.Height, samples, stencil,
                                                new GRGlFramebufferInfo((uint)framebuffer, Rgba8));
            _surface = SKSurface.Create(_context, _target, GRSurfaceOrigin.BottomLeft, SKColorType.Rgba8888);
            _size = size;
            if (_surface is null)
            {
                RPM.Core.Diagnostics.Said.Line("gl", $"skia on ANGLE: no surface at {size.Width}x{size.Height}");
                return;
            }
        }

        var canvas = _surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        if (Draw is { } draw)
        {
            var scale = (float)ContentsScale;
            if (scale <= 0 || float.IsNaN(scale))
                scale = 1;
            canvas.Save();
            canvas.Scale(scale);
            draw(canvas, new Size(size.Width / scale, size.Height / scale));
            canvas.Restore();
        }
        _context.Flush();
        LastFrameMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    }

    protected override void OnDestroyingContext()
    {
        base.OnDestroyingContext();
        _surface?.Dispose();
        _surface = null;
        _target?.Dispose();
        _target = null;

        // The GL context is going away with the panel. Abandon, not release: there is nothing left to
        // give the textures back to.
        _context?.AbandonContext(false);
        _context?.Dispose();
        _context = null;
        _gl?.Dispose();
        _gl = null;
    }

    // The same libGLESv2 that ANGLE loaded for the base class, so the call reads the context it made current.
    [LibraryImport("libGLESv2")]
    private static partial void glGetIntegerv(int name, out int value);
}
#endif
