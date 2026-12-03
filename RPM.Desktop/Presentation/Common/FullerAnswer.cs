using System.Runtime.CompilerServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media.Animation;
using RPM.Desktop.Presentation.Controls;

namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// How a screen takes a fuller answer about what it already shows: in place, without starting again.
///
/// <para>The catalogue can answer at once with part of what it knows, and with the rest some seconds later
/// (see <c>Reply</c>). The screen showed the part. When the rest arrives, the panel is painted again by the
/// screen's own painter, then moves from the height it had to the height it needs, so what is under it slides
/// rather than jumps. A part that was hidden and is shown now fades in. Nothing fades out, and a part that was
/// already shown is not faded again.</para>
/// </summary>
internal static class FullerAnswer
{
    /// <summary>How long a new part takes to fade in, and the panel to reach its new height. The same as the
    /// band photo's cross-fade.</summary>
    public const double Ms = 420;

    /// <summary>The height move running on each panel, so a second answer continues from where the first
    /// one is instead of starting a second move on the same property.</summary>
    private static readonly ConditionalWeakTable<FrameworkElement, Storyboard> Moving = new();

    /// <summary>Paints the fuller answer with <paramref name="paint"/>, then grows <paramref name="panel"/> to
    /// its new height and fades in each of <paramref name="parts"/> that <paramref name="paint"/> showed.</summary>
    /// <param name="panel">The element whose height changes: the stack the parts are in.</param>
    /// <param name="parts">The blocks the painter may show or hide.</param>
    public static void Paint(FrameworkElement panel, IReadOnlyList<FrameworkElement> parts, Action paint)
    {
        var was = panel.ActualHeight;
        var hidden = parts.Where(part => part.Visibility != Visibility.Visible).ToList();

        paint();

        foreach (var part in hidden)
            if (part.Visibility == Visibility.Visible)
                FadeIn(part);
        Grow(panel, was);
    }

    /// <summary>Fades a part in from nothing.</summary>
    public static void FadeIn(FrameworkElement part)
    {
        var fade = new ChromeFade(part);
        fade.To(0, 0);
        fade.To(1, Ms);
    }

    /// <summary>Moves <paramref name="panel"/> from <paramref name="was"/> to the height its content needs now,
    /// then gives it back its own height (Auto), so the next change is measured from what it holds.</summary>
    public static void Grow(FrameworkElement panel, double was)
    {
        if (Moving.TryGetValue(panel, out var running))
        {
            running.Stop();
            Moving.Remove(panel);
        }
        panel.Height = double.NaN;

        // A panel that was not laid out yet has nothing to move from.
        if (was <= 0.5 || panel.ActualWidth <= 0)
            return;

        panel.Measure(new Windows.Foundation.Size(panel.ActualWidth, double.PositiveInfinity));
        var wants = panel.DesiredSize.Height;
        if (wants <= 0 || Math.Abs(was - wants) <= 0.5)
            return;

        var move = new DoubleAnimation
        {
            From = was,
            To = wants,
            Duration = TimeSpan.FromMilliseconds(Ms),
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(move, panel);
        Storyboard.SetTargetProperty(move, "Height");

        var story = new Storyboard();
        story.Children.Add(move);

        // Back to Auto at the end, always: a panel left at a fixed height would clip the next answer.
        story.Completed += (_, _) =>
        {
            if (Moving.TryGetValue(panel, out var mine) && ReferenceEquals(mine, story))
            {
                Moving.Remove(panel);
                panel.Height = double.NaN;
            }
        };

        panel.Height = was;
        Moving.AddOrUpdate(panel, story);
        story.Begin();
    }
}
