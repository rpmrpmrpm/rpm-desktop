using RPM.Core.Cloud;
using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// Taking over an identity the account already stores the same audio under, instead of sending a
/// second copy.
///
/// <para>The saving is real and so is the danger: adopting marks a track as being in the cloud without
/// sending a byte, on the strength of a hash index built from a listing that can be ten minutes old.
/// Every test here is about the moment that index is wrong.</para>
/// </summary>
public class CloudAdoptionTests
{
    private const string Mine = "11111111-1111-4111-8111-111111111111";
    private const string Theirs = "22222222-2222-4222-8222-222222222222";

    [Fact]
    public void The_same_recording_already_in_the_account_is_adopted_rather_than_sent_twice()
        => Assert.True(CloudAdoption.MayAdopt(Theirs, Mine, storeVouches: true));

    /// <summary>
    /// The failure this exists for. A listing ten minutes old can name a track the store no longer
    /// holds, and adopting on that basis writes a row saying "backed up" about music that is nowhere,
    /// which nothing afterwards corrects.
    /// </summary>
    [Fact]
    public void An_identity_the_store_will_not_vouch_for_is_never_adopted()
        => Assert.False(CloudAdoption.MayAdopt(Theirs, Mine, storeVouches: false));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void An_index_with_nothing_to_say_is_not_an_identity(string? knownId)
    {
        Assert.False(CloudAdoption.MayAdopt(knownId, Mine, storeVouches: true));
        Assert.False(CloudAdoption.WorthVerifying(knownId, Mine));
    }

    /// <summary>The account holding this audio under the id this very file already carries is not an
    /// adoption: it is this machine's own earlier upload of it, and there is nothing to take over.</summary>
    [Fact]
    public void A_track_does_not_adopt_the_identity_it_already_has()
    {
        Assert.False(CloudAdoption.MayAdopt(Mine, Mine, storeVouches: true));
        Assert.False(CloudAdoption.WorthVerifying(Mine, Mine));
    }

    /// <summary>Asking the store costs a request, so it is only asked where the answer could change
    /// anything.</summary>
    [Fact]
    public void The_store_is_only_asked_about_an_identity_worth_taking()
    {
        Assert.True(CloudAdoption.WorthVerifying(Theirs, Mine));
        Assert.True(CloudAdoption.WorthVerifying(Theirs, currentId: null));
    }

    /// <summary>A file that has never been stamped can adopt: it has no identity of its own to
    /// compare, which is exactly the case of a fresh import of a record another install uploaded.</summary>
    [Fact]
    public void A_file_with_no_identity_yet_can_take_one()
        => Assert.True(CloudAdoption.MayAdopt(Theirs, currentId: null, storeVouches: true));

    /// <summary>
    /// The property that keeps the two halves correct: nothing is ever adopted that the store was not
    /// asked about in that moment, whatever the index said.
    /// </summary>
    [Fact]
    public void Nothing_is_adopted_on_the_index_alone()
    {
        foreach (var knownId in new[] { Theirs, Mine, null, "" })
        foreach (var currentId in new[] { Mine, null })
            Assert.False(CloudAdoption.MayAdopt(knownId, currentId, storeVouches: false));
    }

    private const string Compilation = "33333333-3333-4333-8333-333333333333";

    private static LibraryTrack StepIiOpener(string? id = null, string? album = "Step II", uint track = 1, uint disc = 1)
        => new()
        {
            RelativePath = "Sylvester/Step II/01 - You Make Me Feel (Mighty Real).flac",
            Folder = "Sylvester/Step II",
            FileName = "01 - You Make Me Feel (Mighty Real).flac",
            Extension = ".flac",
            RpmId = id,
            Title = "You Make Me Feel (Mighty Real)",
            Artist = "Sylvester",
            AlbumArtist = "Sylvester",
            Album = album,
            TrackNumber = track,
            DiscNumber = disc,
        };

    private static StoredCopy Stored(string id, string album, string albumArtist, int track, int disc = 1)
        => StoredCopy.Of(new CloudTrack(
            id, "sha", RelativePath: null, OriginalSize: 1, Title: "You Make Me Feel (Mighty Real)",
            Artist: "Sylvester", Album: album, AddedAt: 0,
            Tags: new CloudTrackTags(TrackNumber: track, DiscNumber: disc, AlbumArtist: albumArtist)));

    /// <summary>
    /// The case adoption is for: another install ripped the same CD. Its copy is this track, so its id is
    /// taken and nothing is sent twice.
    /// </summary>
    [Fact]
    public void A_copy_on_the_same_record_is_adopted()
        => Assert.Equal(Theirs, CloudAdoption.CopyOfSameRelease([Stored(Theirs, "Step II", "Sylvester", 1)], StepIiOpener()));

    /// <summary>
    /// The same master on a compilation has the same canonical hash. Taking its id would share its
    /// catalogue row, and the next sync would retag the album's opener as track 23 of the compilation.
    /// </summary>
    [Fact]
    public void The_same_audio_on_a_compilation_is_not_adopted()
        => Assert.Null(CloudAdoption.CopyOfSameRelease(
            [Stored(Compilation, "Soundtracking Pose", "Various Artists", 23)], StepIiOpener()));

    /// <summary>When the account holds the audio on both records, the copy on this track's record is the
    /// one taken, wherever it sits in the listing.</summary>
    [Fact]
    public void Where_the_audio_is_stored_twice_the_copy_on_this_record_is_taken()
        => Assert.Equal(Theirs, CloudAdoption.CopyOfSameRelease(
            [Stored(Compilation, "Soundtracking Pose", "Various Artists", 23), Stored(Theirs, "Step II", "Sylvester", 1)],
            StepIiOpener()));

    /// <summary>Two rips of one record differ in small ways: case, spaces, and the disc decoration that
    /// the album grouping also removes.</summary>
    [Theory]
    [InlineData("step ii", "SYLVESTER")]
    [InlineData(" Step II ", "Sylvester")]
    [InlineData("Step II (Disc 1)", "Sylvester")]
    public void Small_differences_in_the_album_tags_are_still_one_record(string album, string albumArtist)
        => Assert.Equal(Theirs, CloudAdoption.CopyOfSameRelease([Stored(Theirs, album, albumArtist, 1)], StepIiOpener()));

    /// <summary>One album name with the audio at another place is another record (a reissue with a new
    /// running order, or two different albums that share a name).</summary>
    [Fact]
    public void Another_track_number_on_an_album_of_the_same_name_is_not_adopted()
        => Assert.Null(CloudAdoption.CopyOfSameRelease([Stored(Theirs, "Step II", "Sylvester", 7)], StepIiOpener()));

    [Fact]
    public void Another_disc_is_not_adopted()
        => Assert.Null(CloudAdoption.CopyOfSameRelease([Stored(Theirs, "Step II", "Sylvester", 1, disc: 2)], StepIiOpener()));

    /// <summary>A number that one side does not know is not a difference: catalogue rows written before
    /// the tags were stored carry zero.</summary>
    [Fact]
    public void A_track_number_one_side_does_not_know_is_not_a_difference()
    {
        Assert.Equal(Theirs, CloudAdoption.CopyOfSameRelease([Stored(Theirs, "Step II", "Sylvester", 0, disc: 0)], StepIiOpener()));
        Assert.Equal(Theirs, CloudAdoption.CopyOfSameRelease([Stored(Theirs, "Step II", "Sylvester", 1)], StepIiOpener(track: 0, disc: 0)));
    }

    /// <summary>With no album name nothing shows that two files are on one record, so the track is sent
    /// as itself.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_track_with_no_album_never_adopts(string? album)
        => Assert.Null(CloudAdoption.CopyOfSameRelease([Stored(Theirs, "", "Sylvester", 1)], StepIiOpener(album: album)));

    /// <summary>The track's own id among the copies is this machine's earlier upload. It is returned, so
    /// that there is nothing to take over, even when a copy on the same record comes first.</summary>
    [Fact]
    public void A_track_already_stored_under_its_own_id_keeps_it()
        => Assert.Equal(Mine, CloudAdoption.CopyOfSameRelease(
            [Stored(Theirs, "Step II", "Sylvester", 1), Stored(Mine, "Soundtracking Pose", "Various Artists", 23)],
            StepIiOpener(id: Mine)));

    /// <summary>The rule on its own, as the cloud mirror asks it of two rows with the same audio. A side
    /// with no album is never the same release, not even as another side with no album.</summary>
    [Fact]
    public void SameRelease_needs_one_album_and_numbers_that_agree()
    {
        var stepIi = CloudAdoption.ReleaseOf("Sylvester", "Sylvester", "Step II");
        var pose = CloudAdoption.ReleaseOf("Various Artists", null, "Soundtracking Pose");

        Assert.True(CloudAdoption.SameRelease(stepIi, 1, 1, stepIi, 1, 1));
        Assert.True(CloudAdoption.SameRelease(stepIi, 0, 0, stepIi, 1, 2));
        Assert.False(CloudAdoption.SameRelease(stepIi, 1, 1, stepIi, 7, 1));
        Assert.False(CloudAdoption.SameRelease(stepIi, 1, 1, stepIi, 1, 2));
        Assert.False(CloudAdoption.SameRelease(stepIi, 1, 1, pose, 1, 1));
        Assert.False(CloudAdoption.SameRelease(stepIi, 1, 1, null, 1, 1));
        Assert.False(CloudAdoption.SameRelease(null, 1, 1, null, 1, 1));
    }

    [Fact]
    public void An_account_that_holds_none_of_the_audio_offers_nothing()
    {
        Assert.Null(CloudAdoption.CopyOfSameRelease(null, StepIiOpener()));
        Assert.Null(CloudAdoption.CopyOfSameRelease([], StepIiOpener()));
    }
}
