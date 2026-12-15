using RPM.Core.Cloud;
using RPM.Core.Models;

namespace RPM.Core.Library;

/// <summary>
/// Rows whose file is kept outside the library folder (<see cref="LibraryTrack.OutsidePath"/>). The
/// columns are written by every upsert and move (see BindTrack); the reads here are the ones that only
/// these rows need.
/// </summary>
public sealed partial class LibraryDatabase
{
    private LibraryFiles? _files;

    /// <summary>Where each row's file is, and which row a file belongs to. See <see cref="LibraryFiles"/>.</summary>
    public LibraryFiles Files => _files ??= new LibraryFiles(this);

    /// <summary>The outside path of the row at <paramref name="relativePath"/>, or null when the row's file
    /// is in the library folder or there is no such row.</summary>
    internal string? OutsidePathOf(string relativePath)
    {
        using (ReadLock.Take())
        {
            using var cmd = Reader.CreateCommand();
            cmd.CommandText = "SELECT outside_path FROM tracks WHERE relative_path = $path LIMIT 1";
            cmd.Parameters.AddWithValue("$path", relativePath);
            return cmd.ExecuteScalar() is string path ? path : null;
        }
    }

    /// <summary>The key of the row whose outside file is at <paramref name="path"/>, or null. Paths are
    /// compared without regard to case, as the rest of the library compares them.</summary>
    internal string? KeyOfOutsidePath(string path)
    {
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        using (ReadLock.Take())
        {
            using var cmd = Reader.CreateCommand();
            cmd.CommandText =
                "SELECT relative_path FROM tracks WHERE outside_path = $p COLLATE NOCASE LIMIT 1";
            cmd.Parameters.AddWithValue("$p", full);
            return cmd.ExecuteScalar() as string;
        }
    }

    /// <summary>Every outside file, and whether rpm may write tags into it. Read when the library opens, to
    /// register the files and their folders with <see cref="KeptFiles"/>.</summary>
    public IReadOnlyList<(string File, bool Tags)> OutsideFiles()
    {
        using (ReadLock.Take())
        {
            using var cmd = Reader.CreateCommand();
            cmd.CommandText = "SELECT outside_path, outside_tags FROM tracks WHERE outside_path IS NOT NULL";
            using var reader = cmd.ExecuteReader();
            var files = new List<(string, bool)>();
            while (reader.Read())
                files.Add((reader.GetString(0), reader.GetInt64(1) != 0));
            return files;
        }
    }

    /// <summary>
    /// A file's tags with the fields that a row of a file kept outside the library folder without tags
    /// (<see cref="LibraryTrack.KeepsEditsInRow"/>) holds laid over them. Those are the fields an edit of
    /// such a file stores, so the result is what the library shows: the file's own tags where the row holds
    /// nothing, and the edits made in rpm where it does.
    /// </summary>
    /// <param name="fileTags">The file's tags, as <c>TagReader.Read</c> gives them.</param>
    /// <param name="row">The row, as <c>LibraryTrack.ToTrackInfo</c> gives it.</param>
    public static TrackInfo WithRowEdits(TrackInfo fileTags, TrackInfo row)
    {
        ArgumentNullException.ThrowIfNull(fileTags);
        ArgumentNullException.ThrowIfNull(row);
        return fileTags with
        {
            Title = row.Title,
            Artist = row.Artist,
            AlbumArtist = row.AlbumArtist,
            Album = row.Album,
            Genre = row.Genre,
            TrackNumber = row.TrackNumber,
            DiscNumber = row.DiscNumber,
            DiscCount = row.DiscCount,
            DiscSubtitle = row.DiscSubtitle,
            Year = row.Year,
            Advisory = row.Advisory,
            Subgenre = row.Subgenre,
            ReleaseType = row.ReleaseType,
            Composers = row.Composers,
            Work = row.Work,
            MovementName = row.MovementName,
            MovementNumber = row.MovementNumber,
            RpmId = row.RpmId ?? fileTags.RpmId,
        };
    }

    /// <summary>Makes an outside row an ordinary row, for a file that has been put at its key in the library
    /// folder (a download of a cloud-only track). The outside file, if it is still somewhere, is no longer
    /// the row's file.</summary>
    public void ClearOutside(long id)
    {
        string? was;
        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var read = _connection.CreateCommand();
            read.Transaction = tx;
            read.CommandText = "SELECT outside_path FROM tracks WHERE id = $id";
            read.Parameters.AddWithValue("$id", id);
            was = read.ExecuteScalar() as string;

            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                "UPDATE tracks SET outside_path = NULL, outside_tags = 0, outside_missing = 0 WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
            tx.Commit();
        }
        if (was is not null)
            KeptFiles.LetGo(this, [was]);
    }

    /// <summary>
    /// Removes the rows of files kept outside the library folder that the sync found gone, each one only
    /// while the row at its key still names that file. Returns how many were removed.
    ///
    /// <para>The sync reads the rows, then looks for the files. An edit can re-key a row in between, and
    /// another row can come to that key. A removal by key alone would then remove the other row. The files
    /// of the removed rows are let go by the guard, as in <see cref="RemoveMany"/>.</para>
    /// </summary>
    public int RemoveOutsideStillAt(IEnumerable<(string Key, string OutsidePath)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var removed = new List<string>();
        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                "DELETE FROM tracks WHERE relative_path = $key AND outside_path = $path COLLATE NOCASE RETURNING outside_path";
            var key = cmd.Parameters.Add("$key", Microsoft.Data.Sqlite.SqliteType.Text);
            var path = cmd.Parameters.Add("$path", Microsoft.Data.Sqlite.SqliteType.Text);
            foreach (var (k, p) in rows)
            {
                key.Value = k;
                path.Value = p;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    removed.Add(reader.GetString(0));
            }
            tx.Commit();
        }
        if (removed.Count > 0)
            KeptFiles.LetGo(this, removed);
        return removed.Count;
    }

    /// <summary>
    /// Writes rows the sync read again from files kept outside the library folder, each one only while the
    /// row at its key is still the row of that file. Returns how many were written.
    ///
    /// <para>The sync reads the rows, then reads the files. An edit can re-key a row in between: the file
    /// does not move, the row does. A plain upsert of the sync's read at the old key would then make a
    /// second row for the same file. The check and the write are one step under the write lock, which the
    /// edit's own write also takes, so no re-key can land between them.</para>
    /// </summary>
    public int UpsertOutsideStillAt(IEnumerable<LibraryTrack> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var written = 0;
        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var still = _connection.CreateCommand();
            still.Transaction = tx;
            still.CommandText =
                "SELECT 1 FROM tracks WHERE relative_path = $key AND outside_path = $path COLLATE NOCASE LIMIT 1";
            var key = still.Parameters.Add("$key", Microsoft.Data.Sqlite.SqliteType.Text);
            var path = still.Parameters.Add("$path", Microsoft.Data.Sqlite.SqliteType.Text);
            foreach (var row in rows)
            {
                if (row.OutsidePath is null)
                    throw new ArgumentException("Only rows of files kept outside the library folder.", nameof(rows));
                key.Value = row.RelativePath;
                path.Value = row.OutsidePath;
                if (still.ExecuteScalar() is null)
                    continue;
                if (UpsertLocked(row))
                    written++;
            }
            tx.Commit();
        }
        return written;
    }

    /// <summary>The rows that <see cref="HiddenOutsideIds"/> and <see cref="RemoveHiddenOutside"/> mean:
    /// rows of kept files the last scan could not reach, with no copy in the cloud. A row with a cloud copy
    /// is cloud-only when its file is gone, never hidden.</summary>
    private static readonly string HiddenOutside =
        $"outside_path IS NOT NULL AND outside_missing = 1 AND cloud_state NOT IN ({(int)CloudState.Synced}, {(int)CloudState.CloudOnly})";

    /// <summary>The rows of files kept outside the library folder that are hidden, because their drive is
    /// not connected. Library settings offers to remove them.</summary>
    public IReadOnlyList<long> HiddenOutsideIds()
    {
        using (ReadLock.Take())
        {
            using var cmd = Reader.CreateCommand();
            cmd.CommandText = $"SELECT id FROM tracks WHERE {HiddenOutside}";
            using var reader = cmd.ExecuteReader();
            var ids = new List<long>();
            while (reader.Read())
                ids.Add(reader.GetInt64(0));
            return ids;
        }
    }

    /// <summary>Removes the rows of <paramref name="ids"/> (from <see cref="HiddenOutsideIds"/>) that are
    /// still hidden, for a drive that will not come back. A row found again since is kept. The files are not
    /// touched; the guard lets them go (see <see cref="RemoveMany"/>). Returns how many were removed.</summary>
    public int RemoveHiddenOutside(IEnumerable<long> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var removed = new List<string>();
        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"DELETE FROM tracks WHERE id = $id AND {HiddenOutside} RETURNING outside_path";
            var id = cmd.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Integer);
            foreach (var each in ids)
            {
                id.Value = each;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    removed.Add(reader.GetString(0));
            }
            tx.Commit();
        }
        if (removed.Count > 0)
            KeptFiles.LetGo(this, removed);
        return removed.Count;
    }

    /// <summary>The library note that lists the drives that have held kept files.</summary>
    private const string KeptDrivesKey = "kept_drives";

    /// <summary>The drives (mount folders) that have held files kept outside the library folder, as
    /// <see cref="RememberKeptDrives"/> recorded them. The sync uses them to tell an unplugged drive from a
    /// deleted file, for a drive mounted at any folder (see <see cref="DriveRoots"/>).</summary>
    internal IReadOnlySet<string> KeptDrives() => DrivesIn(GetMeta(KeptDrivesKey));

    /// <summary>
    /// Records the drives of kept files that are there now (<see cref="DriveRoots.ToRecord"/>): after an
    /// import that kept files, and by each scan for the kept files it found. A drive is never taken off the
    /// list; a drive that is not mounted only hides rows. The note is read and written in one hold of the
    /// write gate, so two callers cannot lose each other's drives.
    /// </summary>
    /// <param name="mounted">The drives connected now (<see cref="DriveRoots.MountedNow"/>).</param>
    internal void RememberKeptDrives(IEnumerable<string> files, IReadOnlySet<string> mounted)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(mounted);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
            if (DriveRoots.ToRecord(Path.GetFullPath(file), mounted) is { } drive)
                found.Add(drive);
        if (found.Count == 0)
            return;

        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var read = _connection.CreateCommand();
            read.Transaction = tx;
            read.CommandText = "SELECT value FROM library_meta WHERE key = $key";
            read.Parameters.AddWithValue("$key", KeptDrivesKey);
            var drives = new HashSet<string>(DrivesIn(read.ExecuteScalar() as string), StringComparer.OrdinalIgnoreCase);
            var before = drives.Count;
            drives.UnionWith(found);
            if (drives.Count == before)
                return;

            using var write = _connection.CreateCommand();
            write.Transaction = tx;
            write.CommandText =
                """
                INSERT INTO library_meta (key, value, noted_utc_ticks)
                VALUES ($key, $value, $at)
                ON CONFLICT(key) DO UPDATE SET value = excluded.value, noted_utc_ticks = excluded.noted_utc_ticks
                """;
            write.Parameters.AddWithValue("$key", KeptDrivesKey);
            write.Parameters.AddWithValue("$value", string.Join('\n', drives.Order(StringComparer.OrdinalIgnoreCase)));
            write.Parameters.AddWithValue("$at", DateTime.UtcNow.Ticks);
            write.ExecuteNonQuery();
            tx.Commit();
        }
    }

    private static HashSet<string> DrivesIn(string? note) =>
        (note ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Marks outside rows as found or not found by the last scan. A row not found is not shown
    /// (see ReachTerm); one found again is shown. Only outside rows are changed.</summary>
    public void SetOutsideMissing(IReadOnlyCollection<long> ids, bool missing)
    {
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
            return;

        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText =
                "UPDATE tracks SET outside_missing = $m WHERE id = $id AND outside_path IS NOT NULL";
            var m = cmd.Parameters.AddWithValue("$m", missing ? 1 : 0);
            var id = cmd.Parameters.Add("$id", Microsoft.Data.Sqlite.SqliteType.Integer);
            foreach (var each in ids)
            {
                id.Value = each;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }
}
