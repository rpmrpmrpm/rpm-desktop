using RPM.Desktop.Presentation.Common;

namespace RPM.Desktop.Tests;

/// <summary>A picture on screen is asked for again when the whole answer comes. Only the newest ask may paint,
/// and only a different picture is painted.</summary>
public class ShownPictureTests
{
    [Fact]
    public void An_older_ask_that_answers_after_a_newer_one_paints_nothing()
    {
        var shown = new ShownPicture();
        var first = shown.Ask();
        var second = shown.Ask();

        Assert.True(shown.Differs(second, [2]));
        shown.Shows([2]);

        // The first ask held the partial answer and came back last.
        Assert.False(shown.Differs(first, [1]));
        Assert.False(shown.IsLatest(first));
    }

    [Fact]
    public void The_same_picture_is_not_painted_again()
    {
        var shown = new ShownPicture();
        var bytes = new byte[] { 1, 2, 3 };
        shown.Shows(bytes);

        Assert.False(shown.Differs(shown.Ask(), bytes));
        Assert.False(shown.Differs(shown.Ask(), [1, 2, 3]));
        Assert.True(shown.Differs(shown.Ask(), [1, 2, 4]));
    }

    [Fact]
    public void A_first_picture_is_always_painted()
    {
        var shown = new ShownPicture();
        Assert.Null(shown.Bytes);
        Assert.True(shown.Differs(shown.Ask(), [7]));
    }
}
