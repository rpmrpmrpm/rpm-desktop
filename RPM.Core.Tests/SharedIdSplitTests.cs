using RPM.Core.Cloud;
using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// Rows of this library's own that share one rpm id. The id is one cloud listing, so a sync sends
/// whichever row changed last to it. Each row other than the one the listing describes is marked to be
/// listed as a copy of the same audio under a new id, and takes that id once the copy is made.
/// </summary>
public class SharedIdSplitTests : IDisposable
{
    private const string Hash = "enya-sha";
    private const string SharedId = "6f896f6a-944c-40bd-9018-6532513fcc99";
    private const string AlbumPath = "Enya/And Winter Came/11 - My! My! Time Flies!.m4a";
    private const string BestOfPath = "Enya/The Very Best of Enya (Deluxe Edition)/19 - My! My! Time Flies!.m4a";

    private readonly string _root;
    private readonly LibraryDatabase _db;

    public SharedIdSplitTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"idsplit-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _db = new LibraryDatabase(MirrorLocation.InFolder(_root));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    // ── reading a path ──

    [Fact]
    public void DetailsFromPath_reads_artist_album_number_and_title()
    {
        Assert.Equal(
            new PathDetails("Enya", "And Winter Came", 11, "My! My! Time Flies!"),
            SharedIdSplit.DetailsFromPath(AlbumPath));
        Assert.Equal(
            new PathDetails("Eagles", "Legacy", 586, "Heartache Tonight (2013 Remaster)"),
            SharedIdSplit.DetailsFromPath("Eagles/Legacy/586 - Heartache Tonight (2013 Remaster).m4a"));
        Assert.Equal(
            new PathDetails("Toots & The Maytals", "In The Dark", 11, "54-46 Was My Number"),
            SharedIdSplit.DetailsFromPath("Toots & The Maytals/In The Dark/11 - 54-46 Was My Number.m4a"));
    }

    [Theory]
    [InlineData("Enya/And Winter Came/My! My! Time Flies!.m4a")]           // no number
    [InlineData("Enya/And Winter Came/1-11 - My! My! Time Flies!.m4a")]    // disc and track
    [InlineData("Enya/Box/CD 1/11 - My! My! Time Flies!.m4a")]             // three folders deep
    [InlineData("And Winter Came/11 - My! My! Time Flies!.m4a")]           // no artist folder
    [InlineData("Enya/And Winter Came/11 - .m4a")]                         // no title
    public void DetailsFromPath_is_null_for_a_path_that_does_not_fit(string path)
        => Assert.Null(SharedIdSplit.DetailsFromPath(path));

    // ── choosing the row that keeps the id ──

    private static LibraryTrack Row(long id, string path)
    {
        var slash = path.LastIndexOf('/');
        return new LibraryTrack
        {
            Id = id, RelativePath = path, Folder = path[..slash], FileName = path[(slash + 1)..], Extension = ".m4a",
        };
    }

    private static CloudTrack Listing(string path, string album, int track) => new(
        RpmId: SharedId, Sha256: Hash, RelativePath: path, OriginalSize: 1, Title: "My! My! Time Flies!",
        Artist: "Enya", Album: album, AddedAt: 0,
        Tags: new CloudTrackTags(TrackNumber: track, AlbumArtist: "Enya"));

    [Fact]
    public void Keeper_is_the_row_whose_folder_and_number_agree_with_the_listing()
    {
        // The listing has the compilation's tags, but its path is the album's: the last row that sent it.
        var listing = Listing(AlbumPath, "The Very Best of Enya: Deluxe Edition", 19);

        Assert.Equal(2, SharedIdSplit.Keeper(
            [Row(1, AlbumPath), Row(2, "Enya/The Very Best of Enya Deluxe Edition/19 - My! My! Time Flies!.m4a")],
            listing));
    }

    [Fact]
    public void Keeper_is_the_row_at_the_listing_path_when_no_folder_agrees()
        => Assert.Equal(2, SharedIdSplit.Keeper(
            [Row(1, BestOfPath), Row(2, AlbumPath)],
            Listing(AlbumPath, "Something Else", 19)));

    [Fact]
    public void Keeper_is_the_lowest_row_id_when_nothing_else_decides()
        => Assert.Equal(3, SharedIdSplit.Keeper(
            [Row(7, BestOfPath), Row(3, AlbumPath)],
            Listing("Elsewhere/Other/01 - X.m4a", "Something Else", 19)));

    // ── the split in the database ──

    /// <summary>A cloud-only row of this library's own, synced under <paramref name="rpmId"/>, with the
    /// compilation's tags: what the shared listing wrote into every row of the group.</summary>
    private LibraryTrack Own(string path, string rpmId = SharedId)
    {
        var slash = path.LastIndexOf('/');
        _db.Upsert(new LibraryTrack
        {
            RelativePath = path,
            Folder = path[..slash],
            FileName = path[(slash + 1)..],
            Extension = ".m4a",
            SizeBytes = 1000,
            ModifiedUtcTicks = 1,
            Title = "My! My! Time Flies!",
            Artist = "Enya",
            AlbumArtist = "Enya",
            Album = "The Very Best of Enya (Deluxe Edition)",
            Genre = "New Age",
            TrackNumber = 19,
            DiscNumber = 2,
            DiscCount = 2,
            Year = 2009,
            RpmId = rpmId,
        });
        var row = _db.FindByRelativePath(path)!;
        _db.SetCloudState(row.Id, CloudState.Uploading);
        Assert.True(_db.MarkSynced(row.Id, Hash, 1000, 1));
        Assert.True(_db.MarkOffloaded(row.Id));
        return _db.FindByRelativePath(path)!;
    }

    private static CloudTrack TheListing() => new(
        RpmId: SharedId, Sha256: Hash, RelativePath: AlbumPath, OriginalSize: 1000, Title: "My! My! Time Flies!",
        Artist: "Enya", Album: "The Very Best of Enya (Deluxe Edition)", AddedAt: 1000,
        Tags: new CloudTrackTags(TrackNumber: 19, DiscNumber: 2, AlbumArtist: "Enya"));

    /// <summary>The one row that is marked, after the first pass.</summary>
    private CopyDue SplitOnce()
    {
        _db.MirrorCloudLibrary([TheListing()]);
        return Assert.Single(_db.QueryDueForCopy());
    }

    [Fact]
    public void Each_other_cloud_only_row_of_a_shared_id_is_marked_for_a_copy_and_keeps_playing_until_it_is_made()
    {
        Own(AlbumPath);
        Own(BestOfPath);
        var playlist = _db.CreatePlaylist(null, "Mix");
        _db.AddSongsToPlaylist(playlist, [((string?)SharedId, AlbumPath), (SharedId, BestOfPath)], AlreadyInPlaylist.AddAnother);

        var result = _db.MirrorCloudLibrary([TheListing()]);

        Assert.Equal(1, result.Split);
        var split = _db.FindByRelativePath(AlbumPath)!;
        var due = Assert.Single(_db.QueryDueForCopy());
        Assert.Equal((split.Id, SharedId), (due.TrackId, due.From));
        Assert.True(Guid.TryParseExact(due.To, "D", out _));
        Assert.NotEqual(SharedId, due.To);
        Assert.Equal(new CopyListing(AlbumPath, "My! My! Time Flies!", "Enya", "And Winter Came", "Enya", 11), due.Listing);

        // Nothing else changes yet: the shared id is the one the store lists, so it is the one that plays.
        Assert.All(_db.Query(), t => Assert.Equal(SharedId, t.RpmId));
        Assert.Equal("The Very Best of Enya (Deluxe Edition)", split.Album);
        Assert.Equal(2009u, split.Year);
        Assert.All(_db.GetPlaylistItems(playlist), i => Assert.Equal(SharedId, i.RpmId));
    }

    [Fact]
    public void Completing_the_copy_gives_the_row_its_new_id_and_the_details_it_was_filed_with()
    {
        Own(AlbumPath);
        Own(BestOfPath);
        Assert.True(_db.SetTrackFavorite(AlbumPath, true, 5));
        var playlist = _db.CreatePlaylist(null, "Mix");
        _db.AddSongsToPlaylist(playlist, [((string?)SharedId, AlbumPath), (SharedId, BestOfPath)], AlreadyInPlaylist.AddAnother);
        var due = SplitOnce();

        Assert.True(_db.CompleteCopy(due));

        var keeper = _db.FindByRelativePath(BestOfPath)!;
        Assert.Equal(SharedId, keeper.RpmId);
        Assert.Equal(2u, keeper.DiscNumber);

        var split = _db.FindByRelativePath(AlbumPath)!;
        Assert.Equal(due.To, split.RpmId);
        Assert.Equal("Enya", split.AlbumArtist);
        Assert.Equal("And Winter Came", split.Album);
        Assert.Equal(11u, split.TrackNumber);
        Assert.Equal("My! My! Time Flies!", split.Title);
        Assert.Equal(0u, split.Year);
        Assert.Equal(0u, split.DiscNumber);
        Assert.Equal(0u, split.DiscCount);
        Assert.Equal("New Age", split.Genre);
        Assert.Equal("Enya", split.Artist);
        Assert.False(split.IsFavorite);                                    // the favourite was the listing's
        Assert.True(split.MetadataEditedUtcTicks > split.CloudSyncedUtcTicks); // so the push sends its tags
        Assert.Equal(CloudState.CloudOnly, split.CloudState);
        Assert.Empty(_db.QueryDueForCopy());

        // Each playlist entry stays with the row at its path.
        var items = _db.GetPlaylistItems(playlist);
        Assert.Equal(due.To, items.Single(i => i.RelPath == AlbumPath).RpmId);
        Assert.Equal(SharedId, items.Single(i => i.RelPath == BestOfPath).RpmId);
    }

    [Fact]
    public void A_group_with_a_file_here_is_left_and_counted()
    {
        Own(AlbumPath);
        var withFile = Own(BestOfPath);
        _db.SetCloudState(withFile.Id, CloudState.Synced);   // the file came back

        var result = _db.MirrorCloudLibrary([TheListing()]);

        Assert.Equal(0, result.Split);
        Assert.Equal(1, result.SharedLeft);
        Assert.All(_db.Query(), t => Assert.Equal(SharedId, t.RpmId));
        Assert.Empty(_db.QueryDueForCopy());
    }

    [Fact]
    public void A_group_whose_id_the_catalogue_does_not_list_is_left_and_counted()
    {
        Own(AlbumPath);
        Own(BestOfPath);

        var result = _db.MirrorCloudLibrary([]);

        Assert.Equal(0, result.Split);
        Assert.Equal(1, result.SharedLeft);
    }

    [Fact]
    public void A_path_that_does_not_fit_keeps_its_tags_and_still_gets_its_own_id()
    {
        const string Odd = "Enya/And Winter Came/My! My! Time Flies!.m4a";
        Own(Odd);
        Own(BestOfPath);

        var result = _db.MirrorCloudLibrary([TheListing()]);

        Assert.Equal(1, result.Split);
        Assert.Equal(1, result.PathsUnread);
        var due = Assert.Single(_db.QueryDueForCopy());
        Assert.Equal(
            new CopyListing(Odd, "My! My! Time Flies!", "Enya", "The Very Best of Enya (Deluxe Edition)", "Enya", 19),
            due.Listing);

        Assert.True(_db.CompleteCopy(due));
        var split = _db.FindByRelativePath(Odd)!;
        Assert.Equal(due.To, split.RpmId);
        Assert.Equal("The Very Best of Enya (Deluxe Edition)", split.Album);
        Assert.Equal(19u, split.TrackNumber);
        Assert.Equal(0u, split.Year);
    }

    [Fact]
    public void A_second_pass_before_the_copy_marks_nothing_again()
    {
        Own(AlbumPath);
        Own(BestOfPath);
        var marked = SplitOnce();

        var result = _db.MirrorCloudLibrary([TheListing()]);

        Assert.Equal(0, result.Split);
        Assert.Equal(0, result.SharedLeft);
        Assert.Equal(marked, Assert.Single(_db.QueryDueForCopy()));
    }

    /// <summary>Before the copy is made, the listing can come to describe the marked row (a push from it,
    /// say). The keeper is chosen from the rows without a mark, so the row that keeps the id is never
    /// marked as well.</summary>
    [Fact]
    public void A_marked_row_is_never_the_keeper()
    {
        Own(AlbumPath);
        Own(BestOfPath);
        var marked = SplitOnce();
        var nowDescribesTheMarkedRow = TheListing() with
        {
            Album = "And Winter Came",
            Tags = new CloudTrackTags(TrackNumber: 11, AlbumArtist: "Enya"),
        };

        var result = _db.MirrorCloudLibrary([nowDescribesTheMarkedRow]);

        Assert.Equal(0, result.Split);
        Assert.Equal(marked, Assert.Single(_db.QueryDueForCopy()));
    }

    [Fact]
    public void Three_rows_of_one_id_become_three_tracks()
    {
        Own(AlbumPath);
        Own(BestOfPath);
        Own("Enya/Paint the Sky with Stars/12 - My! My! Time Flies!.m4a");

        var result = _db.MirrorCloudLibrary([TheListing()]);

        Assert.Equal(2, result.Split);
        var due = _db.QueryDueForCopy();
        Assert.Equal(2, due.Select(d => d.To).Distinct().Count());
        Assert.All(due, d => Assert.True(_db.CompleteCopy(d)));
        Assert.Equal(3, _db.Query().Select(t => t.RpmId).Distinct().Count());
    }

    // ── a mark that no longer applies ──

    /// <summary>A marked row that was downloaded has the shared id in its file now. Only the upload can
    /// change it, so the mark is not asked about, and the next pass takes it away.</summary>
    [Fact]
    public void A_mark_on_a_row_that_was_downloaded_is_not_due_and_the_next_pass_clears_it()
    {
        Own(AlbumPath);
        Own(BestOfPath);
        var due = SplitOnce();
        _db.SetCloudState(due.TrackId, CloudState.Synced);

        Assert.Empty(_db.QueryDueForCopy());
        Assert.False(_db.CompleteCopy(due));
        Assert.Equal(SharedId, _db.FindById(due.TrackId)!.RpmId);

        _db.SetCloudState(due.TrackId, CloudState.CloudOnly);   // offloaded again, with no new split
        _db.MirrorCloudLibrary([TheListing()]);
        var again = Assert.Single(_db.QueryDueForCopy());
        Assert.Equal(due.TrackId, again.TrackId);
    }

    /// <summary>A marked row given another id (a file with a stamped id at its path, say) no longer
    /// shares the id it was marked for. A copy of that id under the new one would be refused for ever.</summary>
    [Fact]
    public void A_mark_on_a_row_whose_id_changed_is_not_due()
    {
        Own(AlbumPath);
        Own(BestOfPath);
        var due = SplitOnce();
        _db.SetRpmId(due.TrackId, "5d1e7c2a-3b4f-4a6e-9c8d-7e6f5a4b3c2d");

        Assert.Empty(_db.QueryDueForCopy());
        Assert.False(_db.CompleteCopy(due));
    }

    [Fact]
    public void Clearing_a_mark_leaves_the_row_with_the_id_it_has()
    {
        Own(AlbumPath);
        Own(BestOfPath);
        var due = SplitOnce();

        _db.ClearCopyMark(due);

        Assert.Empty(_db.QueryDueForCopy());
        Assert.Equal(SharedId, _db.FindById(due.TrackId)!.RpmId);
    }

    // ── the listing a copy is filed with ──

    /// <summary>A folder or file name cannot hold "/" or "?". The tag that is the same name with those
    /// characters is the better spelling, and it is kept.</summary>
    [Fact]
    public void ListingFor_keeps_a_tag_that_is_the_name_in_the_path_with_the_characters_a_folder_refuses()
    {
        var row = Row(1, "ACDC/Back in Black/03 - What Do You Do for Money Honey.m4a") with
        {
            Title = "What Do You Do for Money Honey?",
            Artist = "AC/DC",
            AlbumArtist = "AC/DC",
            Album = "Who Made Who",
        };

        Assert.Equal(
            new CopyListing(row.RelativePath, "What Do You Do for Money Honey?", "AC/DC", "Back in Black", "AC/DC", 3),
            SharedIdSplit.ListingFor(row));
    }
}
