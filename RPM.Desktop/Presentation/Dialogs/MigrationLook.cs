using RPM.Core.Migration;
using RPM.Desktop.Presentation.Settings;
using Windows.UI;

namespace RPM.Desktop.Presentation.Dialogs;

/// <summary>
/// The look of a source app in the import window.
///
/// <para><see cref="Accent"/> is a colour of the rpm palette (Assets/RpmPalette.xaml). The window uses it
/// where rpm uses its accent: the tint over the vinyl band, the focused field, the chosen place to import
/// to, and the current step. Everything else keeps rpm's own look. The app's own colours stay in its logo:
/// <see cref="Mark"/> is the key of its template in Themes/BrandMarks.xaml, or null for playlist files,
/// which have no app and are drawn as a square in the accent with the list icon.</para>
///
/// <para>The web app uses the same values (src/migration/look.ts); change both.</para>
/// </summary>
public sealed record MigrationLook(Color Accent, string? Mark)
{
    private static readonly Color Gold = Rgb(0xEF, 0xAF, 0x12);
    private static readonly Color Crimson = Rgb(0xEA, 0x15, 0x4E);
    private static readonly Color Magenta = Rgb(0xAC, 0x52, 0x8D);
    private static readonly Color Indigo = Rgb(0x47, 0x50, 0xAE);
    private static readonly Color Azure = Rgb(0x03, 0x71, 0xD0);
    private static readonly Color Rust = Rgb(0xCC, 0x6E, 0x11);

    public static MigrationLook Of(SourceKind kind) => kind switch
    {
        SourceKind.MusicBee => new(Gold, "BrandMarkMusicBee"),
        SourceKind.ITunes => new(Crimson, "BrandMarkITunes"),
        SourceKind.Jellyfin => new(Magenta, "BrandMarkJellyfin"),
        SourceKind.Plex => new(Gold, "BrandMarkPlex"),
        SourceKind.Navidrome => new(Indigo, "BrandMarkNavidrome"),
        // iBroadcast's own mark is grey, so its accent is a blue of the palette.
        SourceKind.IBroadcast => new(Azure, "BrandMarkIBroadcast"),
        _ => new(Rust, null),
    };

    /// <summary>The gradient laid over the vinyl band: the accent at the left, fading to nothing.</summary>
    public IReadOnlyList<TintStop> Head => [new(Alpha(0.48), 0), new(Alpha(0.16), 0.55), new(Alpha(0), 1)];

    /// <summary>The background of the chosen option and of the current step.</summary>
    public Color Selected => Alpha(0.26);

    private Color Alpha(double alpha) => Color.FromArgb((byte)Math.Round(alpha * 255), Accent.R, Accent.G, Accent.B);

    private static Color Rgb(byte r, byte g, byte b) => Color.FromArgb(0xFF, r, g, b);
}
