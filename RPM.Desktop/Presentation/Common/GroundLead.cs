using Windows.UI;

namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// The colour a page stands on, read off a picture: a record's page in Pegasus stands on its sleeve's
/// colour (see PegasusChrome.WashRecord). The Android apps (GroundLead.kt) and the iPhone (GroundLead in
/// RPMDesign) have the same rule with the same numbers.
///
/// <para><b>The picture's best vivid colour, not its most common one.</b> The colour most of a sleeve is
/// made of is very often its background: grey, beige or white. A page led by that is a grey page. The
/// vivid colour is the one a person remembers the sleeve by. A picture with no vivid colour at all (black
/// and white) is led by its most common colour instead.</para>
///
/// <para><b>No brighter than <see cref="MostLuminance"/>.</b> The page's text is white. A yellow or a pale
/// blue as the ground would leave it hard to read, so a brighter colour is darkened, in linear light, to
/// exactly that brightness. Its hue and its saturation stay as they are.</para>
/// </summary>
internal static class GroundLead
{
    /// <summary>The brightest the colour may be, as relative luminance (0 is black, 1 is white). White
    /// over it has a contrast of about 4:1, and the shade over the page raises that further.</summary>
    public const double MostLuminance = 0.2;

    /// <summary>The page's colour from the picture's best vivid colour (<paramref name="glow"/>) and its
    /// most common one (<paramref name="dominant"/>), as VinylPressing.PaletteFromArt gives them. Null
    /// when the picture gave neither.</summary>
    public static Color? Of(Color? glow, Color? dominant)
    {
        if ((glow ?? dominant) is not { } colour)
            return null;

        var r = Linear(colour.R);
        var g = Linear(colour.G);
        var b = Linear(colour.B);
        var luminance = (0.2126 * r) + (0.7152 * g) + (0.0722 * b);
        if (luminance <= MostLuminance)
            return Color.FromArgb(0xFF, colour.R, colour.G, colour.B);

        var k = MostLuminance / luminance;
        return Color.FromArgb(0xFF, Encoded(r * k), Encoded(g * k), Encoded(b * k));
    }

    private static double Linear(byte value)
    {
        var c = value / 255.0;
        return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    }

    private static byte Encoded(double value)
    {
        var c = Math.Clamp(value, 0, 1);
        var e = c <= 0.0031308 ? c * 12.92 : (1.055 * Math.Pow(c, 1 / 2.4)) - 0.055;
        return (byte)Math.Round(Math.Clamp(e, 0, 1) * 255);
    }
}
