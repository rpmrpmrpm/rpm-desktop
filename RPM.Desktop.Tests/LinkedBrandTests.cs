using RPM.Desktop.Presentation.Settings;
using Windows.UI;

namespace RPM.Desktop.Tests;

/// <summary>The colours of each storage provider in the folder picker. The web app uses the same values
/// (src/linked/brand.ts).</summary>
public class LinkedBrandTests
{
    [Fact]
    public void Each_provider_has_its_own_colours_and_logo_and_an_unknown_one_a_plain_look()
    {
        Assert.Equal(Color.FromArgb(0xFF, 0x00, 0x61, 0xFE), LinkedBrand.Of("dropbox").P1);
        Assert.Equal(Color.FromArgb(0xFF, 0x0F, 0x78, 0xD4), LinkedBrand.Of("onedrive").P1);
        Assert.Equal(Color.FromArgb(0xFF, 0x34, 0xA8, 0x53), LinkedBrand.Of("googledrive").P2);
        Assert.Equal(LinkedLogo.Dropbox, LinkedBrand.Of("dropbox").Logo);
        Assert.Equal(LinkedLogo.OneDrive, LinkedBrand.Of("onedrive").Logo);
        Assert.Equal(LinkedLogo.GoogleDrive, LinkedBrand.Of("googledrive").Logo);
        Assert.Equal(LinkedLogo.None, LinkedBrand.Of("other").Logo);
    }

    [Fact]
    public void The_band_tint_fades_to_nothing_on_the_right()
    {
        foreach (var provider in new[] { "dropbox", "onedrive", "googledrive", "other" })
        {
            var head = LinkedBrand.Of(provider).Head;
            Assert.Equal(0, head[0].Offset);
            Assert.True(head[0].Colour.A > 0);
            Assert.Equal(0, head[^1].Colour.A);
        }
    }

    [Fact]
    public void A_mix_of_two_colours_is_weighted_by_the_first()
    {
        var mixed = LinkedBrand.Mix(Color.FromArgb(0xFF, 200, 100, 0), Color.FromArgb(0xFF, 0, 0, 100), 0.5);
        Assert.Equal(Color.FromArgb(0xFF, 100, 50, 50), mixed);
    }
}
