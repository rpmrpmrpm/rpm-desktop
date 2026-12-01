using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// The plays of the lists, shared between the listener's devices (<c>cloud/list-plays</c>): the key a list travels
/// under, what this library sends, what it takes in, and the merged totals the quick selection reads.
///
/// <para>The key is spelled identically on every app. A generated list's kind goes by its NAME, where the mirror's
/// own key carries its number, so a desktop that sent the mirror's spelling would count on a key no phone ever
/// writes, and nothing would say so.</para>
/// </summary>
public class ListPlaysSharedTests : IDisposable
{
    private const string Mine = "this-library";
    private const string Phone = "the-phone";

    private readonly string _root;
    private readonly LibraryDatabase _db;

    public ListPlaysSharedTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"listplays-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _db = new LibraryDatabase(MirrorLocation.InFolder(_root));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private static long At(int day) => new DateTime(2026, 9, day, 12, 0, 0, DateTimeKind.Utc).Ticks;

    private void Play(SmartPlaylistId id, int day) =>
        _db.NotePlaylistPlayed(PlaylistPlayKind.Generated, LibraryDatabase.PlaylistKey(id), At(day));

    private void Play(long node, int day) =>
        _db.NotePlaylistPlayed(PlaylistPlayKind.Kept, node.ToString(System.Globalization.CultureInfo.InvariantCulture), At(day));

    // ── the key ──

    [Fact]
    public void A_generated_list_is_keyed_by_its_kind_name_genre_and_decade()
    {
        Assert.Equal("generated:Calm||0", ListPlayKeys.Generated(SmartPlaylistId.WholeShelf(SmartPlaylistKind.Calm)));
        Assert.Equal("generated:Calm|Rock|0", ListPlayKeys.Generated(SmartPlaylistId.Within(SmartPlaylistKind.Calm, "Rock")));
        Assert.Equal("generated:Decade||1980", ListPlayKeys.Generated(SmartPlaylistId.In(1980)));
        Assert.Equal("generated:Calm||1970", ListPlayKeys.Generated(SmartPlaylistId.InEra(SmartPlaylistKind.Calm, 1970)));
        Assert.Equal("generated:RightNow||0", ListPlayKeys.Generated(SmartPlaylistId.WholeShelf(SmartPlaylistKind.RightNow)));
    }

    [Fact]
    public void The_shared_key_is_not_the_mirrors_numbered_key()
    {
        var id = SmartPlaylistId.WholeShelf(SmartPlaylistKind.OnRepeat);
        Assert.NotEqual(LibraryDatabase.PlaylistKey(id), ListPlayKeys.Generated(id));
        Assert.StartsWith($"{(int)SmartPlaylistKind.OnRepeat}|", LibraryDatabase.PlaylistKey(id), StringComparison.Ordinal);
    }

    [Fact]
    public void A_kept_list_is_keyed_by_its_cloud_id_and_only_when_it_has_one()
    {
        Assert.Equal("playlist:5f1c", ListPlayKeys.Playlist("5f1c"));
        Assert.Null(ListPlayKeys.Playlist(null));
        Assert.Null(ListPlayKeys.Playlist("  "));
    }

    [Fact]
    public void A_key_longer_than_the_store_takes_is_not_made()
    {
        Assert.Null(ListPlayKeys.Playlist(new string('x', ListPlayKeys.MaxLength)));
        Assert.Null(ListPlayKeys.Generated(SmartPlaylistId.Within(SmartPlaylistKind.Calm, new string('g', 400))));
        Assert.True(ListPlayKeys.Sendable("playlist:" + new string('x', ListPlayKeys.MaxLength - 9)));
    }

    [Theory]
    [InlineData("generated:Calm||0")]
    [InlineData("generated:Calm|Rock|0")]
    [InlineData("generated:Decade||1980")]
    [InlineData("generated:Calm|Drum|Bass|0")]
    public void A_generated_key_reads_back_to_the_same_key(string key)
    {
        Assert.True(ListPlayKeys.TryParseGenerated(key, out var id));
        Assert.Equal(key, ListPlayKeys.Generated(id));
    }

    [Theory]
    [InlineData("generated:3||0")]            // the mirror's numbered spelling
    [InlineData("generated:NoSuchKind||0")]   // a newer phone's kind
    [InlineData("generated:Calm|0")]
    [InlineData("generated:Calm||x")]
    [InlineData("playlist:abc")]
    [InlineData("")]
    public void Anything_else_is_not_a_generated_key(string key)
        => Assert.False(ListPlayKeys.TryParseGenerated(key, out _));

    [Fact]
    public void The_mirrors_own_key_reads_back_to_its_list()
    {
        var id = SmartPlaylistId.Within(SmartPlaylistKind.Calm, "Rock");
        Assert.True(LibraryDatabase.TryParsePlaylistKey(LibraryDatabase.PlaylistKey(id), out var back));
        Assert.Equal(id, back);
    }

    // ── what goes out ──

    [Fact]
    public void A_generated_lists_total_goes_out_under_the_shared_key_once()
    {
        var calm = SmartPlaylistId.WholeShelf(SmartPlaylistKind.Calm);
        Play(calm, 1);
        Play(calm, 2);

        var due = Assert.Single(_db.ListPlaysToSend(200));
        Assert.Equal("generated:Calm||0", due.Key);
        Assert.Equal(2, due.Plays);
        Assert.Equal(At(2), due.LastPlayedUtcTicks);

        _db.NoteListPlaysSent([due]);
        Assert.Empty(_db.ListPlaysToSend(200));

        Play(calm, 3);
        Assert.Equal(3, Assert.Single(_db.ListPlaysToSend(200)).Plays);
    }

    [Fact]
    public void A_kept_list_goes_out_only_once_it_is_in_the_cloud()
    {
        var node = _db.CreatePlaylist(null, "Road trip");
        Play(node, 1);

        Assert.Empty(_db.ListPlaysToSend(200));

        _db.SetPlaylistInCloud(node, "cloud-road", At(2));

        var due = Assert.Single(_db.ListPlaysToSend(200));
        Assert.Equal("playlist:cloud-road", due.Key);
        Assert.Equal(1, due.Plays);
    }

    [Fact]
    public void A_play_counted_after_the_read_is_still_due_after_the_send()
    {
        var calm = SmartPlaylistId.WholeShelf(SmartPlaylistKind.Calm);
        Play(calm, 1);
        var read = _db.ListPlaysToSend(200);

        Play(calm, 2);   // lands between the read and the answer
        _db.NoteListPlaysSent(read);

        Assert.Equal(2, Assert.Single(_db.ListPlaysToSend(200)).Plays);
    }

    // ── what comes in, and the merged totals ──

    [Fact]
    public void This_librarys_own_row_in_the_listing_is_not_taken_in()
    {
        var calm = SmartPlaylistId.WholeShelf(SmartPlaylistKind.Calm);
        Play(calm, 1);

        var taken = _db.ApplyForeignListPlays(Mine, [new ForeignListPlay("generated:Calm||0", Mine, 1, At(1))]);

        Assert.Equal(0, taken);
        Assert.Equal(1, Assert.Single(_db.QueryMostPlayedPlaylists(10)).Plays);
    }

    [Fact]
    public void A_lists_total_is_its_own_plays_plus_the_other_devices_and_its_last_play_the_latest()
    {
        var calm = SmartPlaylistId.WholeShelf(SmartPlaylistKind.Calm);
        Play(calm, 1);
        Play(calm, 2);

        _db.ApplyForeignListPlays(Mine,
        [
            new ForeignListPlay("generated:Calm||0", Phone, 3, At(9)),
            new ForeignListPlay("generated:Calm||0", "the-tv", 1, At(5)),
        ]);

        var row = Assert.Single(_db.QueryMostPlayedPlaylists(10));
        Assert.Equal(PlaylistPlayKind.Generated, row.Kind);
        Assert.Equal(LibraryDatabase.PlaylistKey(calm), row.Key);
        Assert.Equal(6, row.Plays);
        Assert.Equal(At(9), row.LastPlayedUtcTicks);
    }

    [Fact]
    public void A_list_played_last_on_the_phone_comes_first_newest_first()
    {
        Play(SmartPlaylistId.WholeShelf(SmartPlaylistKind.Calm), 5);
        Play(SmartPlaylistId.WholeShelf(SmartPlaylistKind.Calm), 6);

        // Never played here; started on the phone after the last play here.
        _db.ApplyForeignListPlays(Mine, [new ForeignListPlay("generated:Decade||1980", Phone, 1, At(7))]);

        var rows = _db.QueryMostPlayedPlaylists(10, newestFirst: true);
        Assert.Equal(
            [LibraryDatabase.PlaylistKey(SmartPlaylistId.In(1980)), LibraryDatabase.PlaylistKey(SmartPlaylistId.WholeShelf(SmartPlaylistKind.Calm))],
            rows.Select(r => r.Key));

        // By plays, the list played twice here still leads.
        Assert.Equal(LibraryDatabase.PlaylistKey(SmartPlaylistId.WholeShelf(SmartPlaylistKind.Calm)),
                     _db.QueryMostPlayedPlaylists(10)[0].Key);
    }

    [Fact]
    public void A_phones_count_of_a_kept_list_lands_on_the_node_with_that_cloud_id()
    {
        var node = _db.CreatePlaylist(null, "Road trip");
        _db.SetPlaylistInCloud(node, "cloud-road", At(1));
        Play(node, 2);

        _db.ApplyForeignListPlays(Mine,
        [
            new ForeignListPlay("playlist:cloud-road", Phone, 4, At(3)),
            new ForeignListPlay("playlist:nobody-here", Phone, 9, At(4)),   // a list this tree does not hold
        ]);

        var row = Assert.Single(_db.QueryMostPlayedPlaylists(10));
        Assert.Equal(PlaylistPlayKind.Kept, row.Kind);
        Assert.Equal(node.ToString(System.Globalization.CultureInfo.InvariantCulture), row.Key);
        Assert.Equal(5, row.Plays);
        Assert.Equal(At(3), row.LastPlayedUtcTicks);
    }

    [Fact]
    public void A_devices_row_is_its_total_so_it_replaces_what_it_said_before()
    {
        _db.ApplyForeignListPlays(Mine, [new ForeignListPlay("generated:Calm||0", Phone, 2, At(1))]);
        _db.ApplyForeignListPlays(Mine, [new ForeignListPlay("generated:Calm||0", Phone, 3, At(2))]);
        _db.ApplyForeignListPlays(Mine, [new ForeignListPlay("generated:Calm||0", Phone, 3, At(2))]);   // again

        Assert.Equal(3, Assert.Single(_db.QueryMostPlayedPlaylists(10)).Plays);
    }

    [Fact]
    public void Rows_the_store_would_refuse_are_not_taken_in()
    {
        var taken = _db.ApplyForeignListPlays(Mine,
        [
            new ForeignListPlay("", Phone, 1, At(1)),
            new ForeignListPlay("album:x", Phone, 1, At(1)),
            new ForeignListPlay("generated:Calm||0", Phone, -1, At(1)),
            new ForeignListPlay("generated:Calm||0", "", 1, At(1)),
        ]);

        Assert.Equal(0, taken);
        Assert.Empty(_db.ForeignListPlays());
    }

    [Fact]
    public void A_foreign_row_does_not_make_this_library_send_anything()
    {
        _db.ApplyForeignListPlays(Mine, [new ForeignListPlay("generated:Calm||0", Phone, 2, At(1))]);
        Assert.Empty(_db.ListPlaysToSend(200));
    }

    [Fact]
    public void The_other_devices_rows_survive_a_reopen()
    {
        _db.ApplyForeignListPlays(Mine, [new ForeignListPlay("generated:Calm||0", Phone, 2, At(1))]);
        _db.Dispose();

        using var reopened = new LibraryDatabase(MirrorLocation.InFolder(_root));
        Assert.Equal(2, Assert.Single(reopened.QueryMostPlayedPlaylists(10)).Plays);
    }

    [Fact]
    public void Store_time_is_milliseconds_and_never_played_stays_zero()
    {
        var ticks = At(3);
        Assert.Equal(ticks, ListPlayKeys.Ticks(ListPlayKeys.UnixMs(ticks)));
        Assert.Equal(0, ListPlayKeys.UnixMs(0));
        Assert.Equal(0, ListPlayKeys.Ticks(0));
        Assert.Equal(new DateTimeOffset(ticks, TimeSpan.Zero).ToUnixTimeMilliseconds(), ListPlayKeys.UnixMs(ticks));
    }
}
