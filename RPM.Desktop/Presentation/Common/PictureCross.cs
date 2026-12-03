using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// Changes a picture that is built in code, and may be on screen, from one photograph to another without a
/// jump. The picture shown now is copied to a leaving layer over the place, the new picture is put under it,
/// and the leaving layer fades out over <see cref="FullerAnswer.Ms"/>.
///
/// <para>A place that shows nothing yet gets the new picture at once. A change asked for during a fade waits
/// until the fade lands, and only the newest one waits (see <see cref="CrossFades{T}"/>). Called on the UI
/// thread only.</para>
/// </summary>
internal static class PictureCross
{
    /// <summary>
    /// Puts <paramref name="picture"/> on <paramref name="image"/>. The leaving copy is a second Image with the
    /// same size and placement, added just above it in the same panel, so the panel's clip (a round frame)
    /// clips the copy too. An image that is not in a panel changes at once.
    /// </summary>
    public static void Image(Image image, ImageSource? picture)
    {
        if (image.Source is null || image.Parent is not Panel)
        {
            Crossings.TryGetValue(image, out var idle);
            idle?.Fades.Clear();
            image.Source = picture;
            return;
        }

        var crossing = Crossings.GetValue(image, _ => new ImageCrossing(image));
        if (crossing.Fades.Start(picture))
            crossing.Begin(picture);
    }

    /// <summary>
    /// Puts <paramref name="fill"/> on <paramref name="square"/> as its background. The leaving copy is a
    /// Border with the old background, set as the square's child. A square that has a child of its own, or
    /// no background yet, changes at once.
    /// </summary>
    public static void Fill(Border square, Brush? fill)
    {
        if (square.Background is null || (square.Child is not null && !Fills.TryGetValue(square, out _)))
        {
            square.Background = fill;
            return;
        }

        var crossing = Fills.GetValue(square, _ => new FillCrossing(square));
        if (crossing.Fades.Start(fill))
            crossing.Begin(fill);
    }

    private static readonly ConditionalWeakTable<Image, ImageCrossing> Crossings = new();
    private static readonly ConditionalWeakTable<Border, FillCrossing> Fills = new();

    private sealed class ImageCrossing(Image image)
    {
        public readonly CrossFades<ImageSource?> Fades = new();
        private Image? _leaving;

        public void Begin(ImageSource? picture)
        {
            // The image can leave its panel between two changes (a row taken down). Then there is nothing to
            // fade over, and the change is made at once.
            if (image.Parent is not Panel panel || image.Source is null)
            {
                image.Source = picture;
                _leaving = null;
                if (Fades.Landed(out var next))
                    Begin(next);
                return;
            }

            var leaving = _leaving = new Image
            {
                Source = image.Source,
                Stretch = image.Stretch,
                Width = image.Width,
                Height = image.Height,
                Margin = image.Margin,
                HorizontalAlignment = image.HorizontalAlignment,
                VerticalAlignment = image.VerticalAlignment,
                IsHitTestVisible = false,
            };
            Grid.SetRow(leaving, Grid.GetRow(image));
            Grid.SetColumn(leaving, Grid.GetColumn(image));
            Grid.SetRowSpan(leaving, Grid.GetRowSpan(image));
            Grid.SetColumnSpan(leaving, Grid.GetColumnSpan(image));
            panel.Children.Insert(panel.Children.IndexOf(image) + 1, leaving);

            image.Source = picture;
            new Dissolve(leaving, "picture cross").To(0, TimeSpan.FromMilliseconds(FullerAnswer.Ms), () => Landed(leaving));
        }

        /// <summary>A fade has landed. Its own copy is taken away. Only the newest fade goes on to the change
        /// that waits: an older one belongs to a change that <see cref="Image"/> put at once since.</summary>
        private void Landed(Image leaving)
        {
            if (leaving.Parent is Panel panel)
                panel.Children.Remove(leaving);
            if (!ReferenceEquals(leaving, _leaving))
                return;
            _leaving = null;
            if (Fades.Landed(out var next))
                Begin(next);
        }
    }

    private sealed class FillCrossing(Border square)
    {
        public readonly CrossFades<Brush?> Fades = new();

        public void Begin(Brush? fill)
        {
            if (square.Background is null)
            {
                square.Background = fill;
                if (Fades.Landed(out var next))
                    Begin(next);
                return;
            }

            var leaving = new Border
            {
                Background = square.Background,
                CornerRadius = square.CornerRadius,
                IsHitTestVisible = false,
            };
            square.Child = leaving;
            square.Background = fill;
            new Dissolve(leaving, "picture cross").To(0, TimeSpan.FromMilliseconds(FullerAnswer.Ms), () => Landed(leaving));
        }

        private void Landed(Border leaving)
        {
            if (ReferenceEquals(square.Child, leaving))
                square.Child = null;
            if (Fades.Landed(out var next))
                Begin(next);
        }
    }
}
