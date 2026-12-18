using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace RPM.Desktop.Presentation.Settings;

/// <summary>
/// The logo of a storage provider, drawn from shapes. It shows nothing for <see cref="LinkedLogo.None"/>.
/// </summary>
public sealed partial class ProviderLogo : UserControl
{
    public static readonly DependencyProperty LogoProperty = DependencyProperty.Register(
        nameof(Logo), typeof(LinkedLogo), typeof(ProviderLogo),
        new PropertyMetadata(LinkedLogo.None, (d, _) => ((ProviderLogo)d).Show()));

    public static readonly DependencyProperty OnBrandColourProperty = DependencyProperty.Register(
        nameof(OnBrandColour), typeof(bool), typeof(ProviderLogo),
        new PropertyMetadata(false, (d, _) => ((ProviderLogo)d).Show()));

    private static readonly Brush White = new SolidColorBrush(Microsoft.UI.Colors.White);
    private static readonly Brush DropboxBlue = new SolidColorBrush(LinkedBrand.Of("dropbox").P1);

    public ProviderLogo()
    {
        InitializeComponent();
        Show();
    }

    /// <summary>Which logo is shown.</summary>
    public LinkedLogo Logo
    {
        get => (LinkedLogo)GetValue(LogoProperty);
        set => SetValue(LogoProperty, value);
    }

    /// <summary>The logo is drawn over the provider's own colour, as in the folder picker's title band.
    /// Dropbox's mark is then white, because blue on its own blue cannot be seen. The other logos keep
    /// their colours.</summary>
    public bool OnBrandColour
    {
        get => (bool)GetValue(OnBrandColourProperty);
        set => SetValue(OnBrandColourProperty, value);
    }

    private void Show()
    {
        DropboxLogo.Visibility = Logo == LinkedLogo.Dropbox ? Visibility.Visible : Visibility.Collapsed;
        OneDriveLogo.Visibility = Logo == LinkedLogo.OneDrive ? Visibility.Visible : Visibility.Collapsed;
        GoogleDriveLogo.Visibility = Logo == LinkedLogo.GoogleDrive ? Visibility.Visible : Visibility.Collapsed;
        DropboxMark.Fill = OnBrandColour ? White : DropboxBlue;
    }
}
