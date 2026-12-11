using Windows.UI;

namespace RPM.Desktop.Presentation.Settings;

/// <summary>The logo the folder picker draws in its title band. The shapes are in
/// LinkedFoldersDialog.xaml.</summary>
public enum LinkedLogo
{
    None,
    Dropbox,
    OneDrive,
    GoogleDrive,
}

/// <summary>A colour in the tint of the title band, at <paramref name="Offset"/> from the left (0 to
/// 1).</summary>
public readonly record struct TintStop(Color Colour, double Offset);

/// <summary>
/// The colours and logo of a storage provider, for the folder picker. <see cref="P1"/> is the main colour
/// (ticks, the chosen row), <see cref="P2"/> a lighter one (the count bar, small marks), <see cref="Glow"/>
/// a soft ring around a tick, and <see cref="Head"/> the gradient laid over the vinyl band at the top of
/// the window. The web app uses the same values (src/linked/brand.ts); change both.
/// </summary>
public sealed record LinkedBrand(LinkedLogo Logo, Color P1, Color P2, Color Glow, IReadOnlyList<TintStop> Head)
{
    private static readonly LinkedBrand Dropbox = new(
        LinkedLogo.Dropbox, Rgb(0x00, 0x61, 0xFE), Rgb(0x5B, 0x9B, 0xFF), Rgba(0x00, 0x61, 0xFE, 0.3),
        [new(Rgba(0x00, 0x61, 0xFE, 0.62), 0), new(Rgba(0x00, 0x61, 0xFE, 0.2), 0.55), new(Rgba(0x00, 0x61, 0xFE, 0), 1)]);

    private static readonly LinkedBrand OneDrive = new(
        LinkedLogo.OneDrive, Rgb(0x0F, 0x78, 0xD4), Rgb(0x28, 0xA8, 0xEA), Rgba(0x0F, 0x78, 0xD4, 0.3),
        [new(Rgba(0x0F, 0x78, 0xD4, 0.55), 0), new(Rgba(0x28, 0xA8, 0xEA, 0.18), 0.55), new(Rgba(0x28, 0xA8, 0xEA, 0), 1)]);

    private static readonly LinkedBrand GoogleDrive = new(
        LinkedLogo.GoogleDrive, Rgb(0x1A, 0x73, 0xE8), Rgb(0x34, 0xA8, 0x53), Rgba(0x1A, 0x73, 0xE8, 0.3),
        [
            new(Rgba(0x1A, 0x73, 0xE8, 0.42), 0), new(Rgba(0x34, 0xA8, 0x53, 0.22), 0.35),
            new(Rgba(0xFB, 0xBC, 0x04, 0.12), 0.6), new(Rgba(0xFB, 0xBC, 0x04, 0), 0.85),
        ]);

    private static readonly LinkedBrand Plain = new(
        LinkedLogo.None, Rgb(0x5F, 0x7F, 0x99), Rgb(0x9B, 0xB7, 0xCC), Rgba(0x5F, 0x7F, 0x99, 0.3),
        [new(Rgba(0, 0, 0, 0.3), 0), new(Rgba(0, 0, 0, 0), 1)]);

    /// <summary>The look of <paramref name="provider"/>, or a plain one for a provider rpm has no colours
    /// for.</summary>
    public static LinkedBrand Of(string provider) => provider switch
    {
        "dropbox" => Dropbox,
        "onedrive" => OneDrive,
        "googledrive" => GoogleDrive,
        _ => Plain,
    };

    /// <summary><paramref name="share"/> of <paramref name="a"/> and the rest of <paramref name="b"/>,
    /// channel by channel, as CSS <c>color-mix(in srgb, ...)</c> does.</summary>
    public static Color Mix(Color a, Color b, double share)
    {
        byte Channel(byte x, byte y) => (byte)Math.Round(x * share + y * (1 - share));
        return Color.FromArgb(Channel(a.A, b.A), Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B));
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(0xFF, r, g, b);

    private static Color Rgba(byte r, byte g, byte b, double alpha) => Color.FromArgb((byte)Math.Round(alpha * 255), r, g, b);
}
