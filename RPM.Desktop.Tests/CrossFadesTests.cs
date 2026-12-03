using RPM.Desktop.Presentation.Common;

namespace RPM.Desktop.Tests;

/// <summary>A place on screen fades from one picture to the next, one fade at a time. A change asked for while
/// a fade runs waits for it, so the fade is never cut off in the middle.</summary>
public class CrossFadesTests
{
    [Fact]
    public void A_change_with_no_fade_running_starts_at_once()
    {
        var fades = new CrossFades<string>();

        Assert.True(fades.Start("b"));
    }

    [Fact]
    public void A_change_during_a_fade_waits_and_starts_when_it_lands()
    {
        var fades = new CrossFades<string>();
        Assert.True(fades.Start("b"));

        Assert.False(fades.Start("c"));

        Assert.True(fades.Landed(out var next));
        Assert.Equal("c", next);

        // The waiting change is running now: its own landing ends the run.
        Assert.False(fades.Landed(out _));
        Assert.True(fades.Start("d"));
    }

    [Fact]
    public void Only_the_newest_waiting_change_is_kept()
    {
        var fades = new CrossFades<string>();
        fades.Start("b");
        fades.Start("c");
        fades.Start("d");

        Assert.True(fades.Landed(out var next));
        Assert.Equal("d", next);
    }

    [Fact]
    public void Clearing_drops_the_waiting_change_and_the_running_fade()
    {
        var fades = new CrossFades<string>();
        fades.Start("b");
        fades.Start("c");

        fades.Clear();

        Assert.False(fades.Landed(out _));
        Assert.True(fades.Start("d"));
    }
}
