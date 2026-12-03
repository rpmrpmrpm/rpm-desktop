using RPM.Desktop.Presentation.Common;

namespace RPM.Desktop.Tests;

/// <summary>A picture chosen from a partial artwork answer is chosen again when the whole answer is kept.</summary>
public class ProvisionalPortraitsTests
{
    [Fact]
    public void An_artist_chosen_from_a_part_is_told_once_when_the_whole_answer_is_kept()
    {
        var told = new List<string>();
        var portraits = new ProvisionalPortraits((_, _) => false);
        portraits.Rechosen += told.Add;

        portraits.Mark("Talk Talk", "Spirit of Eden");
        portraits.Arrived("TALK TALK");
        portraits.Arrived("Talk Talk");

        // Names are matched without case; the screens compare them the same way.
        Assert.Equal("Talk Talk", Assert.Single(told), ignoreCase: true);
    }

    [Fact]
    public void An_artist_never_chosen_from_a_part_is_not_told()
    {
        var told = new List<string>();
        var portraits = new ProvisionalPortraits((_, _) => false);
        portraits.Rechosen += told.Add;

        portraits.Arrived("Talk Talk");

        Assert.Empty(told);
    }

    /// <summary>The choice can take longer than the re-ask. The whole answer is then kept before the mark.</summary>
    [Fact]
    public void A_mark_made_after_the_whole_answer_was_kept_tells_at_once()
    {
        var told = new List<string>();
        var portraits = new ProvisionalPortraits((artist, album) => artist == "Talk Talk" && album == "Spirit of Eden");
        portraits.Rechosen += told.Add;

        portraits.Mark("Talk Talk", "Spirit of Eden");
        portraits.Arrived("Talk Talk");

        Assert.Equal(["Talk Talk"], told);
    }
}
