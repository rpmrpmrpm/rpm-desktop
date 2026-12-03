using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// Puts a picture on an Image and waits until it has been drawn. An Image is drawn a frame or more after its
/// source is set, also for a picture that is already decoded. Anything that must not change before the new
/// picture is on screen (the layer under it, a label it takes the place of) waits for this. UI thread only.
/// </summary>
internal static class ImageDrawn
{
    /// <summary>Puts <paramref name="picture"/> on <paramref name="image"/> and completes once it has been
    /// drawn: when the image is opened, or after three frames where none is reported, and then two frames
    /// more.</summary>
    public static async Task SetAsync(Image image, ImageSource picture)
    {
        var opened = new TaskCompletionSource();
        void Opened(object sender, RoutedEventArgs e) => opened.TrySetResult();
        image.ImageOpened += Opened;
        try
        {
            image.Source = picture;
            await Task.WhenAny(opened.Task, FramesAsync(3));
        }
        finally
        {
            image.ImageOpened -= Opened;
        }

        await FramesAsync(2);
    }

    /// <summary>Completes after <paramref name="count"/> frames have been rendered.</summary>
    private static Task FramesAsync(int count)
    {
        var done = new TaskCompletionSource();
        var left = count;
        void Tick(object? sender, object e)
        {
            if (--left > 0)
                return;
            CompositionTarget.Rendering -= Tick;
            done.TrySetResult();
        }

        CompositionTarget.Rendering += Tick;
        return done.Task;
    }
}
