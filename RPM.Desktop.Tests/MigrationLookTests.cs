using RPM.Core.Migration;
using RPM.Desktop.Presentation.Dialogs;
using Windows.UI;

namespace RPM.Desktop.Tests;

/// <summary>The accent and logo of each app in the import window. The web app uses the same values
/// (src/migration/look.ts).</summary>
public class MigrationLookTests
{
    [Fact]
    public void Each_app_has_an_accent_of_the_rpm_palette()
    {
        Assert.Equal(Color.FromArgb(0xFF, 0xEF, 0xAF, 0x12), MigrationLook.Of(SourceKind.MusicBee).Accent);
        Assert.Equal(Color.FromArgb(0xFF, 0xEA, 0x15, 0x4E), MigrationLook.Of(SourceKind.ITunes).Accent);
        Assert.Equal(Color.FromArgb(0xFF, 0xAC, 0x52, 0x8D), MigrationLook.Of(SourceKind.Jellyfin).Accent);
        Assert.Equal(Color.FromArgb(0xFF, 0xEF, 0xAF, 0x12), MigrationLook.Of(SourceKind.Plex).Accent);
        Assert.Equal(Color.FromArgb(0xFF, 0x47, 0x50, 0xAE), MigrationLook.Of(SourceKind.Navidrome).Accent);
        Assert.Equal(Color.FromArgb(0xFF, 0x03, 0x71, 0xD0), MigrationLook.Of(SourceKind.IBroadcast).Accent);
        Assert.Equal(Color.FromArgb(0xFF, 0xCC, 0x6E, 0x11), MigrationLook.Of(SourceKind.PlaylistFiles).Accent);
    }

    [Fact]
    public void Every_app_logo_is_a_template_in_the_brand_marks_and_playlist_files_have_none()
    {
        var marks = File.ReadAllText(Path.Combine(ReleaseToolsTests.RepoRoot(), "RPM.Desktop", "Themes", "BrandMarks.xaml"));
        foreach (var kind in Enum.GetValues<SourceKind>().Where(k => k != SourceKind.PlaylistFiles))
        {
            var mark = MigrationLook.Of(kind).Mark;
            Assert.NotNull(mark);
            Assert.Contains($"x:Key=\"{mark}\"", marks, StringComparison.Ordinal);
        }
        Assert.Null(MigrationLook.Of(SourceKind.PlaylistFiles).Mark);
    }

    [Fact]
    public void The_band_tint_is_the_accent_fading_to_nothing_on_the_right()
    {
        var head = MigrationLook.Of(SourceKind.Jellyfin).Head;

        Assert.Equal([0, 0.55, 1], head.Select(s => s.Offset));
        Assert.Equal([122, 41, 0], head.Select(s => (int)s.Colour.A));
        Assert.All(head, s => Assert.Equal((0xAC, 0x52, 0x8D), (s.Colour.R, s.Colour.G, s.Colour.B)));
    }

    [Fact]
    public void The_chosen_option_is_the_accent_at_about_a_quarter()
    {
        var selected = MigrationLook.Of(SourceKind.Navidrome).Selected;

        Assert.Equal(Color.FromArgb(66, 0x47, 0x50, 0xAE), selected);
    }
}
