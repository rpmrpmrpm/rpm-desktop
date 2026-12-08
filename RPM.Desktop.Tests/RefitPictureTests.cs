using RPM.Core.Art;
using RPM.Desktop.Presentation.NowPlaying;

namespace RPM.Desktop.Tests;

/// <summary>
/// What a window dragged wider or narrower does to the header's picture: nothing, except how much of it is
/// on show. The promise this file holds is that a re-fit moves no drawn pixel. That is what lets the swap
/// happen without a dissolve (see ArtDisplay.Trims).
/// </summary>
public class RefitPictureTests
{
    // A 1600-wide window with the record taking 150 off the right, and the picture stopping 70 short of
    // the slot's edge. 900 is narrow enough that the room actually binds on the picture below; 1300 is
    // not, which is its own case (Nothing_is_trimmed_off_a_header_the_picture_still_fits).
    private const double Wide = 1600, Narrow = 900, Roomy = 1300, Inset = 150, Band = 224, Breath = 70;

    private static double Slot(double window) => window - Inset;

    /// <summary>A landscape photograph of a person, off to the right of the frame.</summary>
    private static CropFrame Frame()
        => new(new CropRect(0, 0, 1920, 1080),
               new CropRect(600, 200, 700, 700),
               new CropRect(900, 250, 400, 260),
               354);

    private static ArtDisplay.PicturePlacement Placed(double window)
        => ArtDisplay.PlacePicture(Frame(), 1080, Slot(window), Band, Breath);

    private static ArtDisplay.PicturePlacement Refit(ArtDisplay.PicturePlacement was, double window)
        => ArtDisplay.RefitPicture(was, Frame(), Slot(window), Band, Breath);

    /// <summary>How far left of the WINDOW's right edge one column of the photograph is drawn. The tile is
    /// stood with its own right edge against the window's, less the record's reach (ArtDisplay.RightEdge),
    /// so this is the whole of where a pixel lands on screen.</summary>
    private static double FromTheRight(ArtDisplay.PicturePlacement place, double window, double sourceX)
        => (Slot(window) - (place.DestX + ((sourceX - place.SrcX) * place.Scale))) + Inset;

    [Fact]
    public void A_narrower_header_shows_less_of_the_same_picture()
    {
        var was = Placed(Wide);
        var now = Refit(was, Narrow);

        // The zoom, the rows on show and the edge against the record: all held.
        Assert.Equal(was.Scale, now.Scale, 6);
        Assert.Equal(was.SrcY, now.SrcY, 6);
        Assert.Equal(was.SrcH, now.SrcH, 6);
        Assert.Equal(was.DestH, now.DestH, 3);
        Assert.Equal(was.SrcX + was.SrcW, now.SrcX + now.SrcW, 3);

        // The width is the only thing that gave way.
        Assert.True(now.DestW < was.DestW, "a narrower header drew as much picture as a wide one");
        Assert.Equal(Slot(Narrow) - Breath, now.DestX + now.DestW, 3);
    }

    [Fact]
    public void Nothing_that_is_still_on_screen_has_moved()
    {
        // The point of the whole exercise. Take three columns of the photograph inside the narrowed
        // picture, and ask where each one is drawn. Measure from the window's right edge, which is the
        // edge the record, the picture and the layers are all stood against. The positions are identical,
        // so the swap has nothing to dissolve.
        var was = Placed(Wide);
        var now = Refit(was, Narrow);

        foreach (var column in new[] { now.SrcX, now.SrcX + (now.SrcW / 2), now.SrcX + now.SrcW })
            Assert.Equal(FromTheRight(was, Wide, column), FromTheRight(now, Narrow, column), 3);
    }

    [Fact]
    public void Nothing_is_trimmed_off_a_header_the_picture_still_fits()
    {
        // A window narrowed by less than the air the picture already had beside it. The placement gave
        // width up to centre the face, so there is room to lose before any of the photograph goes, and
        // what shrinks is the wash beside it.
        var was = Placed(Wide);
        var now = Refit(was, Roomy);

        Assert.True(was.DestW < Slot(Roomy) - Breath, "the fixture's picture already fills the roomy header");
        Assert.Equal(was.SrcX, now.SrcX, 3);
        Assert.Equal(was.SrcW, now.SrcW, 3);
        Assert.Equal(was.DestW, now.DestW, 3);
    }

    [Fact]
    public void A_header_wider_than_the_framing_room_shows_the_same_picture()
    {
        // The framing is chosen for ArtDisplay.FramingRoom at every width. So a window made wider than
        // that shows exactly the picture the framing room shows, and the wash carries the rest. Nothing
        // grows, and nothing is re-cut.
        var atFramingRoom = Placed(ArtDisplay.FramingRoom + Inset);
        var wide = Placed(2600);
        var huge = Placed(4000);

        foreach (var now in new[] { wide, huge })
        {
            Assert.Equal(atFramingRoom.Scale, now.Scale, 6);
            Assert.Equal(atFramingRoom.SrcX, now.SrcX, 3);
            Assert.Equal(atFramingRoom.SrcY, now.SrcY, 3);
            Assert.Equal(atFramingRoom.SrcW, now.SrcW, 3);
            Assert.Equal(atFramingRoom.SrcH, now.SrcH, 3);
            Assert.Equal(atFramingRoom.DestW, now.DestW, 3);
        }

        // A re-fit from a narrow window into a wide one lets the picture out only as far as the
        // framing room would show it.
        var letOut = Refit(Placed(Narrow), 2600);
        Assert.Equal(atFramingRoom.DestW, letOut.DestW, 3);
        Assert.Equal(Slot(2600) - Breath, letOut.DestX + letOut.DestW, 3);
    }

    [Fact]
    public void A_refit_is_recognised_as_one_and_a_re_framing_is_not()
    {
        var was = Placed(Wide);

        Assert.True(ArtDisplay.Trims(was, Refit(was, Narrow)));

        // A band that moved is a picture framed again: a different zoom on different rows. That one must be
        // dissolved.
        Assert.False(ArtDisplay.Trims(was, ArtDisplay.PlacePicture(Frame(), 1080, Slot(Wide), Band * 1.5, Breath)));
    }

    /// <summary>
    /// The zoom does not depend on the window. The floor under how much of the header the picture covers
    /// is a share of ArtDisplay.FramingRoom, not of the header on screen, so a maximised window frames a
    /// photograph exactly as a restored one does.
    /// </summary>
    /// <remarks>
    /// The fault this guards against: a picture framed in a 1,117-point header at zoom 0.291 was framed
    /// again at 0.454 when the window was made wider, so the subject grew by half on a resize.
    /// </remarks>
    [Fact]
    public void A_maximised_header_frames_the_photograph_as_the_framing_room_does()
    {
        var frame = Frame();
        var restored = ArtDisplay.PlacePicture(frame, 1080, ArtDisplay.FramingRoom, Band, breath: 0);
        var maximised = ArtDisplay.PlacePicture(frame, 1080, 2398, Band, breath: 0);
        var narrow = ArtDisplay.PlacePicture(frame, 1080, 700, Band, breath: 0);

        Assert.Equal(restored.Scale, maximised.Scale, 6);
        Assert.Equal(restored.SrcY, maximised.SrcY, 3);
        Assert.Equal(restored.DestW, maximised.DestW, 3);

        // A header narrower than the framing room keeps the zoom and the rows, and gives up the far end.
        Assert.Equal(restored.Scale, narrow.Scale, 6);
        Assert.Equal(restored.SrcY, narrow.SrcY, 3);
        Assert.True(narrow.DestW <= 700, $"the picture was drawn {narrow.DestW} wide in a 700 header");
    }

    [Fact]
    public void A_picture_that_cannot_be_measured_is_left_alone()
    {
        // Nothing to hold: a placement with no scale or no window is not re-fitted into anything, it is
        // handed back as it came. The caller's own answer (PlacePicture) is what fills that header.
        var empty = new ArtDisplay.PicturePlacement(0, 0, 0, 0, 0, 0, 0, 0, 0);

        Assert.Equal(empty, ArtDisplay.RefitPicture(empty, Frame(), Slot(Narrow), Band, Breath));
    }
}
