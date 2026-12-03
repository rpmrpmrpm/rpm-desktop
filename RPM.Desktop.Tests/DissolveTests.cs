using RPM.Desktop.Presentation.Common;

namespace RPM.Desktop.Tests;

/// <summary>A fade of an opacity that a template binds to, for a layer in a recycled item. These parts run
/// without a render tick.</summary>
public class DissolveTests
{
    [Fact]
    public void Setting_a_bound_opacity_writes_it_through()
    {
        var opacity = 0.0;
        var fade = new Dissolve(() => opacity, value => opacity = value, "test");

        fade.Set(1);

        Assert.Equal(1, opacity);
    }

    [Fact]
    public void A_fade_to_where_the_opacity_already_is_lands_at_once()
    {
        // The completion empties the leaving layer. If it were skipped, the layer would stay for good.
        var opacity = 0.0;
        var landed = false;
        var fade = new Dissolve(() => opacity, value => opacity = value, "test");

        fade.To(0, TimeSpan.FromMilliseconds(420), () => landed = true);

        Assert.True(landed);
        Assert.Equal(0, opacity);
    }
}
