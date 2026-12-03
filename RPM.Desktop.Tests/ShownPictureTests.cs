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
    [Fact]
    public void A_picture_for_a_place_that_shows_nothing_is_put_at_once()
    {
        Assert.Equal(PictureArrival.Put, ShownPicture.Arriving(showing: false, shown: null, arriving: [1]));

        // A row that scrolled away gave back its decoded picture and keeps the bytes. Coming back, it shows
        // nothing, so the same bytes are put again.
        Assert.Equal(PictureArrival.Put, ShownPicture.Arriving(showing: false, shown: [1], arriving: [1]));
    }

    [Fact]
    public void A_different_picture_over_one_on_screen_cross_fades()
    {
        Assert.Equal(PictureArrival.Cross, ShownPicture.Arriving(showing: true, shown: [1], arriving: [2]));

        // A colour with no picture that gets a photograph, and the other way round.
        Assert.Equal(PictureArrival.Cross, ShownPicture.Arriving(showing: true, shown: null, arriving: [2]));
        Assert.Equal(PictureArrival.Cross, ShownPicture.Arriving(showing: true, shown: [1], arriving: null));
    }

    [Fact]
    public void The_same_picture_over_itself_changes_nothing()
    {
        Assert.Equal(PictureArrival.Skip, ShownPicture.Arriving(showing: true, shown: [1, 2], arriving: [1, 2]));
        Assert.Equal(PictureArrival.Skip, ShownPicture.Arriving(showing: true, shown: null, arriving: null));
    }

    [Fact]
    public void A_place_that_shows_a_colour_records_no_bytes()
    {
        var shown = new ShownPicture();
        shown.Shows([1]);
        shown.Shows(null);

        Assert.Null(shown.Bytes);
    }
}
