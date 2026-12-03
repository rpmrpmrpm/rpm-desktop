using Microsoft.UI.Xaml;

namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// Fades an element in when it is shown after it was loaded, so a mark that comes with a late answer (the
/// star on the song the world plays most) comes in rather than appearing. An element that is shown before
/// it is loaded, with its row, is not faded.
/// </summary>
public static class ShownFade
{
    public static readonly DependencyProperty IsOnProperty = DependencyProperty.RegisterAttached(
        "IsOn", typeof(bool), typeof(ShownFade), new PropertyMetadata(false, OnIsOnChanged));

    public static bool GetIsOn(UIElement element) => (bool)element.GetValue(IsOnProperty);

    public static void SetIsOn(UIElement element, bool value) => element.SetValue(IsOnProperty, value);

    private static void OnIsOnChanged(DependencyObject owner, DependencyPropertyChangedEventArgs e)
    {
        if (owner is not FrameworkElement element || e.NewValue is not true || e.OldValue is true)
            return;

        element.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (sender, _) =>
        {
            if (sender is FrameworkElement shown && shown.Visibility == Visibility.Visible && shown.IsLoaded
                && GetIsOn(shown))
                PictureFade.In(shown);
        });
    }
}
