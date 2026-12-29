using Microsoft.Data.Sqlite;
using RPM.Core.Cloud;
using RPM.Core.Import;
using RPM.Core.Library;
using RPM.Core.Metadata;
using RPM.Core.Migration;
using RPM.Core.Models;

namespace RPM.Core.Tests;

/// <summary>
/// The import run: the tracks of another app's library, matched against rpm by their audio, filed or
/// uploaded, with their details merged, and every step written to the record so a stop at any point
/// continues where it was.
/// </summary>
public class MigrationRunTests : IDisposable
{
    private static readonly DateTimeOffset Y2015 = new(2015, 3, 4, 5, 6, 7, TimeSpan.Zero);
    private static readonly DateTimeOffset Y2021 = new(2021, 1, 2, 3, 4, 5, TimeSpan.Zero);

    private readonly string _top;
    private readonly string _root;
    private readonly string _source;
    private readonly string _staging;
    private readonly LibraryDatabase _db;
    private readonly FakeCloud _cloud = new();
    private long _clock = 638_000_000_000_000_000;
    private readonly List<int> _rowsAtNotice = [];

    public MigrationRunTests()
    {
        _top = Path.Combine(Path.GetTempPath(), $"rpmrun-{Guid.NewGuid():N}");
        _root = Path.Combine(_top, "library");
        _source = Path.Combine(_top, "musicbee");
        _staging = Path.Combine(_top, "staging");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_source);
        _db = new LibraryDatabase(MirrorLocation.InFolder(_root));
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_top, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private FilingRules Rules => new(NamingTemplate.ArtistAlbumNumberedTitle, OrganizeMode.Copy, MergedDiscs: true, _root);

    // ── sources ──

    private SourceTrack Local(string id, string album, string title, uint track = 1, int seed = 0, int rating = 0, bool favorite = false,
        int plays = 0, DateTimeOffset? last = null, DateTimeOffset? added = null, string artist = "Band", bool write = true)
    {
        var path = Path.Combine(_source, artist, album, $"{track:D2} {title}.wav");
        if (write)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, TestAudio.Wav(1, seed));
        }
        return new SourceTrack(id, new LocalFile(path), title, artist, album, artist, (int)track, 1, 0, "", 1.0, 16_044, rating, favorite, plays, last, added);
    }

    private static SourceTrack Remote(string id, string album, string title, uint track = 1, int plays = 0, string artist = "Band") =>
        new(id, new RemoteFile(id, ".wav", TestAudio.Wav(1, id.GetHashCode() & 0xff).Length, null), title, artist, album, artist, (int)track, 1, 0, "", 1.0,
            TestAudio.Wav(1, id.GetHashCode() & 0xff).Length, 0, false, plays, null, Y2015);

    private static SourceLibrary Library(SourceKind kind, params SourceTrack[] tracks) => new(kind, "lib-1", "MusicBee", tracks, [], []);

    private MigrationRun Run(SourceLibrary library, MigrationDestination destination, IMediaServer? server = null, int staged = 24, long? free = 1L << 40)
    {
        var record = _db.OpenMigration(library, destination);
        return new MigrationRun(_db, library, record, Rules, server, _cloud, _staging)
        {
            MaxStaged = staged,
            FreeBytes = () => free,
            LibraryChanged = () => _rowsAtNotice.Add(_db.Query().Count),
            Hash = TestAudio.HashSamples,
            Now = () => _clock,
            Delay = (wait, ct) => { _clock += wait.Ticks; return Task.Delay(2, ct); },
            PollInterval = TimeSpan.FromMilliseconds(5),
        };
    }

    private static readonly IProgress<MigrationProgress> Quiet = new Progress<MigrationProgress>();

    private LibraryDatabase.MigrationRecord Record(SourceLibrary library) => _db.OpenMigration(library, MigrationDestination.ThisComputer);

    private LibraryTrack Row(string title) => _db.Query().Single(t => t.Title == title);

    /// <summary>A library row for a song, as if rpm had it already.</summary>
    private LibraryTrack Existing(string title, string album, string extension = ".wav", string artist = "Band", double seconds = 1.0)
    {
        var rel = $"{artist}/{album}/{title}{extension}";
        _db.Upsert(new LibraryTrack
        {
            RelativePath = rel, Folder = $"{artist}/{album}", FileName = $"{title}{extension}", Extension = extension,
            SizeBytes = 100, ModifiedUtcTicks = 1, Title = title, Artist = artist, AlbumArtist = artist, Album = album,
            DurationSeconds = seconds, RpmId = Guid.NewGuid().ToString("D"), AddedUtcTicks = Y2021.UtcTicks,
        });
        return _db.FindByRelativePath(rel)!;
    }

    // ── whose tags win ──

    private static readonly TrackInfo FileTags = new()
    {
        FilePath = "/tmp/a.flac", Extension = ".flac", DurationSeconds = 200, Title = "Old title", Artist = "Old artist",
        Album = "Old album", AlbumArtist = "Old album artist", TrackNumber = 3, DiscNumber = 2, Year = 1999, Genre = "Rock",
    };

    private static SourceTrack Tagged(string title, string artist, string album, string albumArtist, int track, int disc, int year, string genre) =>
        new("s1", new RemoteFile("s1", ".flac", 0, null), title, artist, album, albumArtist, track, disc, year, genre, 100, 0, 0, false, 0, null, null);

    [Fact]
    public void Source_first_tags_replace_the_file_tags()
    {
        var info = MigrationRun.WithSourceTags(FileTags, Tagged("New title", "New artist", "New album", "New album artist", 5, 1, 2004, "Jazz"), TagRule.SourceFirst);

        Assert.Equal(("New title", "New artist", "New album", "New album artist"), (info.Title, info.Artist, info.Album, info.AlbumArtist));
        Assert.Equal((5u, 1u, 2004u, "Jazz"), (info.TrackNumber, info.DiscNumber, info.Year, info.Genre));
        Assert.Equal(200, info.DurationSeconds);
        Assert.Equal(MetadataSource.Manual, info.Source);
    }

    [Fact]
    public void Source_first_keeps_the_file_value_where_the_source_gives_none()
    {
        var info = MigrationRun.WithSourceTags(FileTags, Tagged("New title", "", "", "", 0, 0, 0, ""), TagRule.SourceFirst);

        Assert.Equal(("New title", "Old artist", "Old album", "Old album artist"), (info.Title, info.Artist, info.Album, info.AlbumArtist));
        Assert.Equal((3u, 2u, 1999u, "Rock"), (info.TrackNumber, info.DiscNumber, info.Year, info.Genre));
    }

    [Fact]
    public void File_first_keeps_the_file_tags()
    {
        var info = MigrationRun.WithSourceTags(FileTags, Tagged("New title", "New artist", "New album", "New album artist", 5, 1, 2004, "Jazz"), TagRule.FileFirst);

        Assert.Equal(FileTags, info);
    }

    [Fact]
    public void File_first_fills_a_blank_year_and_genre()
    {
        var info = MigrationRun.WithSourceTags(FileTags with { Year = 0, Genre = null }, Tagged("", "", "", "", 0, 0, 2004, "Jazz"), TagRule.FileFirst);

        Assert.Equal((2004u, "Jazz", MetadataSource.Manual), (info.Year, info.Genre, info.Source));
    }

    [Fact]
    public async Task Ibroadcast_tags_reach_the_filed_copy()
    {
        var server = new FakeServer();
        var track = Remote("i1", "Record", "One") with { Title = "New title", Artist = "New artist", Year = 2004, Genre = "Jazz" };
        server.Add(track);
        var library = Library(SourceKind.IBroadcast, track);

        var end = await Run(library, MigrationDestination.ThisComputer, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        var row = Row("New title");
        Assert.Equal(("New artist", 2004u, "Jazz"), (row.Artist, row.Year, row.Genre));
        var copy = TagReader.Read(Path.Combine(_root, row.RelativePath));
        Assert.Equal(("New title", "New artist", 2004u, "Jazz"), (copy.Title, copy.Artist, copy.Year, copy.Genre));
    }

    [Fact]
    public void Only_ibroadcast_makes_its_tags_win()
    {
        foreach (var kind in Enum.GetValues<SourceKind>())
            Assert.Equal(kind == SourceKind.IBroadcast ? TagRule.SourceFirst : TagRule.FileFirst, new SourceLibrary(kind, "", "", [], [], []).Tags);
    }

    // ── this computer ──

    [Fact]
    public async Task Local_source_is_copied_and_details_applied()
    {
        var one = Local("s1", "Record", "One", 1, seed: 1, rating: 8, favorite: true, plays: 5, last: Y2021, added: Y2015);
        var two = Local("s2", "Record", "Two", 2, seed: 2);
        var library = Library(SourceKind.MusicBee, one, two);

        var end = await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(new MigrationCounts(2, 2, 0, 0, 0), Record(library).Counts());
        var row = Row("One");
        Assert.StartsWith(_root, Path.Combine(_root, row.RelativePath));
        Assert.True(File.Exists(((LocalFile)one.File).Path));
        Assert.Equal(8, row.Rating);
        Assert.True(row.IsFavorite);
        Assert.Equal(5, row.Plays);
        Assert.Equal(Y2021.UtcTicks, row.LastPlayedUtcTicks);
        Assert.Equal(Y2015.UtcTicks, row.AddedUtcTicks);
        Assert.Equal([(library.DeviceId, 5)], _db.ImportPlaysToSend(10).Select(r => (r.Device, r.Plays)));
    }

    /// <summary>"Keep files in their current location": the track is filed where it is. The row says where
    /// the file is, the library folder gets no copy, and the file gets its tags and rpm id.</summary>
    [Fact]
    public async Task Keep_where_they_are_files_the_track_in_place_and_tags_it()
    {
        var one = Local("s1", "Record", "One", 1, seed: 1, rating: 8);
        var path = ((LocalFile)one.File).Path;
        var library = Library(SourceKind.MusicBee, one);

        var end = await Run(library, MigrationDestination.KeepWhereTheyAre).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(new MigrationCounts(1, 1, 0, 0, 0), Record(library).Counts());
        var row = Row("One");
        Assert.Equal(Path.GetFullPath(path), row.OutsidePath);
        Assert.True(row.OutsideTags);
        Assert.Equal(8, row.Rating);
        Assert.True(File.Exists(path));
        Assert.False(File.Exists(Path.Combine(_root, row.RelativePath)));
        Assert.Equal(row.RpmId, TagReader.Read(path).RpmId);
    }

    /// <summary>The same without tags: the file is filed where it is and not one byte of it changes.</summary>
    [Fact]
    public async Task Keep_where_they_are_without_tags_writes_nothing_into_the_file()
    {
        var one = Local("s1", "Record", "One", 1, seed: 1);
        var path = ((LocalFile)one.File).Path;
        var before = File.ReadAllBytes(path);
        var library = Library(SourceKind.MusicBee, one);

        var end = await Run(library, MigrationDestination.KeepWhereTheyAreUntagged).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        var row = Row("One");
        Assert.Equal(Path.GetFullPath(path), row.OutsidePath);
        Assert.False(row.OutsideTags);
        Assert.False(string.IsNullOrEmpty(row.RpmId));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.False(File.Exists(Path.Combine(_root, row.RelativePath)));
    }

    /// <summary>A media server's file that this computer cannot open at the server's path is downloaded into
    /// the library folder, even when the files are kept where they are.</summary>
    [Fact]
    public async Task Keep_where_they_are_downloads_a_server_file_that_is_not_here()
    {
        var server = new FakeServer();
        var listed = Remote("r1", "Record", "One");
        var track = listed with { File = (RemoteFile)listed.File with { ServerPath = Path.Combine(_top, "not-here", "01.wav") } };
        server.Add(track);
        var library = Library(SourceKind.Jellyfin, track);

        var end = await Run(library, MigrationDestination.KeepWhereTheyAre, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        var row = Assert.Single(_db.Query());
        Assert.False(row.IsOutside);
        Assert.True(File.Exists(Path.Combine(_root, row.RelativePath)));
    }

    /// <summary>A media server's file that this computer can open at the server's path is taken from there,
    /// not downloaded.</summary>
    [Fact]
    public async Task Keep_where_they_are_takes_a_server_file_that_is_here()
    {
        var onServer = Path.Combine(_top, "server-music", "01 One.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(onServer)!);
        File.WriteAllBytes(onServer, TestAudio.Wav(1, 7));
        var server = new FakeServer();
        var listed = Remote("r1", "Record", "One");
        var track = listed with { File = (RemoteFile)listed.File with { ServerPath = onServer } };
        server.Add(track);
        var library = Library(SourceKind.Plex, track);

        var end = await Run(library, MigrationDestination.KeepWhereTheyAreUntagged, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        var row = Assert.Single(_db.Query());
        Assert.Equal(Path.GetFullPath(onServer), row.OutsidePath);
        Assert.False(File.Exists(Path.Combine(_root, row.RelativePath)));
    }

    [Fact]
    public async Task Matched_track_is_merged_not_filed()
    {
        var existing = Existing("One", "Record");
        var library = Library(SourceKind.MusicBee, Local("s1", "Record", "One", rating: 6, added: Y2015));

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Single(_db.Query());
        var row = Assert.Single(Record(library).Rows(MigrationTrackState.AlreadyInRpm));
        Assert.Equal(existing.Id, row.TrackId);
        Assert.Null(row.Reason);
        Assert.Equal(6, Row("One").Rating);
        Assert.Equal(Y2015.UtcTicks, Row("One").AddedUtcTicks);
    }

    [Fact]
    public async Task Lower_quality_copy_is_reported_with_the_source_path()
    {
        Existing("One", "Record", ".mp3");
        var source = Local("s1", "Record", "One");
        var library = Library(SourceKind.MusicBee, source);

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        var row = Assert.Single(Record(library).Rows(MigrationTrackState.AlreadyInRpm));
        Assert.Equal(MigrationReason.LowerQualityInRpm, row.Reason);
        Assert.Equal(((LocalFile)source.File).Path, row.Detail);
        Assert.Single(_db.Query());
    }

    [Fact]
    public async Task Same_audio_with_other_tags_is_matched_by_its_hash()
    {
        var source = Local("s1", "Record", "One", seed: 3);
        var hash = await TestAudio.HashSamples(((LocalFile)source.File).Path, CancellationToken.None);
        var cloudCopy = Existing("Totally Different Title", "Elsewhere");
        _db.SeedSynced(cloudCopy.Id, hash, 100, 5);
        var library = Library(SourceKind.MusicBee, source);

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(cloudCopy.Id, Assert.Single(Record(library).Rows(MigrationTrackState.AlreadyInRpm)).TrackId);
        Assert.Single(_db.Query());
    }

    [Fact]
    public async Task Song_whose_artist_rpm_corrected_is_matched_not_imported_again()
    {
        var existing = Existing("One", "Record", artist: "Beyoncé");
        var library = Library(SourceKind.MusicBee, Local("s1", "Record", "One", artist: "Beyonce"));

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(existing.Id, Assert.Single(Record(library).Rows(MigrationTrackState.AlreadyInRpm)).TrackId);
        Assert.Single(_db.Query());
    }

    [Fact]
    public async Task Song_whose_album_rpm_corrected_is_matched_not_imported_again()
    {
        var existing = Existing("One!", "Record (Deluxe Edition)");
        var library = Library(SourceKind.MusicBee, Local("s1", "Record", "One"));

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(existing.Id, Assert.Single(Record(library).Rows(MigrationTrackState.AlreadyInRpm)).TrackId);
    }

    [Fact]
    public async Task Same_title_by_another_artist_on_another_album_is_not_matched()
    {
        Existing("Intro", "Elsewhere", artist: "Other Act");
        var library = Library(SourceKind.MusicBee, Local("s1", "Record", "Intro"));

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(1, Record(library).Counts().Imported);
        Assert.Equal(2, _db.Query().Count);
    }

    [Fact]
    public async Task The_library_hears_of_the_new_tracks_at_most_every_few_seconds_and_at_the_end()
    {
        var tracks = Enumerable.Range(0, 6).Select(i => Local($"m{i}", $"Album {i}", $"Song {i}", 1, seed: i)).ToArray();
        var library = Library(SourceKind.MusicBee, tracks);

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        // The clock does not move, so after the first album only the last notice is due.
        Assert.Equal([1, 6], _rowsAtNotice);
    }

    [Fact]
    public async Task Missing_file_is_reported_not_retried()
    {
        var gone = Local("s1", "Record", "One", write: false);
        var library = Library(SourceKind.MusicBee, gone);

        var end = await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        var row = Assert.Single(Record(library).Rows(MigrationTrackState.NotImported));
        Assert.Equal(MigrationReason.FileNotFound, row.Reason);
        Assert.Equal(((LocalFile)gone.File).Path, row.Detail);
        Assert.Empty(Record(library).Due(_clock + TimeSpan.FromDays(1).Ticks, 10));
    }

    [Fact]
    public async Task Same_file_under_two_ids_is_filed_once()
    {
        var one = Local("s1", "Record", "One", seed: 1);
        var library = Library(SourceKind.MusicBee, one, one with { SourceId = "s1-again" });

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Single(_db.Query());
        Assert.Equal(new MigrationCounts(2, 1, 1, 0, 0), Record(library).Counts());
    }

    [Fact]
    public async Task A_file_inside_the_library_gets_its_plays_at_once_and_keeps_its_own_tags()
    {
        var inside = Path.Combine(_root, "Band", "Record", "02 Two.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        File.WriteAllBytes(inside, TestAudio.Wav(1, 5));   // no tags, no rpm id
        var library = Library(SourceKind.MusicBee,
            new SourceTrack("s1", new LocalFile(inside), "Two", "Band", "Record", "Band", 2, 1, 0, "", 1, 16_044, 0, false, 7, Y2021, null));

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        var row = Assert.Single(_db.Query());
        Assert.False(string.IsNullOrEmpty(row.RpmId));
        Assert.Equal(7, row.Plays);
        // The row says what the file says. The other app's tags are not written into its file, and a row
        // that had them would lose them at the next library scan.
        Assert.True(string.IsNullOrEmpty(row.Title));
    }

    [Fact]
    public async Task A_file_inside_the_library_is_taken_where_it_is()
    {
        var inside = Path.Combine(_root, "Band", "Record", "01 One.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(inside)!);
        File.WriteAllBytes(inside, TestAudio.Wav(1, 4));
        var library = Library(SourceKind.MusicBee,
            new SourceTrack("s1", new LocalFile(inside), "One", "Band", "Record", "Band", 1, 1, 0, "", 1, 16_044, 4, false, 0, null, null));

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        var row = Assert.Single(_db.Query());
        Assert.Equal("Band/Record/01 One.wav", row.RelativePath.Replace('\\', '/'));
        Assert.Equal(4, row.Rating);
        Assert.Single(Directory.GetFiles(_root, "*.wav", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Restart_continues_where_it_stopped()
    {
        var library = Library(SourceKind.MusicBee,
            Local("s1", "Record", "One", 1, seed: 1), Local("s2", "Record", "Two", 2, seed: 2), Local("s3", "Record", "Three", 3, seed: 3));
        using var stop = new CancellationTokenSource();
        var stopper = new SyncProgress(p => { if (p.Counts.Imported >= 1) stop.Cancel(); });

        var first = await Run(library, MigrationDestination.ThisComputer).RunAsync(stopper, stop.Token);
        var second = await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Paused, first);
        Assert.Equal(RunEnd.Finished, second);
        Assert.Equal(3, _db.Query().Count);
        Assert.Equal(new MigrationCounts(3, 3, 0, 0, 0), Record(library).Counts());
    }

    [Fact]
    public async Task Second_run_imports_only_new_tracks()
    {
        var one = Local("s1", "Record", "One", 1, seed: 1, plays: 10);
        await Run(Library(SourceKind.MusicBee, one), MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        var two = Local("s2", "Record", "Two", 2, seed: 2);
        var library = Library(SourceKind.MusicBee, one with { Plays = 12 }, two);
        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(2, _db.Query().Count);
        Assert.Equal(new MigrationCounts(2, 2, 0, 0, 0), Record(library).Counts());
        // The source's current total replaces the first import's, on the source's own device.
        Assert.Equal(12, Row("One").Plays);
    }

    [Fact]
    public async Task Finished_run_adds_the_playlists_and_closes_the_record()
    {
        var one = Local("s1", "Record", "One", 1, seed: 1);
        var two = Local("s2", "Record", "Two", 2, seed: 2);
        var library = Library(SourceKind.MusicBee, one, two) with
        {
            Playlists = [new SourcePlaylist("p1", "Mix", [], false, ["s2", "s1"], [])],
        };
        var run = Run(library, MigrationDestination.ThisComputer);
        var stages = new List<MigrationStage>();

        var end = await run.RunAsync(new SyncProgress(p => stages.Add(p.Stage)), CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(new PlaylistOutcome("Mix", 2, 0, false, false), Assert.Single(run.Playlists));
        Assert.Contains(MigrationStage.Playlists, stages);
        Assert.Equal(MigrationStage.Finishing, stages[^1]);
        Assert.Empty(_db.UnfinishedMigrations());
        Assert.Empty(_cloud.PlaylistsAdded);   // this computer: playlists stay here, as any playlist made in rpm
    }

    [Fact]
    public async Task Cloud_only_import_puts_its_playlists_in_the_cloud()
    {
        var server = new FakeServer();
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"), Remote("j2", "Record", "Two", 2)) with
        {
            Playlists = [new SourcePlaylist("p1", "Mix", [], false, ["j2", "j1"], [])],
        };
        foreach (var t in library.Tracks) server.Add(t);
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.FromMilliseconds(5));

        var end = await Run(library, MigrationDestination.CloudOnly, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        var mix = _db.GetPlaylistNodes().Single(n => n.Name == "Mix" && n.Kind == PlaylistNodeKind.Playlist);
        Assert.Equal([mix.Id], _cloud.PlaylistsAdded);
    }

    [Fact]
    public async Task Paused_run_leaves_the_record_open()
    {
        var library = Library(SourceKind.MusicBee, Local("s1", "Record", "One", 1, seed: 1));
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, stop.Token);

        Assert.Single(_db.UnfinishedMigrations());
    }

    // ── media servers ──

    [Fact]
    public async Task Server_401_pauses_and_keeps_tracks_pending()
    {
        var server = new FakeServer { Expired = true };
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"));
        server.Add(library.Tracks[0]);

        var end = await Run(library, MigrationDestination.ThisComputer, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.SignInExpired, end);
        Assert.Equal(MigrationTrackState.Found, Assert.Single(Record(library).Due(_clock, 10)).State);
    }

    [Fact]
    public async Task Server_track_to_this_computer_is_filed_and_the_staged_copy_is_gone()
    {
        var server = new FakeServer();
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One", plays: 3));
        server.Add(library.Tracks[0]);

        await Run(library, MigrationDestination.ThisComputer, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(3, Row("One").Plays);
        Assert.Empty(Directory.Exists(_staging) ? Directory.GetFiles(_staging) : []);
        Assert.Single(Directory.GetFiles(_root, "*.wav", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task An_unexpected_error_ends_the_run_as_failed_and_keeps_the_error()
    {
        var server = new FakeServer { Breaks = true };
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"));
        server.Add(library.Tracks[0]);
        var run = Run(library, MigrationDestination.ThisComputer, server);

        var end = await run.RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Failed, end);
        Assert.IsType<InvalidOperationException>(run.Failure);
        Assert.Equal(MigrationTrackState.Found, Assert.Single(Record(library).Due(_clock, 10)).State);
    }

    [Fact]
    public async Task Partial_download_is_downloaded_again()
    {
        var server = new FakeServer { ShortOnce = true };
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"));
        server.Add(library.Tracks[0]);
        Directory.CreateDirectory(_staging);
        File.WriteAllBytes(Path.Combine(_staging, "leftover.wav.part"), [1, 2, 3]);

        var end = await Run(library, MigrationDestination.ThisComputer, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(2, server.Opens);
        Assert.Equal(1, Record(library).Counts().Imported);
        Assert.Empty(Directory.GetFiles(_staging));
    }

    [Fact]
    public async Task A_source_date_before_1970_or_after_now_is_not_used()
    {
        var library = Library(SourceKind.MusicBee,
            Local("s1", "Record", "One", 1, seed: 1, added: new DateTimeOffset(1950, 1, 1, 0, 0, 0, TimeSpan.Zero)),
            Local("s2", "Record", "Two", 2, seed: 2, added: DateTimeOffset.UtcNow.AddYears(50)));

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        // The server refuses an upload with such a date, and the track would never reach the cloud.
        Assert.All(_db.Query(), row => Assert.InRange(row.AddedUtcTicks, new DateTime(1970, 1, 2).Ticks, DateTime.UtcNow.AddMinutes(1).Ticks));
    }

    [Fact]
    public async Task A_track_uploaded_during_the_run_gets_its_date_added_in_the_cloud_at_the_end()
    {
        // Cloud on for the whole library: the upload can take a newly filed track before its earlier date
        // is set. The run sends the dates of the tracks the cloud holds when it finishes.
        var library = Library(SourceKind.MusicBee, Local("s1", "Record", "One", added: Y2015));
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.Zero, everything: true);
        var run = Run(library, MigrationDestination.ThisComputer);

        await run.RunAsync(Quiet, CancellationToken.None);
        var rpmId = Row("One").RpmId!;
        for (var i = 0; i < 200 && Row("One").CloudState != CloudState.Synced; i++)
            await Task.Delay(5);
        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Contains((rpmId, Y2015.ToUnixTimeSeconds()), _cloud.Added);
    }

    [Fact]
    public async Task Cloud_only_deletes_only_after_synced()
    {
        var server = new FakeServer();
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"), Remote("j2", "Record", "Two", 2));
        foreach (var t in library.Tracks) server.Add(t);
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.FromMilliseconds(20));

        var end = await Run(library, MigrationDestination.CloudOnly, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(new MigrationCounts(2, 2, 0, 0, 0), Record(library).Counts());
        Assert.All(_db.Query(), t => Assert.Equal(CloudState.CloudOnly, t.CloudState));
        Assert.Empty(Directory.GetFiles(_root, "*.wav", SearchOption.AllDirectories));
        Assert.Equal(0, uploads.DeletedBeforeSynced);
        Assert.True(_cloud.UploadRequests > 0);
    }

    [Fact]
    public async Task Cloud_only_never_holds_more_files_than_it_may()
    {
        var server = new FakeServer();
        var tracks = Enumerable.Range(1, 8).Select(i => Remote($"j{i}", "Record", $"Song {i}", (uint)i)).ToArray();
        var library = Library(SourceKind.Jellyfin, tracks);
        foreach (var t in tracks) server.Add(t);
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.FromMilliseconds(30), staging: _staging);

        await Run(library, MigrationDestination.CloudOnly, server, staged: 2).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(8, Record(library).Counts().Imported);
        Assert.InRange(uploads.MostFilesSeen, 1, 6);   // two waiting for the cloud, four from the server
    }

    [Theory]
    [InlineData(MigrationRun.Reserve - 1)]
    [InlineData(null)]
    public async Task Cloud_only_on_a_full_disk_holds_three_files_and_downloads_one_at_a_time(long? free)
    {
        var server = new FakeServer { Takes = TimeSpan.FromMilliseconds(5) };
        var tracks = Enumerable.Range(1, 8).Select(i => Remote($"j{i}", "Record", $"Song {i}", (uint)i)).ToArray();
        var library = Library(SourceKind.Jellyfin, tracks);
        foreach (var t in tracks) server.Add(t);
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.FromMilliseconds(30), staging: _staging);

        await Run(library, MigrationDestination.CloudOnly, server, free: free).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(8, Record(library).Counts().Imported);
        Assert.InRange(uploads.MostFilesSeen, 1, 4);   // three waiting for the cloud, one being downloaded
        Assert.Equal(1, server.MostAtOnce);
    }

    // ── files that download ahead ──

    [Fact]
    public async Task Files_download_four_at_a_time_across_albums_and_are_filed_in_order()
    {
        var server = new FakeServer { Takes = TimeSpan.FromMilliseconds(40) };
        var tracks = Enumerable.Range(1, 12).Select(i => Remote($"j{i:00}", $"Record {(i + 1) / 2}", $"Song {i:00}", (uint)i)).ToArray();
        var library = Library(SourceKind.Jellyfin, tracks);
        foreach (var t in tracks) server.Add(t);
        // The first of each four is the slowest, so the others are ready before it.
        server.Slow = key => int.Parse(key[1..]) % 4 == 1;

        var end = await Run(library, MigrationDestination.ThisComputer, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(4, server.MostAtOnce);
        Assert.Equal(12, server.Opens);
        Assert.Equal(tracks.Select(t => t.Title), _db.Query().OrderBy(t => t.Id).Select(t => t.Title));
        Assert.Empty(Directory.GetFiles(_staging));
    }

    [Fact]
    public async Task The_same_song_under_two_ids_downloaded_at_the_same_time_is_filed_once()
    {
        var server = new FakeServer { Takes = TimeSpan.FromMilliseconds(20) };
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"), Remote("j2", "Record", "One"));
        foreach (var t in library.Tracks) server.Add(t);

        await Run(library, MigrationDestination.ThisComputer, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(2, server.MostAtOnce);
        Assert.Single(_db.Query());
        Assert.Equal(new MigrationCounts(2, 1, 1, 0, 0), Record(library).Counts());
        Assert.Empty(Directory.GetFiles(_staging));
    }

    [Fact]
    public async Task Files_ahead_that_got_no_answer_cost_one_wait_together()
    {
        // The first four downloads find no server. It is back for the fifth.
        var server = new FakeServer { Unreachable = 4 };
        var tracks = Enumerable.Range(1, 6).Select(i => Remote($"j{i}", "Record", $"Song {i}", (uint)i)).ToArray();
        var library = Library(SourceKind.Jellyfin, tracks);
        foreach (var t in tracks) server.Add(t);
        var waits = 0;
        var before = _clock;

        var end = await Run(library, MigrationDestination.ThisComputer, server)
            .RunAsync(new SyncProgress(p => { if (p.Stage == MigrationStage.Waiting) waits++; }), CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(6, Record(library).Counts().Imported);
        Assert.Equal(1, waits);
        Assert.Equal(TimeSpan.FromSeconds(5).Ticks, _clock - before);
        Assert.Equal(10, server.Opens);
    }

    [Fact]
    public async Task A_sign_in_that_expires_on_a_file_ahead_stops_the_run_at_that_file()
    {
        var server = new FakeServer { ExpiredFor = key => key == "j3" };
        var tracks = Enumerable.Range(1, 6).Select(i => Remote($"j{i}", "Record", $"Song {i}", (uint)i)).ToArray();
        var library = Library(SourceKind.Jellyfin, tracks);
        foreach (var t in tracks) server.Add(t);

        var end = await Run(library, MigrationDestination.ThisComputer, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.SignInExpired, end);
        Assert.Equal(2, Record(library).Counts().Imported);
        Assert.Equal(["j3", "j4", "j5", "j6"], Record(library).Due(_clock, 10).Select(r => r.SourceId).Order());
        Assert.Empty(Directory.GetFiles(_staging));
    }

    [Fact]
    public async Task A_pause_stops_the_downloads_and_deletes_the_files_nobody_took()
    {
        // The first file never ends. The three after it are whole and wait for their turn.
        var server = new FakeServer { Never = key => key == "j1" };
        var tracks = Enumerable.Range(1, 6).Select(i => Remote($"j{i}", "Record", $"Song {i}", (uint)i)).ToArray();
        var library = Library(SourceKind.Jellyfin, tracks);
        foreach (var t in tracks) server.Add(t);
        using var stop = new CancellationTokenSource();

        var run = Run(library, MigrationDestination.ThisComputer, server).RunAsync(Quiet, stop.Token);
        for (var i = 0; i < 1000 && (!Directory.Exists(_staging) || Directory.GetFiles(_staging, "*.wav").Length < 3); i++)
            await Task.Delay(5);
        Assert.Equal(3, Directory.GetFiles(_staging, "*.wav").Length);
        await stop.CancelAsync();

        Assert.Equal(RunEnd.Paused, await run.WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(4, server.Opens);
        Assert.Empty(Directory.GetFiles(_staging));
        Assert.Equal(6, Record(library).Due(_clock, 10).Count);
    }

    [Fact]
    public async Task A_file_that_was_taken_is_not_downloaded_again_when_the_disk_has_room_later()
    {
        var server = new FakeServer();
        var tracks = Enumerable.Range(1, 6).Select(i => Remote($"j{i}", "Record", $"Song {i}", (uint)i)).ToArray();
        foreach (var t in tracks) server.Add(t);
        var room = false;
        await using (var downloads = new DownloadsAhead(server, _staging, tracks, 4, _ => room, CancellationToken.None))
        {
            foreach (var (track, i) in tracks.Select((t, i) => (t, i)))
            {
                room = i >= 3;   // no room for a file ahead while the first three are asked for
                var got = Assert.IsType<Download.Ready>(await downloads.TakeAsync(track, (RemoteFile)track.File));
                File.Delete(got.Path);
            }
        }

        Assert.Equal(6, server.Opens);
        Assert.Empty(Directory.GetFiles(_staging));
    }

    [Fact]
    public void The_free_space_is_that_of_the_folder_s_own_disk()
    {
        Assert.True(DiskRoom.FreeBytes(_root) > 0);
        Assert.Null(DiskRoom.FreeBytes(OperatingSystem.IsWindows() ? "1:\\nowhere" : Path.Combine(_root, "not", "there")));
        foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed && d.TotalSize > 0))
            Assert.InRange(DiskRoom.FreeBytes(drive.RootDirectory.FullName) ?? -1, 0, drive.TotalSize);
    }

    [Fact]
    public async Task Quota_full_takes_albums_whole()
    {
        var server = new FakeServer();
        var first = new[] { Remote("a1", "First", "One", 1), Remote("a2", "First", "Two", 2) };
        var second = new[] { Remote("b1", "Second", "One", 1), Remote("b2", "Second", "Two", 2) };
        var library = Library(SourceKind.Jellyfin, [.. first, .. second]);
        foreach (var t in library.Tracks) server.Add(t);
        _cloud.Quota = (Used: 0, Quota: first.Sum(t => t.SizeBytes) + 10, Unlimited: false);
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.FromMilliseconds(5), onSynced: size => _cloud.Quota = _cloud.Quota with { Used = _cloud.Quota.Used + size });

        var end = await Run(library, MigrationDestination.CloudOnly, server).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.CloudFull, end);
        var record = Record(library);
        Assert.Equal(2, record.Counts().Imported);
        Assert.Equal(["b1", "b2"], record.Due(_clock, 10).Select(r => r.SourceId));
    }

    [Fact]
    public async Task Cloud_only_upload_refused_for_good_is_not_imported_and_its_copy_is_removed()
    {
        var server = new FakeServer();
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"));
        server.Add(library.Tracks[0]);
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.FromMilliseconds(5), refuse: true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var end = await Run(library, MigrationDestination.CloudOnly, server).RunAsync(Quiet, limit.Token);

        Assert.Equal(RunEnd.Finished, end);
        var row = Assert.Single(Record(library).Rows(MigrationTrackState.NotImported));
        Assert.Equal(MigrationReason.UploadFailed, row.Reason);
        Assert.Equal("Not a format the cloud takes", row.Detail);
        Assert.Empty(_db.Query());
        Assert.Empty(Directory.GetFiles(_root, "*.wav", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task Cloud_only_stops_when_the_cloud_cannot_take_the_waiting_files()
    {
        var server = new FakeServer();
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"), Remote("j2", "Record", "Two", 2));
        foreach (var t in library.Tracks) server.Add(t);
        _cloud.Uploads = CloudUploads.Full;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var end = await Run(library, MigrationDestination.CloudOnly, server).RunAsync(Quiet, limit.Token);

        Assert.Equal(RunEnd.CloudFull, end);
    }

    [Fact]
    public async Task Cloud_only_stops_when_uploads_are_off()
    {
        var server = new FakeServer();
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"));
        server.Add(library.Tracks[0]);
        _cloud.Uploads = CloudUploads.Off;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var end = await Run(library, MigrationDestination.CloudOnly, server).RunAsync(Quiet, limit.Token);

        Assert.Equal(RunEnd.CloudOff, end);
        Assert.Equal(MigrationTrackState.Downloaded, Assert.Single(Record(library).Due(_clock, 10)).State);
    }

    [Fact]
    public async Task Unreadable_quota_is_waited_out_not_read_as_full()
    {
        var server = new FakeServer();
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"));
        server.Add(library.Tracks[0]);
        _cloud.Quota = (0, 1_000_000_000, false);
        _cloud.QuotaFailures = 3;
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.FromMilliseconds(5));
        var stages = new List<MigrationStage>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var end = await Run(library, MigrationDestination.CloudOnly, server)
            .RunAsync(new SyncProgress(p => { lock (stages) stages.Add(p.Stage); }), limit.Token);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(1, Record(library).Counts().Imported);
        Assert.Contains(MigrationStage.Waiting, stages);
    }

    [Fact]
    public async Task Unreachable_server_is_waited_for_without_using_attempts()
    {
        var server = new FakeServer { Unreachable = CloudRetrySchedule.MaxAttempts + 3 };
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"));
        server.Add(library.Tracks[0]);
        var stages = new List<MigrationStage>();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));

        var end = await Run(library, MigrationDestination.ThisComputer, server)
            .RunAsync(new SyncProgress(p => { lock (stages) stages.Add(p.Stage); }), limit.Token);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(1, Record(library).Counts().Imported);
        Assert.Contains(MigrationStage.Waiting, stages);
    }

    [Fact]
    public async Task New_run_tries_the_tracks_that_failed_before()
    {
        var track = Local("m1", "Record", "One", write: false);
        var library = Library(SourceKind.MusicBee, track);
        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);
        Assert.Equal(1, Record(library).Counts().NotImported);

        Local("m1", "Record", "One");   // the file is back
        var end = await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(new MigrationCounts(1, 1, 0, 0, 0), Record(library).Counts());
    }

    [Fact]
    public async Task Track_removed_from_rpm_during_the_import_is_not_brought_back()
    {
        var library = Library(SourceKind.MusicBee, Local("m1", "Record", "One"));
        var record = Record(library);
        record.AddFound(["m1"]);
        record.Note("m1", MigrationTrackState.NotImported, reason: MigrationReason.Removed);

        await Run(library, MigrationDestination.ThisComputer).RunAsync(Quiet, CancellationToken.None);

        Assert.Equal(MigrationReason.Removed, Assert.Single(Record(library).Rows(MigrationTrackState.NotImported)).Reason);
        Assert.Empty(_db.Query());
    }

    // ── what the progress shows ──

    [Fact]
    public async Task The_album_card_lists_the_album_in_track_order_with_each_track_where_it_is()
    {
        Existing("Three", "Record");
        var library = Library(SourceKind.MusicBee,
            Local("s3", "Record", "Three", 3, seed: 3) with { Year = 1998 },
            Local("s1", "Record", "One", 1, seed: 1) with { Year = 1998 },
            Local("s2", "Record", "Two", 2, write: false) with { Year = 1998 });
        var reports = new List<MigrationProgress>();

        await Run(library, MigrationDestination.ThisComputer).RunAsync(new SyncProgress(reports.Add), CancellationToken.None);

        var first = reports.First(p => p.Album is not null).Album!;
        Assert.Equal(("Record", "Band", 1998), (first.Title, first.Artist, first.Year));
        Assert.Equal([(1, "One", AlbumTrackState.Working), (2, "Two", AlbumTrackState.Waiting), (3, "Three", AlbumTrackState.Waiting)],
            first.Tracks.Select(t => (t.Number, t.Title, t.State)));
        Assert.All(first.Tracks, t => Assert.Equal(16_044, t.Bytes));
        // The track in the middle fails; the album goes on, and the card says which one is not in rpm.
        var last = reports.Last(p => p.Stage == MigrationStage.Tracks).Album!;
        Assert.Equal([AlbumTrackState.Done, AlbumTrackState.NotImported, AlbumTrackState.AlreadyInRpm], last.Tracks.Select(t => t.State));
    }

    [Fact]
    public async Task A_track_without_an_album_has_a_card_of_its_own()
    {
        var library = Library(SourceKind.MusicBee, Local("s1", "", "One", 1, seed: 1), Local("s2", "", "Two", 2, seed: 2));
        var reports = new List<MigrationProgress>();

        await Run(library, MigrationDestination.ThisComputer).RunAsync(new SyncProgress(reports.Add), CancellationToken.None);

        var cards = reports.Where(p => p.Album is not null).Select(p => p.Album!).ToList();
        Assert.All(cards, card => Assert.Single(card.Tracks));
        Assert.Equal(["One", "Two"], cards.Select(c => c.Title).Distinct());
    }

    [Fact]
    public async Task A_cloud_only_track_that_waits_for_the_upload_is_done_on_the_card_and_has_landed()
    {
        var server = new FakeServer();
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"));
        server.Add(library.Tracks[0]);
        var reports = new List<MigrationProgress>();
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.FromMilliseconds(200));

        await Run(library, MigrationDestination.CloudOnly, server).RunAsync(new SyncProgress(reports.Add), CancellationToken.None);

        // The first report after the download, while the file still waits for the cloud.
        var waiting = reports.First(p => p.Album?.Tracks[0].State == AlbumTrackState.Done);
        Assert.Equal(0, waiting.Counts.Imported);
        Assert.Equal("Record", Assert.Single(waiting.Landed).Title);
    }

    [Fact]
    public async Task Albums_that_land_are_listed_newest_first_with_their_folder()
    {
        var library = Library(SourceKind.MusicBee,
            Local("a1", "First", "One", seed: 1), Local("b1", "Second", "Two", seed: 2),
            Local("c1", "Gone", "Three", write: false), Local("d1", "", "Loose", seed: 4));
        var reports = new List<MigrationProgress>();

        await Run(library, MigrationDestination.ThisComputer).RunAsync(new SyncProgress(reports.Add), CancellationToken.None);

        var landed = reports[^1].Landed;
        // An album with nothing in rpm has not landed, and a track without an album is on no album.
        Assert.Equal(["Second", "First"], landed.Select(a => a.Title));
        Assert.Equal("Band", landed[0].Artist);
        Assert.Equal(Row("Two").Folder, landed[0].Folder);
    }

    [Fact]
    public async Task A_continued_run_starts_with_the_albums_already_in_rpm()
    {
        var library = Library(SourceKind.MusicBee,
            Local("a1", "First", "One", seed: 1), Local("b1", "Second", "Two", seed: 2), Local("c1", "Third", "Three", seed: 3));
        using var stop = new CancellationTokenSource();
        var stopper = new SyncProgress(p => { if (p.Counts.Imported >= 1) stop.Cancel(); });
        await Run(library, MigrationDestination.ThisComputer).RunAsync(stopper, stop.Token);
        var reports = new List<MigrationProgress>();

        await Run(library, MigrationDestination.ThisComputer).RunAsync(new SyncProgress(reports.Add), CancellationToken.None);

        Assert.Equal(["First"], reports[0].Landed.Select(a => a.Title));
        Assert.Equal(["Third", "Second", "First"], reports[^1].Landed.Select(a => a.Title));
    }

    [Fact]
    public async Task An_album_whose_only_track_the_cloud_refuses_leaves_the_landed_albums()
    {
        var server = new FakeServer();
        var library = Library(SourceKind.Jellyfin, Remote("j1", "Record", "One"), Remote("k1", "Other", "Two"));
        foreach (var t in library.Tracks) server.Add(t);
        using var uploads = new FakeUploader(_db, _root, delay: TimeSpan.FromMilliseconds(5), refuse: true);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var reports = new List<MigrationProgress>();

        await Run(library, MigrationDestination.CloudOnly, server).RunAsync(new SyncProgress(reports.Add), limit.Token);

        Assert.Contains(reports, p => p.Landed.Any(a => a.Title == "Record"));
        Assert.Empty(reports[^1].Landed);
    }

    [Fact]
    public async Task At_most_48_albums_are_listed()
    {
        var library = Library(SourceKind.MusicBee, [.. Enumerable.Range(0, 50).Select(i => Local($"s{i}", $"Album {i}", "One", seed: i))]);
        var reports = new List<MigrationProgress>();

        var run = Run(library, MigrationDestination.ThisComputer);
        await run.RunAsync(new SyncProgress(reports.Add), CancellationToken.None);

        Assert.Equal(48, reports[^1].Landed.Count);
        Assert.Equal("Album 49", reports[^1].Landed[0].Title);
        Assert.Equal(reports[^1].Landed, run.Landed);
    }

    // ── fakes ──

    internal sealed class SyncProgress(Action<MigrationProgress> report) : IProgress<MigrationProgress>
    {
        public void Report(MigrationProgress value) => report(value);
    }

    internal sealed class FakeCloud : IMigrationCloud
    {
        public (long Used, long Quota, bool Unlimited) Quota { get; set; } = (0, 0, true);
        public int QuotaFailures { get; set; }
        public CloudUploads Uploads { get; set; } = CloudUploads.Ready;
        public int UploadRequests;
        public List<(string RpmId, long AddedAtUnix)> Added { get; } = [];
        public bool SignedIn => true;
        public Task<(long Used, long Quota, bool Unlimited)?> QuotaAsync(CancellationToken ct) =>
            Task.FromResult<(long, long, bool)?>(QuotaFailures-- > 0 ? null : Quota);
        public CloudUploads CanUpload(long bytes) => Uploads;
        public List<long> PlaylistsAdded { get; } = [];
        public void AddPlaylist(long playlistNodeId) => PlaylistsAdded.Add(playlistNodeId);
        public Task PutTrackAddedAsync(IReadOnlyList<(string RpmId, long AddedAtUnix)> rows, CancellationToken ct)
        {
            lock (Added) Added.AddRange(rows);
            return Task.CompletedTask;
        }
        public void RequestUpload() => Interlocked.Increment(ref UploadRequests);
    }

    private sealed class FakeServer : IMediaServer
    {
        private readonly Dictionary<string, byte[]> _files = [];
        public bool Expired { get; init; }
        public bool ShortOnce { get; set; }
        /// <summary>How many opens get no answer at all, as when the server is switched off.</summary>
        public int Unreachable { get; set; }
        /// <summary>Every open throws an error nothing expects.</summary>
        public bool Breaks { get; init; }
        /// <summary>The files that a sign-in is refused for.</summary>
        public Func<string, bool> ExpiredFor { get; init; } = _ => false;
        /// <summary>The files that never arrive.</summary>
        public Func<string, bool> Never { get; init; } = _ => false;
        /// <summary>How long an open takes, and the files that take three times as long.</summary>
        public TimeSpan Takes { get; init; }
        public Func<string, bool> Slow { get; set; } = _ => false;
        public int MostAtOnce;
        public int Opens;
        private int _now;
        public SourceKind Kind => SourceKind.Jellyfin;
        public void Add(SourceTrack track) => _files[((RemoteFile)track.File).Key] = TestAudio.Wav(1, track.SourceId.GetHashCode() & 0xff);
        public Task<SourceLibrary> ReadAsync(IProgress<int> found, CancellationToken ct) => throw new NotSupportedException();
        public async Task<Stream> OpenAsync(RemoteFile file, CancellationToken ct)
        {
            lock (_files)
            {
                Opens++;
                if (Expired || ExpiredFor(file.Key)) throw new MediaServerSignInExpired();
                if (Unreachable-- > 0) throw new HttpRequestException("Connection refused", new System.Net.Sockets.SocketException(61));
                if (Breaks) throw new InvalidOperationException("Something nobody expected.");
                MostAtOnce = Math.Max(MostAtOnce, ++_now);
            }
            try
            {
                if (Never(file.Key)) await Task.Delay(Timeout.Infinite, ct);
                await Task.Delay(Slow(file.Key) ? 3 * Takes : Takes, ct);
            }
            finally
            {
                lock (_files) _now--;
            }
            lock (_files)
            {
                var bytes = _files[file.Key];
                if (ShortOnce)
                {
                    ShortOnce = false;
                    bytes = bytes[..(bytes.Length / 2)];
                }
                return new MemoryStream(bytes);
            }
        }
    }

    /// <summary>Stands in for the cloud upload workers: marks rows chosen for the cloud as uploaded after
    /// a short wait, and watches how many audio files are on disk at once.</summary>
    private sealed class FakeUploader : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _loop;
        public int MostFilesSeen;
        public int DeletedBeforeSynced;

        public FakeUploader(LibraryDatabase db, string root, TimeSpan delay, string? staging = null, Action<long>? onSynced = null, bool refuse = false, bool everything = false)
        {
            _loop = Task.Run(async () =>
            {
                var firstSeen = new Dictionary<long, DateTime>();
                while (!_stop.IsCancellationRequested)
                {
                    var files = Directory.GetFiles(root, "*.wav", SearchOption.AllDirectories).Length
                        + (staging is not null && Directory.Exists(staging) ? Directory.GetFiles(staging).Length : 0);
                    MostFilesSeen = Math.Max(MostFilesSeen, files);
                    foreach (var t in db.Query().Where(t => (everything || t.CloudSelected) && t.CloudState is CloudState.Local or CloudState.Queued))
                    {
                        if (!File.Exists(Path.Combine(root, t.RelativePath)))
                        {
                            DeletedBeforeSynced++;
                            continue;
                        }
                        if (!firstSeen.TryGetValue(t.Id, out var seen))
                            firstSeen[t.Id] = seen = DateTime.UtcNow;
                        if (DateTime.UtcNow - seen < delay)
                            continue;
                        if (refuse)
                        {
                            // The same refusal twice: final, as CloudRetrySchedule.AfterFailure rules.
                            db.MarkCloudAttemptFailed(t.Id, "Not a format the cloud takes", CloudRetrySchedule.NeverAgainTicks(DateTime.UtcNow));
                            db.MarkCloudAttemptFailed(t.Id, "Not a format the cloud takes", CloudRetrySchedule.NeverAgainTicks(DateTime.UtcNow));
                            continue;
                        }
                        db.SeedSynced(t.Id, "hash-" + t.Id, t.SizeBytes, 5);
                        onSynced?.Invoke(t.SizeBytes);
                    }
                    try { await Task.Delay(2, _stop.Token); } catch (OperationCanceledException) { }
                }
            });
        }

        public void Dispose()
        {
            _stop.Cancel();
            try { _loop.Wait(); } catch (AggregateException) { }
            _stop.Dispose();
        }
    }
}
