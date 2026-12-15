using RPM.Core.Cloud;
using RPM.Core.Cloud.Linked;
using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// Rows whose files are in the person's Dropbox or OneDrive, as the mirror pass adopts them: their
/// provider and state, the rows whose file has gone (kept, but not shown), and the "twin" rule, which
/// keeps a linked copy of a file this computer holds off the shelf and keeps the local file from being
/// uploaded as well.
/// </summary>
public class LinkedMirrorTests : IDisposable
{
    private readonly string _root;
    private readonly LibraryDatabase _db;

    public LinkedMirrorTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"linked-mirror-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _db = new LibraryDatabase(MirrorLocation.InFolder(_root));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private static CloudTrack Linked(
        string rpmId,
        string relativePath,
        string state = "available",
        string provider = "dropbox",
        string title = "Song",
        string artist = "Band",
        string album = "Record",
        int trackNumber = 1)
        => new(
            RpmId: rpmId,
            Sha256: "",
            RelativePath: relativePath,
            OriginalSize: 5_000_000,
            Title: title,
            Artist: artist,
            Album: album,
            AddedAt: 1000,
            Tags: new CloudTrackTags(DurationSeconds: 200, TrackNumber: trackNumber, AlbumArtist: artist),
            Source: "linked",
            Provider: provider,
            State: state);

    private static CloudTrack Blob(string rpmId, string relativePath)
        => new(
            RpmId: rpmId,
            Sha256: rpmId + "-sha",
            RelativePath: relativePath,
            OriginalSize: 5_000_000,
            Title: "Song",
            Artist: "Band",
            Album: "Record",
            AddedAt: 1000,
            Tags: new CloudTrackTags(DurationSeconds: 200, TrackNumber: 1, AlbumArtist: "Band"));

    private LibraryTrack AddLocal(string relativePath, string? rpmId = null)
    {
        var cut = relativePath.LastIndexOf('/');
        _db.Upsert(new LibraryTrack
        {
            RelativePath = relativePath,
            Folder = cut < 0 ? "" : relativePath[..cut],
            FileName = cut < 0 ? relativePath : relativePath[(cut + 1)..],
            Extension = Path.GetExtension(relativePath).ToLowerInvariant(),
            SizeBytes = 10,
            ModifiedUtcTicks = 5,
            DurationSeconds = 200,
            RpmId = rpmId,
        });
        return Row(relativePath);
    }

    private LibraryTrack Row(string relativePath)
        => _db.QueryUnderFolder(relativePath[..relativePath.LastIndexOf('/')])
            .Single(t => string.Equals(t.RelativePath, relativePath, StringComparison.OrdinalIgnoreCase));

    private IReadOnlyList<string> Shown()
        => [.. _db.Query().Select(t => t.RelativePath).OrderBy(p => p, StringComparer.Ordinal)];

    // ── adopting a linked row ──

    [Fact]
    public void A_linked_row_is_adopted_cloud_only_with_its_provider_and_state()
    {
        _db.MirrorCloudLibrary([
            Linked("lnk-1", "Music/Band/Record/01 One.flac", provider: "onedrive"),
            Blob("blob-1", "Band/Other/01 Two.flac"),
        ]);

        var linked = Row("Music/Band/Record/01 One.flac");
        Assert.True(linked.CloudAdopted);
        Assert.Equal(CloudState.CloudOnly, linked.CloudState);
        Assert.Equal("onedrive", linked.CloudProvider);
        Assert.Equal(LinkedState.Available, linked.LinkedState);
        Assert.True(linked.IsLinked);
        Assert.Null(linked.ContentHash);

        var blob = Row("Band/Other/01 Two.flac");
        Assert.Null(blob.CloudProvider);
        Assert.False(blob.IsLinked);
    }

    [Fact]
    public void A_missing_linked_row_stays_and_is_hidden_from_the_library()
    {
        _db.MirrorCloudLibrary([
            Linked("lnk-1", "Music/Band/Record/01 One.flac", trackNumber: 1),
            Linked("lnk-2", "Music/Band/Record/02 Two.flac", state: "missing", trackNumber: 2),
        ]);

        Assert.Equal(["Music/Band/Record/01 One.flac"], Shown());
        Assert.Contains(("Music/Band/Record", 1), _db.QueryFolderTrackCounts());
        Assert.Single(_db.QueryUnderFolder("Music/Band/Record"));
        Assert.Single(_db.QueryAlbumFacts());
        Assert.Equal(200, _db.QueryTotalDurationSeconds(), 3);

        // The row is still there: it is the only record that the file was in the person's storage.
        Assert.Equal(2, _db.CountAdopted());
    }

    [Fact]
    public void A_missing_row_that_comes_back_shows_again()
    {
        var one = Linked("lnk-1", "Music/Band/Record/01 One.flac", trackNumber: 1);
        var two = Linked("lnk-2", "Music/Band/Record/02 Two.flac", trackNumber: 2);

        _db.MirrorCloudLibrary([one, two]);
        Assert.Equal(2, Shown().Count);

        // An available row that goes missing is hidden on the next pass, and shows again when it is back.
        _db.MirrorCloudLibrary([one, two with { State = "missing" }]);
        Assert.Equal(["Music/Band/Record/01 One.flac"], Shown());

        _db.MirrorCloudLibrary([one, two]);
        Assert.Equal(2, Shown().Count);
        Assert.Equal(LinkedState.Available, Row("Music/Band/Record/02 Two.flac").LinkedState);
    }

    [Fact]
    public void A_row_edited_here_still_takes_its_state_from_the_listing()
    {
        var one = Linked("lnk-1", "Music/Band/Record/01 One.flac");
        _db.MirrorCloudLibrary([one]);

        // A verdict stamps the row as edited here. The edited title and tags are kept until the store has
        // them, but whether the file is there comes from the store and never from the person.
        Assert.True(_db.SetTrackVerdict("Music/Band/Record/01 One.flac", SmartPlaylistKind.FavoriteTracks, TrackVerdict.Liked, atUtcTicks: 99));
        _db.MirrorCloudLibrary([one with { State = "missing", Title = "Renamed" }]);

        Assert.Empty(Shown());
        var row = Assert.Single(_db.QueryByCloudState(CloudState.CloudOnly));
        Assert.Equal(LinkedState.Missing, row.LinkedState);
        Assert.Equal("Song", row.Title);
    }

    [Fact]
    public void A_linked_row_has_no_sidecar_to_read_and_an_uploaded_row_has_its_own()
    {
        _db.MirrorCloudLibrary([Linked("lnk-1", "Music/Band/Record/01 One.flac")]);
        AddLocal("Artist/Album/01 x.flac", rpmId: "up-1");

        Assert.Equal("lnk-1", Row("Music/Band/Record/01 One.flac").RpmId);
        Assert.Null(Row("Music/Band/Record/01 One.flac").SidecarRpmId);
        Assert.Equal("up-1", Row("Artist/Album/01 x.flac").SidecarRpmId);
    }

    [Fact]
    public void A_needs_signin_row_shows()
    {
        _db.MirrorCloudLibrary([Linked("lnk-1", "Music/Band/Record/01 One.flac", state: "needs-signin")]);

        var row = Assert.Single(_db.Query());
        Assert.Equal(LinkedState.NeedsSignin, row.LinkedState);
    }

    // ── twins: a linked copy of a file this computer holds ──

    [Fact]
    public void A_linked_row_whose_path_ends_with_a_local_path_is_not_shown()
    {
        AddLocal("Artist/Album/01 x.flac");

        _db.MirrorCloudLibrary([Linked("lnk-1", "Music/Artist/Album/01 x.flac", artist: "Artist", album: "Album")]);

        Assert.Equal(0, _db.CountAdopted());
        Assert.Equal(["Artist/Album/01 x.flac"], Shown());
    }

    [Fact]
    public void A_linked_row_adopted_before_its_local_twin_arrived_goes()
    {
        var linked = Linked("lnk-1", "Music/Artist/Album/01 x.flac", artist: "Artist", album: "Album");
        _db.MirrorCloudLibrary([linked]);
        Assert.Equal(1, _db.CountAdopted());

        AddLocal("Artist/Album/01 x.flac");
        _db.MirrorCloudLibrary([linked]);

        Assert.Equal(0, _db.CountAdopted());
        Assert.Equal(["Artist/Album/01 x.flac"], Shown());
    }

    [Fact]
    public void A_linked_row_with_a_local_rpm_id_is_not_shown()
    {
        AddLocal("Elsewhere/Thing/01 y.flac", rpmId: "lnk-2");

        _db.MirrorCloudLibrary([Linked("lnk-2", "Music/Other/Path/09 z.flac")]);

        Assert.Equal(0, _db.CountAdopted());
    }

    [Fact]
    public void The_pass_counts_the_linked_tracks_this_computer_holds_for_each_provider()
    {
        AddLocal("Artist/Album/01 x.flac");
        AddLocal("Artist/Album/02 y.flac");
        AddLocal("Elsewhere/Thing/01 y.flac", rpmId: "od-2");

        var result = _db.MirrorCloudLibrary(
        [
            // Held by path, by path, and not held.
            Linked("db-1", "Music/Artist/Album/01 x.flac", artist: "Artist", album: "Album"),
            Linked("db-2", "Music/Artist/Album/02 y.flac", artist: "Artist", album: "Album", trackNumber: 2),
            Linked("db-3", "Music/Other/Record/01 z.flac", artist: "Other", album: "Record"),
            // Held by id. A missing file is not counted: the local file is then the only copy.
            Linked("od-2", "Music/Some/Where/09 q.flac", provider: "onedrive"),
            Linked("od-3", "Music/Artist/Album/01 x.flac", provider: "onedrive", state: "missing", artist: "Artist", album: "Album"),
            Blob("blob-1", "Artist/Album/01 x.flac"),
        ]);

        Assert.NotNull(result.LinkedHeld);
        Assert.Equal(2, result.LinkedHeld!["dropbox"]);
        Assert.Equal(1, result.LinkedHeld["onedrive"]);
        Assert.Equal(2, result.LinkedHeld.Count);
    }

    [Fact]
    public void A_linked_album_this_computer_holds_under_another_path_is_counted_as_held()
    {
        // The same record, filed by the local naming template here and in the drive's own folders there.
        foreach (var (file, n) in new[] { ("01 - Song.flac", 1u), ("02 - Other.flac", 2u) })
        {
            _db.Upsert(new LibraryTrack
            {
                RelativePath = $"Band/Record/{file}",
                Folder = "Band/Record",
                FileName = file,
                Extension = ".flac",
                SizeBytes = 10,
                ModifiedUtcTicks = 5,
                DurationSeconds = 200,
                Artist = "Band",
                AlbumArtist = "Band",
                Album = "Record",
                TrackNumber = n,
            });
        }

        var result = _db.MirrorCloudLibrary(
        [
            Linked("od-1", "Music/Band - Record (2001)/1. Band - Song.flac", provider: "onedrive"),
            Linked("od-2", "Music/Band - Record (2001)/2. Band - Other.flac", provider: "onedrive", title: "Other", trackNumber: 2),
        ]);

        Assert.Equal(0, _db.CountAdopted());
        Assert.Equal(2, result.LinkedHeld!["onedrive"]);
    }

    [Fact]
    public void A_pass_over_part_of_the_catalogue_does_not_count_the_held_tracks()
    {
        AddLocal("Artist/Album/01 x.flac");

        var result = _db.MirrorCloudLibrary(
            [Linked("db-1", "Music/Artist/Album/01 x.flac", artist: "Artist", album: "Album")], prune: false);

        Assert.Null(result.LinkedHeld);
    }

    [Fact]
    public void A_partial_name_is_not_a_twin()
    {
        AddLocal("artist/Album/01 x.flac");

        _db.MirrorCloudLibrary([Linked("lnk-1", "Music/Xartist/Album/01 x.flac", artist: "Xartist", album: "Album")]);

        Assert.Equal(1, _db.CountAdopted());
        Assert.Equal(1, _db.QueueForUpload(everything: true));
    }

    [Theory]
    [InlineData("Artist/Album/01 x.flac", null, "Music/Artist/Album/01 x.flac", "lnk-1")]
    [InlineData("ARTIST/album/01 X.flac", null, "Music/Artist/Album/01 x.flac", "lnk-1")]
    [InlineData("Elsewhere/Thing/01 y.flac", "lnk-2", "Music/Other/Path/09 z.flac", "lnk-2")]
    public void A_local_track_with_a_linked_twin_is_not_queued_for_upload(
        string localPath, string? localId, string linkedPath, string linkedId)
    {
        AddLocal(localPath, localId);
        AddLocal("Solo/Single/01 only here.flac");

        _db.MirrorCloudLibrary([Linked(linkedId, linkedPath)]);

        Assert.Equal(1, _db.QueueForUpload(everything: true));
        Assert.Equal(CloudState.Local, Row(localPath).CloudState);
        Assert.Equal(CloudState.Queued, Row("Solo/Single/01 only here.flac").CloudState);
    }

    [Fact]
    public void A_queued_track_goes_back_when_its_linked_twin_appears()
    {
        AddLocal("Artist/Album/01 x.flac");
        Assert.Equal(1, _db.QueueForUpload(everything: true));

        _db.MirrorCloudLibrary([Linked("lnk-1", "Music/Artist/Album/01 x.flac")]);

        Assert.Equal(CloudState.Local, Row("Artist/Album/01 x.flac").CloudState);
        Assert.Empty(_db.QueryDueForUpload(nowUtcTicks: long.MaxValue));
    }

    [Fact]
    public void A_failed_upload_goes_back_when_its_linked_twin_appears()
    {
        var local = AddLocal("Artist/Album/01 x.flac");
        Assert.Equal(1, _db.QueueForUpload(everything: true));
        _db.MarkCloudAttemptFailed(local.Id, "refused", nextAttemptUtcTicks: 10);

        _db.MirrorCloudLibrary([Linked("lnk-1", "Music/Artist/Album/01 x.flac")]);

        var row = Row("Artist/Album/01 x.flac");
        Assert.Equal(CloudState.Local, row.CloudState);
        Assert.Null(row.CloudError);
    }

    [Fact]
    public void The_twin_mark_clears_when_the_linked_row_goes()
    {
        AddLocal("Artist/Album/01 x.flac");
        _db.MirrorCloudLibrary([Linked("lnk-1", "Music/Artist/Album/01 x.flac")]);
        Assert.Equal(0, _db.QueueForUpload(everything: true));

        // The person removed the file from their storage, or unlinked it: the local file is the only
        // copy again, and the upload takes it.
        _db.MirrorCloudLibrary([]);

        Assert.Equal(1, _db.QueueForUpload(everything: true));
    }

    // ── the SQL rule and the row-by-row rule ──

    /// <summary>
    /// A playlist holding the whole shelf plays exactly what the shelf shows, under every combination of
    /// the two narrowings, with a missing linked row in it. If this fails, the SQL rule and the
    /// row-by-row rule no longer agree.
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Reaches_agrees_with_ReachTerm_for_missing_rows(bool cloudOnly, bool localOnly)
    {
        var local = AddLocal("Band/Record/1.flac");
        _db.MirrorCloudLibrary([
            Linked("lnk-1", "Music/X/Y/1.flac", artist: "X", album: "Y", trackNumber: 1),
            Linked("lnk-2", "Music/X/Y/2.flac", state: "missing", artist: "X", album: "Y", trackNumber: 2),
        ]);

        var list = _db.CreatePlaylist(null, "Everything");
        _db.AddSongsToPlaylist(list, [
            (null, local.RelativePath),
            ("lnk-1", "Music/X/Y/1.flac"),
            ("lnk-2", "Music/X/Y/2.flac"),
        ], AlreadyInPlaylist.AddAnother);

        _db.CloudRowsOnly = cloudOnly;
        _db.LocalRowsOnly = localOnly;

        Assert.Equal(
            _db.Query().Select(t => t.RelativePath).OrderBy(p => p, StringComparer.Ordinal),
            _db.FlattenPlaylistTracks(list).Select(t => t.RelativePath).OrderBy(p => p, StringComparer.Ordinal));
        Assert.DoesNotContain("Music/X/Y/2.flac", _db.FlattenPlaylistTracks(list).Select(t => t.RelativePath));
    }

    // ── the twin rule itself ──

    [Fact]
    public void LinkedTwins_matches_on_a_folder_boundary_and_ignores_case()
    {
        var twins = CloudLibraryMirror.LinkedTwins(
            ["Artist/Album/01 x.flac", "artist/Album/02 y.flac", "Loose.flac", "01 Intro.flac"],
            [
                Linked("a", "Music/ARTIST/album/01 X.flac"),
                Linked("b", "Music/Xartist/Album/02 y.flac"),
                Linked("c", "Loose.flac"),
                Linked("d", "Music/Other/03 z.flac"),
                // A file name alone says too little: many records have an "01 Intro.flac".
                Linked("e", "Music/Some/Record/01 Intro.flac"),
            ]);

        Assert.Equal(["a", "c"], twins.LinkedIds.Order(StringComparer.Ordinal));
        Assert.Equal(["Artist/Album/01 x.flac", "Loose.flac"], twins.LocalPaths.Order(StringComparer.Ordinal));
    }

    // ── where a linked row is filed ──

    /// <summary>The desktop's wall reads a folder as an album. A folder the person filed can hold tracks of
    /// many records, so each record is filed in a folder of its own under it.</summary>
    [Fact]
    public void Linked_tracks_of_several_records_in_one_folder_are_filed_one_folder_per_record()
    {
        _db.MirrorCloudLibrary([
            Linked("a", "User Tracks/Rosa Parks.mp3", artist: "OutKast", album: "Aquemini"),
            Linked("b", "User Tracks/Juicy.mp3", artist: "The Notorious B.I.G.", album: "Ready to Die"),
            Linked("c", "User Tracks/Jump Around.mp3", artist: "", album: ""),
        ]);

        Assert.Equal(
            ["User Tracks/Aquemini/Rosa Parks.mp3", "User Tracks/Jump Around.mp3", "User Tracks/Ready to Die/Juicy.mp3"],
            Shown());
        Assert.Equal("User Tracks/Aquemini", Row("User Tracks/Aquemini/Rosa Parks.mp3").Folder);
    }

    [Fact]
    public void A_linked_row_moves_to_its_record_s_folder_when_it_gets_an_album_and_keeps_its_row()
    {
        AdoptAt("a", "User Tracks/Rosa Parks.mp3");
        var before = Row("User Tracks/Rosa Parks.mp3");

        _db.MirrorCloudLibrary([Linked("a", "User Tracks/Rosa Parks.mp3", artist: "OutKast", album: "Aquemini")]);

        var after = Row("User Tracks/Aquemini/Rosa Parks.mp3");
        Assert.Equal(before.Id, after.Id);
        Assert.Equal(["User Tracks/Aquemini/Rosa Parks.mp3"], Shown());
    }

    /// <summary>A loose track filed under its album's folder can land on the path of a file that is already in a
    /// folder of that name. One path is one row, so the earlier row keeps it on every pass, and the two do not
    /// take turns.</summary>
    [Fact]
    public void A_loose_linked_track_filed_onto_a_path_already_taken_leaves_the_earlier_row_there()
    {
        var inFolder = Linked("early", "User Tracks/Aquemini/Rosa Parks.mp3", artist: "OutKast", album: "Aquemini") with { AddedAt = 100 };
        var loose = Linked("late", "User Tracks/Rosa Parks.mp3", artist: "OutKast", album: "Aquemini") with { AddedAt = 200 };

        _db.MirrorCloudLibrary([loose, inFolder]);
        Assert.Equal("early", Row("User Tracks/Aquemini/Rosa Parks.mp3").RpmId);

        _db.MirrorCloudLibrary([inFolder, loose]);
        Assert.Equal("early", Row("User Tracks/Aquemini/Rosa Parks.mp3").RpmId);
        Assert.Equal(["User Tracks/Aquemini/Rosa Parks.mp3"], Shown());
    }

    // A row with no album name, which is filed at the provider's own path.
    private void AdoptAt(string rpmId, string relativePath)
    {
        _db.MirrorCloudLibrary([Linked(rpmId, relativePath, artist: "OutKast", album: "")]);
        Assert.Equal(1, _db.CountAdopted());
    }
}
