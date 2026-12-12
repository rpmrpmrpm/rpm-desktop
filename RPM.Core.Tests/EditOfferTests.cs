using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// Whether the menus offer the editors for some tracks: Edit track, Edit album, the edit of several
/// tracks, Recognise, Name tracks and Split, and the track step of a release lookup.
/// </summary>
public class EditOfferTests
{
    [Fact]
    public void Tracks_of_the_persons_own_library_can_be_edited()
    {
        Assert.True(EditOffer.For(borrowed: false, linked: [false]));
        Assert.True(EditOffer.For(borrowed: false, linked: [false, false]));
    }

    /// <summary>The files of a borrowed record are on another computer.</summary>
    [Fact]
    public void A_borrowed_record_cannot_be_edited()
    {
        Assert.False(EditOffer.For(borrowed: true, linked: [false]));
    }

    /// <summary>
    /// rpm only reads linked storage, and the tags of its tracks are not edited in rpm. One linked track
    /// is enough to take the editors away, so an edit never changes only part of a record.
    /// </summary>
    [Fact]
    public void Tracks_in_linked_storage_cannot_be_edited()
    {
        Assert.False(EditOffer.For(borrowed: false, linked: [true]));
        Assert.False(EditOffer.For(borrowed: false, linked: [false, true]));
    }
}
