using Microsoft.Data.Sqlite;
using RPM.Core.Analysis;
using RPM.Core.Cloud;
using RPM.Core.Import;
using RPM.Core.Library;
using RPM.Core.Metadata;
using RPM.Core.Migration;
using RPM.Core.Models;

namespace RPM.Core.Tests;

/// <summary>
/// Files imported with "Keep files in their current location": filed where they are, with or without
/// tags. The row is keyed by the naming template and says where the file is; the guard keeps rpm from
/// moving or creating anything beside them; the album's pictures are in the key's folder in the library
/// folder; and the cloud copy carries what the library shows.
/// </summary>
public class KeptOutsideFilesTests : IDisposable
{
    private readonly string _top;
    private readonly string _root;
    private readonly string _outside;
    private readonly LibraryDatabase _db;

    public KeptOutsideFilesTests()
    {
        _top = Path.Combine(Path.GetTempPath(), $"rpmoutside-{Guid.NewGuid():N}");
        _root = Path.Combine(_top, "library");
        _outside = Path.Combine(_top, "music");
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_outside);
        _db = new LibraryDatabase(MirrorLocation.InFolder(_root));
    }

    public void Dispose()
    {
        _db.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_top, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private FilingRules Rules(OrganizeMode mode) =>
        new(NamingTemplate.ArtistAlbumNumberedTitle, mode, MergedDiscs: true, _root);

    /// <summary>A second of silence as a WAV file in <paramref name="folder"/>, and the tags the queue gave it.</summary>
    private TrackInfo Wav(string folder, string name, uint track, string album = "Album A", string artist = "Artist A")
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, name + ".wav");
        File.WriteAllBytes(path, TestAudio.Wav(1, (int)track));
        return new TrackInfo
        {
            FilePath = path, Extension = ".wav", Artist = artist, AlbumArtist = artist, Album = album,
            Title = name, TrackNumber = track, Source = MetadataSource.Manual,
        };
    }

    private Filed File1(TrackInfo track, OrganizeMode mode) =>
        Assert.Single(LibraryFiler.File(_db, [track], Rules(mode), [], null, (_, _) => { }, CancellationToken.None));

    // ── the database ──

    /// <summary>The kept-file columns are behind version step 69, so a build that does not know them
    /// refuses the library instead of removing its kept rows. A library at 68 gets them on open.</summary>
    [Fact]
    public void A_library_at_version_68_gets_the_kept_file_columns_and_says_69()
    {
        var path = MirrorLocation.InFolder(_root).DatabasePath;
        _db.Dispose();
        using (var raw = new SqliteConnection($"Data Source={path};Pooling=False"))
        {
            raw.Open();
            using var cmd = raw.CreateCommand();
            cmd.CommandText = """
                DROP INDEX idx_tracks_outside_path;
                ALTER TABLE tracks DROP COLUMN outside_path;
                ALTER TABLE tracks DROP COLUMN outside_tags;
                ALTER TABLE tracks DROP COLUMN outside_missing;
                PRAGMA user_version = 68;
                """;
            cmd.ExecuteNonQuery();
        }

        using (new LibraryDatabase(MirrorLocation.InFolder(_root)))
        {
        }

        using var check = new SqliteConnection($"Data Source={path};Pooling=False");
        check.Open();
        using var columns = check.CreateCommand();
        columns.CommandText =
            "SELECT COUNT(*) FROM pragma_table_info('tracks') WHERE name IN ('outside_path', 'outside_tags', 'outside_missing')";
        Assert.Equal(3L, Convert.ToInt64(columns.ExecuteScalar()));
        using var version = check.CreateCommand();
        version.CommandText = "PRAGMA user_version";
        Assert.Equal(69L, Convert.ToInt64(version.ExecuteScalar()));
    }

    // ── filing ──

    [Fact]
    public void Leave_files_the_track_where_it_is_and_writes_its_tags_and_id()
    {
        var one = Wav(_outside, "One", 1);

        var filed = File1(one, OrganizeMode.Leave);

        Assert.True(filed.Result.Success, filed.Result.Error);
        var row = _db.FindByRelativePath(filed.Row!.RelativePath)!;
        Assert.Equal(Path.GetFullPath(one.FilePath), row.OutsidePath);
        Assert.True(row.OutsideTags);
        Assert.Equal("Artist A/Album A/01 - One.wav", row.RelativePath);
        Assert.False(File.Exists(LibraryFiles.InFolder(_root, row.RelativePath)));
        var tags = TagReader.Read(one.FilePath);
        Assert.Equal(row.RpmId, tags.RpmId);
        Assert.Equal("One", tags.Title);
    }

    [Fact]
    public void LeaveUntagged_writes_nothing_into_the_file_and_keeps_the_tags_in_the_row()
    {
        var one = Wav(_outside, "One", 1);
        var before = File.ReadAllBytes(one.FilePath);

        var filed = File1(one, OrganizeMode.LeaveUntagged);

        Assert.True(filed.Result.Success, filed.Result.Error);
        var row = _db.FindByRelativePath(filed.Row!.RelativePath)!;
        Assert.False(row.OutsideTags);
        Assert.True(row.KeepsEditsInRow);
        Assert.Equal(("One", "Album A"), (row.Title, row.Album));
        Assert.False(string.IsNullOrEmpty(row.RpmId));
        Assert.Equal(before, File.ReadAllBytes(one.FilePath));
    }

    [Fact]
    public void A_kept_file_is_guarded_after_filing()
    {
        var tagged = Wav(Path.Combine(_outside, "a"), "One", 1);
        var untagged = Wav(Path.Combine(_outside, "b"), "Two", 2);

        File1(tagged, OrganizeMode.Leave);
        File1(untagged, OrganizeMode.LeaveUntagged);

        // Nothing is created, moved or split beside either file.
        Assert.True(KeptFiles.Fixes(tagged.FilePath));
        Assert.True(KeptFiles.Fixes(untagged.FilePath));
        Assert.True(KeptFiles.Fixes(Path.Combine(_outside, "a", "new.wav")));
        // Tags go into the tagged file only.
        Assert.False(KeptFiles.Covers(tagged.FilePath));
        Assert.True(KeptFiles.Covers(untagged.FilePath));
        // The person may still move either to the trash.
        Assert.False(KeptFiles.DeclinesTrash(tagged.FilePath));
        Assert.False(KeptFiles.DeclinesTrash(untagged.FilePath));
    }

    [Fact]
    public void A_folder_takes_tags_only_when_every_file_in_it_does()
    {
        var folder = Path.Combine(_outside, "mixed");
        KeptFiles.HoldOutside(_db, [(Path.Combine(folder, "a.wav"), true), (Path.Combine(folder, "b.wav"), false)]);

        Assert.False(KeptFiles.OutsideTagsAt(folder));
        Assert.False(KeptFiles.Covers(Path.Combine(folder, "a.wav")));
        Assert.True(KeptFiles.Covers(Path.Combine(folder, "b.wav")));
        Assert.Null(KeptFiles.OutsideTagsAt(Path.Combine(_outside, "elsewhere")));
    }

    /// <summary>A library's outside folders are released when its database is disposed, so a library opened
    /// after it is not ruled by them. Its files registered without tags are still never written.</summary>
    [Fact]
    public void A_closed_librarys_folders_are_released_and_its_untagged_files_stay_guarded()
    {
        var otherRoot = Path.Combine(_top, "other");
        Directory.CreateDirectory(otherRoot);
        var other = new LibraryDatabase(MirrorLocation.InFolder(otherRoot));
        var folder = Path.Combine(_outside, "closed");
        var shared = Path.Combine(_outside, "shared");
        try
        {
            KeptFiles.HoldOutside(other, [(Path.Combine(folder, "a.wav"), false), (Path.Combine(shared, "b.wav"), false)]);
            KeptFiles.HoldOutside(_db, [(Path.Combine(shared, "c.wav"), true)]);
            Assert.False(KeptFiles.OutsideTagsAt(folder));
            Assert.False(KeptFiles.OutsideTagsAt(shared));
        }
        finally
        {
            other.Dispose();
        }

        Assert.Null(KeptFiles.OutsideTagsAt(folder));
        Assert.True(KeptFiles.OutsideTagsAt(shared));
        Assert.True(KeptFiles.Covers(Path.Combine(folder, "a.wav")));
    }

    [Fact]
    public void A_move_of_a_file_in_a_kept_folder_leaves_it_where_it_is()
    {
        var one = Wav(_outside, "One", 1);
        File1(one, OrganizeMode.Leave);

        // The queue's setting changed to Move since. A file in a folder rpm keeps is still not moved.
        var two = Wav(_outside, "Two", 2);
        var filed = File1(two, OrganizeMode.Move);

        Assert.True(filed.Result.Success, filed.Result.Error);
        Assert.True(File.Exists(two.FilePath));
        Assert.Equal(Path.GetFullPath(two.FilePath), _db.FindByRelativePath(filed.Row!.RelativePath)!.OutsidePath);
    }

    [Fact]
    public void Leave_of_a_file_inside_the_library_folder_files_it_as_a_library_file()
    {
        var one = Wav(Path.Combine(_root, "loose"), "One", 1);

        var filed = File1(one, OrganizeMode.Leave);

        Assert.True(filed.Result.Success, filed.Result.Error);
        var row = _db.FindByRelativePath(filed.Row!.RelativePath)!;
        Assert.False(row.IsOutside);
        Assert.True(File.Exists(LibraryFiles.InFolder(_root, row.RelativePath)));
    }

    // ── where things are ──

    [Fact]
    public void A_kept_file_is_found_by_its_key_and_its_key_by_the_file()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.LeaveUntagged).Row!.RelativePath;
        var row = _db.FindByRelativePath(key)!;

        Assert.Equal(Path.GetFullPath(one.FilePath), _db.Files.PathOf(row));
        Assert.Equal(Path.GetFullPath(one.FilePath), _db.Files.PathOf(key));
        Assert.Equal(key, _db.Files.KeyOf(one.FilePath));
        Assert.Equal(row.Id, _db.Files.RowOf(one.FilePath)!.Id);
        Assert.Equal("Artist A/Album A", _db.Files.AlbumFolderOf(one.FilePath));
    }

    [Fact]
    public void The_album_pictures_of_a_kept_file_are_in_its_key_folder()
    {
        var one = Wav(_outside, "One", 1);
        File1(one, OrganizeMode.LeaveUntagged);
        var loose = Path.Combine(_top, "loose", "x.wav");

        Assert.Equal(Path.Combine(_root, "Artist A", "Album A"), _db.Files.PictureFolderOf(one.FilePath));
        Assert.Equal(Path.Combine(_root, "Artist B"), _db.Files.PictureFolderOf(Path.Combine(_root, "Artist B", "x.wav")));
        Assert.Equal(Path.GetDirectoryName(loose), _db.Files.PictureFolderOf(loose));
    }

    /// <summary>Two albums kept in one folder are two albums: each has its own key folder, and so its own
    /// pictures.</summary>
    [Fact]
    public void A_lookup_that_says_every_name_is_taken_stops_the_plan()
    {
        var track = new TrackInfo
        {
            FilePath = Path.Combine(_outside, "a.flac"),
            Extension = ".flac",
            AlbumArtist = "A",
            Album = "B",
            Title = "C",
            TrackNumber = 1,
        };
        Assert.Throws<InvalidOperationException>(() =>
            RenamePlanner.Plan([track], NamingTemplate.ArtistAlbumNumberedTitle, _root, _ => "/elsewhere/x.flac"));
    }

    [Fact]
    public void Two_albums_in_one_kept_folder_are_two_albums()
    {
        var a = Wav(_outside, "One", 1, album: "First");
        var b = Wav(_outside, "Two", 1, album: "Second");
        File1(a, OrganizeMode.LeaveUntagged);
        File1(b, OrganizeMode.LeaveUntagged);

        Assert.Equal("Artist A/First", _db.Files.AlbumFolderOf(a.FilePath));
        Assert.Equal("Artist A/Second", _db.Files.AlbumFolderOf(b.FilePath));
        Assert.NotEqual(_db.Files.PictureFolderOf(a.FilePath), _db.Files.PictureFolderOf(b.FilePath));
    }

    [Fact]
    public void The_cover_of_a_kept_file_is_read_from_its_picture_folder_first()
    {
        var one = Wav(_outside, "One", 1);
        File1(one, OrganizeMode.LeaveUntagged);
        var pictures = _db.Files.PictureFolderOf(one.FilePath)!;

        // The file's own folder has a picture of its own. Without one in the album folder, that is the cover.
        File.WriteAllBytes(Path.Combine(_outside, "cover.jpg"), [1, 2, 3]);
        Assert.Equal(new byte[] { 1, 2, 3 }, AlbumArt.ForFile(one.FilePath, pictures)!.Bytes);

        // The cover chosen in rpm is written into the album folder, and it comes first.
        Directory.CreateDirectory(pictures);
        File.WriteAllBytes(Path.Combine(pictures, "cover.jpg"), [7, 8, 9]);
        Assert.Equal(new byte[] { 7, 8, 9 }, AlbumArt.ForFile(one.FilePath, pictures)!.Bytes);
    }

    // ── remove from collection ──

    /// <summary>Only a kept file that is on this disk, and not in linked storage, can leave the library
    /// while its file stays. A library file would be added back by the next scan.</summary>
    [Fact]
    public void Only_a_kept_file_on_this_disk_can_be_removed_keeping_the_file()
    {
        var kept = File1(Wav(_outside, "One", 1), OrganizeMode.Leave).Row!;
        var library = File1(Wav(Path.Combine(_top, "in"), "Two", 2, album: "Album B"), OrganizeMode.Copy).Row!;

        Assert.True(DeletePlan.CanRemoveKeepingFile(kept));
        Assert.False(DeletePlan.CanRemoveKeepingFile(library));
        Assert.False(DeletePlan.CanRemoveKeepingFile(kept with { CloudState = CloudState.CloudOnly }));
        Assert.False(DeletePlan.CanRemoveKeepingFile(kept with { CloudProvider = "dropbox" }));
    }

    /// <summary>A kept file's row that is removed stays removed: the sync reads only kept files that have a
    /// row, and the file is left where it is.</summary>
    [Fact]
    public void A_removed_kept_row_does_not_come_back_and_its_file_stays()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;

        _db.RemoveMany([key]);
        LibrarySynchronizer.Sync(_db);

        // The lookup by key also finds a hidden row, which the library's own reads leave out.
        Assert.Null(_db.FindByRelativePath(key));
        Assert.Null(_db.Files.KeyOf(one.FilePath));
        Assert.True(File.Exists(one.FilePath));
    }

    // ── a kept file that is gone ──

    /// <summary>A kept file deleted from a connected drive takes its row with it, also when its folder is
    /// left empty. The temporary folder is on the system disk, which is always connected.</summary>
    [Fact]
    public void A_kept_file_deleted_from_a_connected_drive_loses_its_row()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;

        File.Delete(one.FilePath);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_outside));
        LibrarySynchronizer.Sync(_db);

        Assert.Null(_db.FindByRelativePath(key));
    }

    /// <summary>A kept folder that was moved or deleted is the same: its files are gone from a connected
    /// drive. rpm does not look for them somewhere else.</summary>
    [Fact]
    public void A_kept_file_whose_folder_was_moved_loses_its_row()
    {
        var folder = Path.Combine(_outside, "Album");
        var one = Wav(folder, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;

        Directory.Move(folder, Path.Combine(_outside, "Moved"));
        LibrarySynchronizer.Sync(_db);

        Assert.Null(_db.FindByRelativePath(key));
    }

    /// <summary>A kept file that rpm may not open counts as gone, as a missing one does: its row is removed and
    /// the file is not touched. macOS privacy protection is the usual case: rpm can see that the file is
    /// there, but not open it. Here a file mode stands in for it.</summary>
    [Fact]
    public void A_kept_file_rpm_may_not_open_loses_its_row()
    {
        if (OperatingSystem.IsWindows())
            return;   // The permission below is a Unix file mode.

        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;

        File.SetUnixFileMode(one.FilePath, UnixFileMode.None);
        try
        {
            LibrarySynchronizer.Sync(_db);
            Assert.Null(_db.FindByRelativePath(key));
            Assert.True(File.Exists(one.FilePath));
        }
        finally
        {
            File.SetUnixFileMode(one.FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>A folder whose first file is refused has each of its files asked, so every file rpm may not
    /// read loses its row.</summary>
    [Fact]
    public void Every_kept_file_rpm_may_not_open_in_a_folder_loses_its_row()
    {
        if (OperatingSystem.IsWindows())
            return;

        var one = Wav(_outside, "One", 1);
        var two = Wav(_outside, "Two", 2);
        var keyOne = File1(one, OrganizeMode.Leave).Row!.RelativePath;
        var keyTwo = File1(two, OrganizeMode.Leave).Row!.RelativePath;

        File.SetUnixFileMode(one.FilePath, UnixFileMode.None);
        File.SetUnixFileMode(two.FilePath, UnixFileMode.None);
        try
        {
            LibrarySynchronizer.Sync(_db);
            Assert.Null(_db.FindByRelativePath(keyOne));
            Assert.Null(_db.FindByRelativePath(keyTwo));
        }
        finally
        {
            File.SetUnixFileMode(one.FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.SetUnixFileMode(two.FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>The read check refuses a file rpm may not read and a file that is gone, and allows the rest.
    /// It reads nothing.</summary>
    [Fact]
    public void The_read_check_tells_a_refused_or_missing_file_from_a_readable_one()
    {
        var one = Wav(_outside, "One", 1).FilePath;
        Assert.True(Files.ReadAccess.Allowed(one));
        Assert.False(Files.ReadAccess.Allowed(Path.Combine(_outside, "Missing.wav")));
        Assert.False(Files.ReadAccess.Allowed(Path.Combine(_outside, "No folder", "Missing.wav")));
        if (OperatingSystem.IsWindows())
            return;

        File.SetUnixFileMode(one, UnixFileMode.None);
        try
        {
            Assert.False(Files.ReadAccess.Allowed(one));
        }
        finally
        {
            File.SetUnixFileMode(one, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    /// <summary>The same for a file in a folder that rpm may not open: rpm cannot see the file at all, and its
    /// drive is connected.</summary>
    [Fact]
    public void A_kept_file_in_a_folder_rpm_may_not_open_loses_its_row()
    {
        if (OperatingSystem.IsWindows())
            return;

        var folder = Path.Combine(_outside, "Locked");
        var one = Wav(folder, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;

        File.SetUnixFileMode(folder, UnixFileMode.None);
        try
        {
            LibrarySynchronizer.Sync(_db);
            Assert.Null(_db.FindByRelativePath(key));
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Assert.True(File.Exists(one.FilePath));
    }

    /// <summary>A kept file that rpm may not open, with a copy in the cloud, becomes cloud-only, and is
    /// on this computer again once rpm may open it.</summary>
    [Fact]
    public void A_backed_up_kept_file_rpm_may_not_open_plays_from_the_cloud()
    {
        if (OperatingSystem.IsWindows())
            return;

        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;
        _db.SetCloudState(_db.FindByRelativePath(key)!.Id, CloudState.Synced);

        File.SetUnixFileMode(one.FilePath, UnixFileMode.None);
        try
        {
            LibrarySynchronizer.Sync(_db);
            var row = _db.FindByRelativePath(key)!;
            Assert.Equal(CloudState.CloudOnly, row.CloudState);
            Assert.Equal("One", row.Title);
        }
        finally
        {
            File.SetUnixFileMode(one.FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        LibrarySynchronizer.Sync(_db);
        Assert.Equal(CloudState.Synced, _db.FindByRelativePath(key)!.CloudState);
    }

    /// <summary>The drive of a path on macOS or Linux, by the usual mount folders; anything else is on the
    /// system disk.</summary>
    [Theory]
    [InlineData("/Volumes/Music Drive/Artist/01.flac", "/Volumes/Music Drive")]
    [InlineData("/media/sam/usb/Artist/01.flac", "/media/sam/usb")]
    [InlineData("/run/media/sam/usb/01.flac", "/run/media/sam/usb")]
    [InlineData("/run/user/1000/gvfs/smb-share:server=nas,share=music/A/01.flac", "/run/user/1000/gvfs/smb-share:server=nas,share=music")]
    [InlineData("/mnt/nas/Music/01.flac", "/mnt/nas")]
    [InlineData("/Users/sam/Music/01.flac", "/")]
    [InlineData("/Volumes/01.flac", "/")]
    public void The_drive_of_a_path_is_its_mount_folder(string path, string root)
        => Assert.Equal(root, DriveRoots.UnixRootOf(path));

    /// <summary>A drive mounted at any folder is known by that folder: from the drives mounted now, and
    /// from the drives recorded while they held kept files. The longest one the path is in wins.</summary>
    [Fact]
    public void A_drive_is_known_by_where_it_was_mounted()
    {
        if (OperatingSystem.IsWindows())
            return;   // A drive is a drive letter or a share there.

        var mounted = new HashSet<string> { "/", "/data/music" };
        Assert.Equal("/data/music", DriveRoots.ToRecord("/data/music/A/01.flac", mounted));
        Assert.Null(DriveRoots.ToRecord("/Users/sam/Music/01.flac", mounted));

        Assert.Equal("/data/music", DriveRoots.RootOf("/data/music/A/01.flac", ["/data/music"], ["/"]));
        Assert.Equal("/", DriveRoots.RootOf("/data/musicals/01.flac", ["/data/music"], ["/"]));
        Assert.Equal("/Volumes/X", DriveRoots.RootOf("/Volumes/X/A/01.flac", [], ["/"]));
    }

    /// <summary>A mounted drive is connected while it can be listed, even empty. A recorded drive that is
    /// not mounted is not connected. Any other folder counts as a drive when it is there and holds
    /// something: a mount folder with nothing mounted on it is empty.</summary>
    [Fact]
    public void A_drive_is_connected_when_it_is_mounted_or_its_folder_holds_something()
    {
        var mount = Path.Combine(_top, "mount");
        var none = new HashSet<string>();
        var recorded = new HashSet<string> { mount };
        Assert.False(DriveRoots.IsConnected(mount, none, none));

        Directory.CreateDirectory(mount);
        Assert.False(DriveRoots.IsConnected(mount, none, none));
        Assert.True(DriveRoots.IsConnected(mount, recorded, recorded));

        File.WriteAllText(Path.Combine(mount, "a.txt"), "a");
        Assert.True(DriveRoots.IsConnected(mount, none, none));
        Assert.False(DriveRoots.IsConnected(mount, none, recorded));
    }

    /// <summary>A drive rpm may not list is there: it is connected, and its kept files that rpm may not open
    /// lose their rows.</summary>
    [Fact]
    public void A_drive_rpm_may_not_list_is_connected()
    {
        if (OperatingSystem.IsWindows())
            return;

        var mount = Path.Combine(_top, "refused");
        Directory.CreateDirectory(mount);
        var mounted = new HashSet<string> { mount };
        File.SetUnixFileMode(mount, UnixFileMode.None);
        try
        {
            Assert.True(DriveRoots.IsConnected(mount, mounted, mounted));
            Assert.True(DriveRoots.IsConnected(mount, new HashSet<string>(), new HashSet<string>()));
        }
        finally
        {
            File.SetUnixFileMode(mount, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>The drives of kept files are recorded in the library once each, and never the system
    /// disk.</summary>
    [Fact]
    public void The_drives_of_kept_files_are_recorded_once()
    {
        if (OperatingSystem.IsWindows())
            return;

        var mounted = new HashSet<string> { "/", "/data/music", "/data/more" };
        _db.RememberKeptDrives(["/data/music/A/01.flac", "/Users/sam/x.flac"], mounted);
        _db.RememberKeptDrives(["/data/music/B/02.flac", "/data/more/03.flac"], mounted);

        Assert.Equal(["/data/more", "/data/music"], _db.KeptDrives().Order(StringComparer.Ordinal));
    }

    /// <summary>A missing kept file on a drive that held kept files and is not mounted now is hidden, not
    /// removed, wherever that drive was mounted. Here the test folder stands in for a drive that was
    /// mounted at it.</summary>
    [Fact]
    public void A_missing_file_on_a_recorded_drive_that_is_not_mounted_is_hidden()
    {
        if (OperatingSystem.IsWindows())
            return;

        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;
        _db.RememberKeptDrives([one.FilePath], new HashSet<string> { "/", _outside });
        Assert.Contains(_outside, _db.KeptDrives());

        File.Delete(one.FilePath);
        LibrarySynchronizer.Sync(_db);

        Assert.True(_db.FindByRelativePath(key)!.OutsideMissing);
    }

    /// <summary>The sync's removal of a gone kept file is by key and file together. An edit can re-key the
    /// row after the sync read it, and another row can come to the key.</summary>
    [Fact]
    public void The_sync_removes_a_gone_kept_row_only_while_it_still_names_the_file()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;

        Assert.Equal(0, _db.RemoveOutsideStillAt([(key, Path.Combine(_outside, "Other.wav"))]));
        Assert.NotNull(_db.FindByRelativePath(key));

        Assert.Equal(1, _db.RemoveOutsideStillAt([(key, one.FilePath)]));
        Assert.Null(_db.FindByRelativePath(key));
    }

    /// <summary>A row hidden while its upload was still going is cloud-only once the upload has finished and
    /// the file is gone, and it is shown: it plays from the cloud.</summary>
    [Fact]
    public void A_hidden_kept_row_whose_upload_finished_is_shown_as_cloud_only()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;
        var id = _db.FindByRelativePath(key)!.Id;
        _db.SetOutsideMissing([id], missing: true);
        _db.SetCloudState(id, CloudState.Synced);

        File.Delete(one.FilePath);
        LibrarySynchronizer.Sync(_db);

        var row = _db.FindByRelativePath(key)!;
        Assert.Equal(CloudState.CloudOnly, row.CloudState);
        Assert.False(row.OutsideMissing);
    }

    // ── hidden kept rows ──

    /// <summary>Library settings counts the hidden kept rows and removes the ones it counted that are still
    /// hidden. A row with a cloud copy is never one of them. The files are not touched.</summary>
    [Fact]
    public void Hidden_kept_rows_are_removed_only_while_they_are_hidden()
    {
        var one = Wav(_outside, "One", 1);
        var a = _db.FindByRelativePath(File1(one, OrganizeMode.Leave).Row!.RelativePath)!;
        var b = _db.FindByRelativePath(File1(Wav(_outside, "Two", 2), OrganizeMode.Leave).Row!.RelativePath)!;
        var c = _db.FindByRelativePath(File1(Wav(_outside, "Three", 3), OrganizeMode.Leave).Row!.RelativePath)!;
        _db.SetOutsideMissing([a.Id, b.Id, c.Id], missing: true);
        _db.SetCloudState(c.Id, CloudState.Synced);

        var ids = _db.HiddenOutsideIds();
        Assert.Equal([a.Id, b.Id], ids.Order());

        // Found again between the count and the removal.
        _db.SetOutsideMissing([b.Id], missing: false);
        Assert.Equal(1, _db.RemoveHiddenOutside(ids));

        Assert.Null(_db.FindByRelativePath(a.RelativePath));
        Assert.NotNull(_db.FindByRelativePath(b.RelativePath));
        Assert.NotNull(_db.FindByRelativePath(c.RelativePath));
        Assert.True(File.Exists(one.FilePath));
    }

    // ── the guard lets go ──

    /// <summary>A folder stops being kept when the last kept file in it leaves the collection, not
    /// before.</summary>
    [Fact]
    public void A_folder_is_let_go_when_its_last_kept_row_is_removed()
    {
        var keyOne = File1(Wav(_outside, "One", 1), OrganizeMode.Leave).Row!.RelativePath;
        var keyTwo = File1(Wav(_outside, "Two", 2), OrganizeMode.Leave).Row!.RelativePath;
        var newFile = Path.Combine(_outside, "Three.wav");
        Assert.NotNull(KeptFiles.OutsideTagsAt(newFile));

        _db.RemoveMany([keyOne]);
        Assert.NotNull(KeptFiles.OutsideTagsAt(newFile));

        _db.RemoveMany([keyTwo]);
        Assert.Null(KeptFiles.OutsideTagsAt(newFile));
    }

    /// <summary>After its kept files left the collection, a file from that folder imported with Move is
    /// moved into the library folder. While the folder was still kept, it would have stayed where it
    /// is.</summary>
    [Fact]
    public void A_move_from_a_folder_that_was_let_go_moves_the_file()
    {
        var key = File1(Wav(_outside, "One", 1), OrganizeMode.Leave).Row!.RelativePath;
        _db.RemoveMany([key]);

        var two = Wav(_outside, "Two", 2);
        var filed = File1(two, OrganizeMode.Move);

        Assert.True(filed.Result.Success);
        Assert.False(filed.Row!.IsOutside);
        Assert.False(File.Exists(two.FilePath));
    }

    /// <summary>A file kept without tags stays protected from writes after its row is removed: a pass that
    /// read the row earlier may still be on its way to write it.</summary>
    [Fact]
    public void An_untagged_file_stays_protected_after_its_row_is_removed()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.LeaveUntagged).Row!.RelativePath;

        _db.RemoveMany([key]);

        Assert.True(KeptFiles.Covers(one.FilePath));
        Assert.Null(KeptFiles.OutsideTagsAt(Path.Combine(_outside, "Two.wav")));
    }

    /// <summary>A kept row that a download makes ordinary no longer names the kept file, and the guard lets
    /// it go.</summary>
    [Fact]
    public void A_kept_row_made_ordinary_lets_its_file_go()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;

        _db.ClearOutside(_db.FindByRelativePath(key)!.Id);

        Assert.Null(KeptFiles.OutsideTagsAt(one.FilePath));
    }

    /// <summary>A library file found at a kept row's key takes the row over, and the kept file is let
    /// go.</summary>
    [Fact]
    public void A_library_file_at_a_kept_key_lets_the_kept_file_go()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;
        var inFolder = _db.Files.InFolder(key);
        Directory.CreateDirectory(Path.GetDirectoryName(inFolder)!);
        File.Copy(one.FilePath, inFolder);

        LibrarySynchronizer.Sync(_db);

        Assert.False(_db.FindByRelativePath(key)!.IsOutside);
        Assert.Null(KeptFiles.OutsideTagsAt(one.FilePath));
    }

    /// <summary>A library whose database is closed registers nothing: its folders were let go when it
    /// closed, and a pass still running for it must not bring them back.</summary>
    [Fact]
    public void A_closed_library_registers_no_files()
    {
        var otherRoot = Path.Combine(_top, "other");
        Directory.CreateDirectory(otherRoot);
        var other = new LibraryDatabase(MirrorLocation.InFolder(otherRoot));
        other.Dispose();

        var file = Path.Combine(_outside, "Late.wav");
        KeptFiles.HoldOutside(other, [(file, true)]);

        Assert.Null(KeptFiles.OutsideTagsAt(file));
    }

    /// <summary>The sync's read of a kept file is written only while the row is still at the key the sync
    /// read it under. An edit that re-keyed the row in between moved the row, not the file.</summary>
    [Fact]
    public void The_sync_does_not_write_a_kept_row_back_at_a_key_it_has_left()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.LeaveUntagged).Row!.RelativePath;
        var read = _db.FindByRelativePath(key)! with { Title = "Read by the sync" };

        Assert.Equal(1, _db.UpsertOutsideStillAt([read]));
        Assert.Equal("Read by the sync", _db.FindByRelativePath(key)!.Title);

        // An edit re-keys the row.
        _db.RemoveMany([key]);
        _db.Upsert(read with { RelativePath = "Artist A/Renamed/01 - One.wav", Folder = "Artist A/Renamed" });

        Assert.Equal(0, _db.UpsertOutsideStillAt([read]));
        Assert.Null(_db.FindByRelativePath(key));
        Assert.Single(_db.Query());
    }

    /// <summary>A download that lands at the key after the sync read the kept row makes the row ordinary, and
    /// the sync's write of its earlier read is refused.</summary>
    [Fact]
    public void The_sync_does_not_write_a_kept_row_back_over_a_download()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;
        var read = _db.FindByRelativePath(key)! with { Title = "Read by the sync" };

        _db.ClearOutside(read.Id);

        Assert.Equal(0, _db.UpsertOutsideStillAt([read]));
        var row = _db.FindByRelativePath(key)!;
        Assert.False(row.IsOutside);
        Assert.Equal("One", row.Title);
    }

    /// <summary>A kept file has one row. A write of the row at a key the row has left (a writer that read it
    /// before an edit moved it) is dropped, whichever writer it is.</summary>
    [Fact]
    public void A_write_of_a_kept_row_at_a_key_it_has_left_is_dropped()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.LeaveUntagged).Row!.RelativePath;
        var read = _db.FindByRelativePath(key)!;

        // An edit moves the row to another key. The file stays where it is.
        Assert.True(_db.Move(key, read with { RelativePath = "Artist A/Renamed/01 - One.wav", Folder = "Artist A/Renamed" }));

        _db.UpsertMany([read with { Title = "Stale" }]);

        var row = Assert.Single(_db.Query());
        Assert.Equal("Artist A/Renamed/01 - One.wav", row.RelativePath);
        Assert.Equal("One", row.Title);
    }

    /// <summary>A kept file filed again under a new key takes its row with it, as an edit does: one row, at
    /// the new key, with the same id.</summary>
    [Fact]
    public void Filing_a_kept_file_again_under_a_new_key_moves_its_row()
    {
        var one = Wav(_outside, "One", 1);
        var first = File1(one, OrganizeMode.LeaveUntagged).Row!;
        var id = _db.FindByRelativePath(first.RelativePath)!.Id;

        var again = File1(one with { Album = "Album B" }, OrganizeMode.LeaveUntagged);

        Assert.True(again.Result.Success, again.Result.Error);
        var row = Assert.Single(_db.Query());
        Assert.Equal("Artist A/Album B/01 - One.wav", row.RelativePath);
        Assert.Equal(("Album B", id), (row.Album, row.Id));
        Assert.Equal(Path.GetFullPath(one.FilePath), row.OutsidePath);
    }

    /// <summary>After an import, the tags of a file kept without tags are the ones the import gave it, not
    /// the file's own. A file that holds its tags is read.</summary>
    [Fact]
    public void The_tags_after_filing_are_the_rows_for_an_untagged_kept_file()
    {
        var one = Wav(_outside, "One", 1);
        var asked = one with { Album = "Asked", MusicBrainzReleaseId = "11111111-1111-1111-1111-111111111111" };

        var untagged = File1(asked, OrganizeMode.LeaveUntagged);
        Assert.Equal("Asked", untagged.TagsAsFiled(asked, _ => throw new InvalidOperationException("not read")).Album);

        var two = Wav(_outside, "Two", 2);
        var tagged = File1(two, OrganizeMode.Leave);
        Assert.Equal("Two", tagged.TagsAsFiled(two with { Title = "Not this" }, TagReader.Read).Title);
    }

    /// <summary>The explicit flag found after an import goes into the row of a file kept without tags, and
    /// the file is not written.</summary>
    [Fact]
    public void The_explicit_flag_of_an_untagged_kept_file_goes_into_its_row()
    {
        var one = Wav(_outside, "One", 1);
        var before = File.ReadAllBytes(one.FilePath);
        var row = _db.FindByRelativePath(File1(one, OrganizeMode.LeaveUntagged).Row!.RelativePath)!;

        var written = AdvisoryFill.Write(_db, _root,
            [new AdvisoryFill.Change(row, row.Advisory ?? ContentAdvisory.Unknown, ContentAdvisory.Explicit)]);

        Assert.Equal(1, written);
        Assert.Equal(ContentAdvisory.Explicit, _db.FindByRelativePath(row.RelativePath)!.Advisory);
        Assert.Equal(before, File.ReadAllBytes(one.FilePath));

        // A plan made from a flag the row no longer has is not applied.
        Assert.Equal(0, AdvisoryFill.Write(_db, _root,
            [new AdvisoryFill.Change(row, ContentAdvisory.Unknown, ContentAdvisory.Clean)]));
    }

    // ── the cloud copy ──

    [Fact]
    public void The_sidecar_of_an_untagged_kept_file_carries_the_row_and_its_id()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.LeaveUntagged).Row!.RelativePath;
        var row = _db.FindByRelativePath(key)! with { Title = "Edited", Genre = "Jazz" };

        var sidecar = TagSidecar.FromRow(one.FilePath, row, _root);

        Assert.Equal(("Edited", "Jazz"), (sidecar.Title, sidecar.Genre));
        Assert.Equal(row.RpmId, sidecar.RpmId);
        Assert.Equal(key, sidecar.RelativePath);
    }

    [Fact]
    public void The_sidecar_of_a_tagged_file_is_the_file()
    {
        var one = Wav(_outside, "One", 1);
        var key = File1(one, OrganizeMode.Leave).Row!.RelativePath;
        var row = _db.FindByRelativePath(key)! with { Title = "Not in the file" };

        var sidecar = TagSidecar.FromRow(one.FilePath, row, _root);

        Assert.Equal("One", sidecar.Title);
        Assert.Equal(row.RpmId, sidecar.RpmId);
    }

    /// <summary>An edit of an untagged kept file does not touch the file, so the row's edit time is what
    /// says the cloud copy is behind.</summary>
    [Fact]
    public void An_edit_kept_in_the_row_is_owed_to_the_cloud()
    {
        var kept = new LibraryTrack
        {
            RelativePath = "A/B/01.wav", Folder = "A/B", FileName = "01.wav", Extension = ".wav",
            OutsidePath = Path.Combine(_outside, "01.wav"), OutsideTags = false,
            CloudState = CloudState.Synced, ModifiedUtcTicks = 10, CloudSyncedUtcTicks = 20, MetadataEditedUtcTicks = 30,
        };

        Assert.True(CloudSyncPlan.OwesSidecar(kept));
        Assert.False(CloudSyncPlan.OwesSidecar(kept with { MetadataEditedUtcTicks = 15 }));
        // A tagged file's edit is in the file, and its modified time says so.
        Assert.False(CloudSyncPlan.OwesSidecar(kept with { OutsideTags = true }));
    }

    // ── import from another app ──

    [Fact]
    public void An_import_files_a_copy_or_the_file_where_it_is_as_its_destination_says()
    {
        Assert.Equal(OrganizeMode.Copy, MigrationDestination.ThisComputer.Filing());
        Assert.Equal(OrganizeMode.Copy, MigrationDestination.CloudOnly.Filing());
        Assert.Equal(OrganizeMode.Leave, MigrationDestination.KeepWhereTheyAre.Filing());
        Assert.Equal(OrganizeMode.LeaveUntagged, MigrationDestination.KeepWhereTheyAreUntagged.Filing());
        Assert.Throws<ArgumentOutOfRangeException>(() => ((MigrationDestination)99).Filing());
    }

    [Fact]
    public void The_keep_destination_is_stored_with_the_import()
    {
        var library = new SourceLibrary(SourceKind.ITunes, "lib-1", "iTunes", [], [], []);

        _db.OpenMigration(library, MigrationDestination.KeepWhereTheyAreUntagged);

        Assert.Equal(MigrationDestination.KeepWhereTheyAreUntagged, _db.UnfinishedMigration(library)!.Destination);
        Assert.Equal(MigrationDestination.KeepWhereTheyAreUntagged, Assert.Single(_db.UnfinishedMigrations()).Destination);
    }

    [Fact]
    public void The_share_of_files_here_is_counted_over_a_sample_of_the_whole_list()
    {
        static SourceTrack Track(int i, SourceFile file) =>
            new($"s{i}", file, "T", "A", "B", "A", 1, 1, 0, "", 1.0, 1, 0, false, 0, null, null);

        var here = new HashSet<string> { "/m/0", "/m/2" };
        var local = new SourceLibrary(SourceKind.ITunes, "", "", [.. Enumerable.Range(0, 4).Select(i => Track(i, new LocalFile($"/m/{i}")))], [], []);
        Assert.Equal(0.5, FilesOnThisComputer.Share(local, here.Contains));

        // A server track with no path is not here.
        var server = new SourceLibrary(SourceKind.Plex, "", "", [
            Track(0, new RemoteFile("k0", ".flac", 1, "/m/0")),
            Track(1, new RemoteFile("k1", ".flac", 1, null)),
        ], [], []);
        Assert.Equal(0.5, FilesOnThisComputer.Share(server, here.Contains));

        Assert.Equal(0, FilesOnThisComputer.Share(new SourceLibrary(SourceKind.Plex, "", "", [], [], []), here.Contains));

        // A large library is sampled, and the sample reaches the end of the list.
        var looked = new List<string>();
        var large = new SourceLibrary(SourceKind.ITunes, "", "", [.. Enumerable.Range(0, 1000).Select(i => Track(i, new LocalFile($"/m/{i}")))], [], []);
        FilesOnThisComputer.Share(large, p => { looked.Add(p); return true; });
        Assert.Equal(FilesOnThisComputer.Sample, looked.Count);
        Assert.True(int.Parse(looked[^1][3..]) > 900);
    }
}
