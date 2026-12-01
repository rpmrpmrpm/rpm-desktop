using System.Globalization;

namespace RPM.Core.Library;

/// <summary>One list's running total on another of the listener's devices, as <c>cloud/list-plays</c> lists it.</summary>
/// <param name="Key">The shared key (see <see cref="ListPlayKeys"/>), not the mirror's.</param>
/// <param name="Device">The device that counted it.</param>
/// <param name="Plays">That device's own total for the list.</param>
/// <param name="LastPlayedUtcTicks">When that device last started it, in UTC ticks.</param>
public readonly record struct ForeignListPlay(string Key, string Device, int Plays, long LastPlayedUtcTicks);

/// <summary>One of this library's own totals as it goes to the store: under the shared key, with the rows of the
/// mirror it was added up from, so each can be marked as sent at exactly the value that was sent.</summary>
public sealed record ListPlayToSend(
    string Key, int Plays, long LastPlayedUtcTicks, IReadOnlyList<PlaylistPlayRow> From);

/// <summary>
/// The plays of the lists, kept in step between the listener's devices.
///
/// <para><b>Two tables, as the song plays have.</b> <c>playlist_play</c> stays what it was: this library's own
/// running total per list, written by <see cref="NotePlaylistPlayed"/>. Beside it, two columns say what the store
/// has taken of each row (<c>sent_plays</c>, <c>sent_last_played_utc_ticks</c>), so only a changed row is sent.
/// <c>playlist_play_device</c> holds the OTHER devices' totals as they last reported them, keyed by the shared key
/// and the device. A device's total is written whole, so a row that arrives twice changes nothing.</para>
///
/// <para><b>The merge is read, not stored.</b> A list's total is this library's own plus every other device's
/// (its own row in the store is never taken in: <see cref="ApplyForeignListPlays"/> drops it), and its last play is
/// the latest of them. The other devices' rows are kept under the shared key because a kept list's cloud id can be
/// given to it after the row arrived (a phone's playlist that this computer pulls in later), and because a phone
/// may count a list this computer has never drawn.</para>
/// </summary>
public sealed partial class LibraryDatabase
{
    /// <summary>The store's stamp this mirror has read the other devices' list plays up to.</summary>
    public const string ListPlaysCursorKey = "list_plays_cursor";

    /// <summary>Created on every open and not behind a version step, like release_type: an older build that opens
    /// the mirror again ignores what it does not know, and a newer one finds it all there.</summary>
    private void CreateListPlayTables()
    {
        AddColumnIfMissing("playlist_play", "sent_plays", "INTEGER NOT NULL DEFAULT 0");
        AddColumnIfMissing("playlist_play", "sent_last_played_utc_ticks", "INTEGER NOT NULL DEFAULT 0");

        Execute(
            """
            CREATE TABLE IF NOT EXISTS playlist_play_device (
                key TEXT NOT NULL,
                device TEXT NOT NULL,
                plays INTEGER NOT NULL DEFAULT 0,
                last_played_utc_ticks INTEGER NOT NULL DEFAULT 0,
                PRIMARY KEY (key, device)
            ) WITHOUT ROWID
            """);
    }

    /// <summary>Reads a generated list back out of the mirror's own key (<see cref="PlaylistKey"/>).</summary>
    public static bool TryParsePlaylistKey(string? key, out SmartPlaylistId id)
    {
        id = default;
        if (string.IsNullOrEmpty(key))
            return false;

        var first = key.IndexOf('|', StringComparison.Ordinal);
        var last = key.LastIndexOf('|');
        if (first <= 0 || last <= first)
            return false;

        if (!int.TryParse(key[..first], NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            || !Enum.IsDefined((SmartPlaylistKind)number)
            || !int.TryParse(key[(last + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var decade))
            return false;

        var genre = key[(first + 1)..last];
        id = new SmartPlaylistId((SmartPlaylistKind)number, genre.Length == 0 ? null : genre, decade);
        return true;
    }

    /// <summary>
    /// This library's own totals that the store has not taken yet, under their shared keys.
    /// </summary>
    /// <remarks>
    /// A kept list is sent only while it is in the cloud (it has a cloud id and is still selected), because the
    /// phones know it by that id and by nothing else. One that is not waits here unsent, and goes the first time
    /// it is. The table is a row per list somebody has started, so it is read whole and cut afterwards: a limit in
    /// the query could fill up on lists that cannot be sent and never reach the ones that can.
    /// </remarks>
    public IReadOnlyList<ListPlayToSend> ListPlaysToSend(int limit)
    {
        if (limit <= 0)
            return [];

        using (ReadLock.Take())
        {
            var due = new List<PlaylistPlayRow>();
            using (var cmd = Reader.CreateCommand())
            {
                cmd.CommandText =
                    """
                    SELECT kind, key, plays, last_played_utc_ticks FROM playlist_play
                    WHERE plays <> sent_plays OR last_played_utc_ticks <> sent_last_played_utc_ticks
                    """;
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    due.Add(new PlaylistPlayRow(
                        (PlaylistPlayKind)reader.GetInt64(0), reader.GetString(1),
                        (int)reader.GetInt64(2), reader.GetInt64(3)));
            }

            if (due.Count == 0)
                return [];

            var cloudIds = due.Any(r => r.Kind == PlaylistPlayKind.Kept) ? KeptCloudIdsLocked() : null;

            // Grouped under the shared key, in case two rows here name one list there (two nodes pulled in under
            // one cloud id). The store holds one total per key and device, so this library's is their sum.
            var byKey = new Dictionary<string, List<PlaylistPlayRow>>(StringComparer.Ordinal);
            foreach (var row in due)
            {
                if (SharedKeyOf(row, cloudIds) is not { } key)
                    continue;
                if (!byKey.TryGetValue(key, out var parts))
                    byKey[key] = parts = [];
                parts.Add(row);
            }

            // The rows sent with them are every row under the key, not only the changed ones, because the store
            // takes the key's total whole.
            if (byKey.Count == 0)
                return [];

            var sends = new List<ListPlayToSend>(Math.Min(limit, byKey.Count));
            foreach (var (key, changed) in byKey)
            {
                if (sends.Count >= limit)
                    break;

                var all = OwnRowsUnderLocked(key, changed, cloudIds);
                sends.Add(new ListPlayToSend(
                    key, all.Sum(r => r.Plays), all.Max(r => r.LastPlayedUtcTicks), all));
            }

            return sends;
        }
    }

    /// <summary>Marks rows as taken by the store, at the values they were SENT with. A play counted since the read
    /// leaves its row different from what was sent, so it goes on the next pass.</summary>
    public void NoteListPlaysSent(IReadOnlyList<ListPlayToSend> sent)
    {
        ArgumentNullException.ThrowIfNull(sent);
        if (sent.Count == 0)
            return;

        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                UPDATE playlist_play SET sent_plays = $plays, sent_last_played_utc_ticks = $last
                WHERE kind = $kind AND key = $key
                """;
            var kind = cmd.Parameters.Add("$kind", Microsoft.Data.Sqlite.SqliteType.Integer);
            var key = cmd.Parameters.Add("$key", Microsoft.Data.Sqlite.SqliteType.Text);
            var plays = cmd.Parameters.Add("$plays", Microsoft.Data.Sqlite.SqliteType.Integer);
            var last = cmd.Parameters.Add("$last", Microsoft.Data.Sqlite.SqliteType.Integer);

            foreach (var row in sent.SelectMany(s => s.From))
            {
                kind.Value = (int)row.Kind;
                key.Value = row.Key;
                plays.Value = row.Plays;
                last.Value = row.LastPlayedUtcTicks;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    /// <summary>
    /// Takes in the other devices' totals. Answers how many rows were written.
    /// </summary>
    /// <remarks>
    /// The listing holds every device's rows, this library's own among them. Its own are dropped here and not left
    /// to the caller: this library's total is <c>playlist_play</c>, which is newer than what it last sent, and
    /// counting the sent copy as well would count every play twice. A row with a key the store would not take, or
    /// a negative count, is dropped too.
    /// </remarks>
    public int ApplyForeignListPlays(string mine, IReadOnlyList<ForeignListPlay> rows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mine);
        ArgumentNullException.ThrowIfNull(rows);

        var taken = rows
            .Where(r => r.Device is { Length: > 0 } device
                        && !string.Equals(device, mine, StringComparison.Ordinal)
                        && ListPlayKeys.Sendable(r.Key)
                        && r.Plays >= 0)
            .ToList();
        if (taken.Count == 0)
            return 0;

        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO playlist_play_device (key, device, plays, last_played_utc_ticks)
                VALUES ($key, $device, $plays, $last)
                ON CONFLICT (key, device) DO UPDATE SET
                    plays = excluded.plays,
                    last_played_utc_ticks = excluded.last_played_utc_ticks
                """;
            var key = cmd.Parameters.Add("$key", Microsoft.Data.Sqlite.SqliteType.Text);
            var device = cmd.Parameters.Add("$device", Microsoft.Data.Sqlite.SqliteType.Text);
            var plays = cmd.Parameters.Add("$plays", Microsoft.Data.Sqlite.SqliteType.Integer);
            var last = cmd.Parameters.Add("$last", Microsoft.Data.Sqlite.SqliteType.Integer);

            foreach (var row in taken)
            {
                key.Value = row.Key;
                device.Value = row.Device;
                plays.Value = row.Plays;
                last.Value = Math.Max(0, row.LastPlayedUtcTicks);
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }

        return taken.Count;
    }

    /// <summary>The other devices' rows as they stand, for a look at what arrived.</summary>
    public IReadOnlyList<ForeignListPlay> ForeignListPlays()
    {
        using (ReadLock.Take())
            return ForeignListPlaysLocked();
    }

    private List<ForeignListPlay> ForeignListPlaysLocked()
    {
        using var cmd = Reader.CreateCommand();
        cmd.CommandText = "SELECT key, device, plays, last_played_utc_ticks FROM playlist_play_device ORDER BY key, device";
        using var reader = cmd.ExecuteReader();
        var rows = new List<ForeignListPlay>();
        while (reader.Read())
            rows.Add(new ForeignListPlay(
                reader.GetString(0), reader.GetString(1), (int)reader.GetInt64(2), reader.GetInt64(3)));
        return rows;
    }

    /// <summary>
    /// Every list's total: this library's own rows plus the other devices', under the mirror's own (kind, key), so
    /// a caller that looks a list up by <see cref="PlaylistKey"/> or by its node id finds it as before.
    /// </summary>
    /// <remarks>
    /// A row from elsewhere that names nothing here is left out: a kept list whose cloud id no node of this tree
    /// carries, or a generated list of a kind this build does not know. Held under <see cref="ReadLock"/>.
    /// </remarks>
    private List<PlaylistPlayRow> MergedPlaylistPlaysLocked()
    {
        var merged = new Dictionary<(PlaylistPlayKind Kind, string Key), (int Plays, long Last)>();

        void Add(PlaylistPlayKind kind, string key, int plays, long last)
        {
            var at = (kind, key);
            merged[at] = merged.TryGetValue(at, out var was)
                ? (was.Plays + plays, Math.Max(was.Last, last))
                : (plays, last);
        }

        using (var cmd = Reader.CreateCommand())
        {
            cmd.CommandText = "SELECT kind, key, plays, last_played_utc_ticks FROM playlist_play WHERE plays > 0";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                Add((PlaylistPlayKind)reader.GetInt64(0), reader.GetString(1),
                    (int)reader.GetInt64(2), reader.GetInt64(3));
        }

        var foreign = ForeignListPlaysLocked();
        if (foreign.Count > 0)
        {
            Dictionary<string, long>? nodes = null;
            foreach (var row in foreign)
            {
                if (row.Plays <= 0)
                    continue;

                if (ListPlayKeys.TryParseGenerated(row.Key, out var id))
                {
                    Add(PlaylistPlayKind.Generated, PlaylistKey(id), row.Plays, row.LastPlayedUtcTicks);
                }
                else if (ListPlayKeys.PlaylistCloudId(row.Key) is { } cloudId)
                {
                    nodes ??= NodesByCloudIdLocked();
                    if (nodes.TryGetValue(cloudId, out var node))
                        Add(PlaylistPlayKind.Kept, node.ToString(CultureInfo.InvariantCulture),
                            row.Plays, row.LastPlayedUtcTicks);
                }
            }
        }

        return [.. merged.Select(m => new PlaylistPlayRow(m.Key.Kind, m.Key.Key, m.Value.Plays, m.Value.Last))];
    }

    /// <summary>A row's shared key, or null where it has none to travel under.</summary>
    private static string? SharedKeyOf(PlaylistPlayRow row, IReadOnlyDictionary<long, string>? cloudIds) => row.Kind switch
    {
        PlaylistPlayKind.Generated when TryParsePlaylistKey(row.Key, out var id) => ListPlayKeys.Generated(id),
        PlaylistPlayKind.Kept when long.TryParse(row.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out var node)
                                   && cloudIds is not null && cloudIds.TryGetValue(node, out var cloudId)
            => ListPlayKeys.Playlist(cloudId),
        _ => null,
    };

    /// <summary>Every own row that travels under <paramref name="key"/>: the changed ones, and any unchanged one
    /// that shares the key with them. Held under <see cref="ReadLock"/>.</summary>
    private List<PlaylistPlayRow> OwnRowsUnderLocked(
        string key, List<PlaylistPlayRow> changed, IReadOnlyDictionary<long, string>? cloudIds)
    {
        // Nearly always one row, changed. A second can only be a kept list pulled in twice under one cloud id.
        if (!key.StartsWith(ListPlayKeys.PlaylistPrefix, StringComparison.Ordinal) || cloudIds is null)
            return changed;

        var cloudId = ListPlayKeys.PlaylistCloudId(key);
        var siblings = cloudIds.Where(c => c.Value == cloudId)
            .Select(c => c.Key.ToString(CultureInfo.InvariantCulture))
            .ToHashSet(StringComparer.Ordinal);
        if (siblings.Count <= 1)
            return changed;

        using var cmd = Reader.CreateCommand();
        cmd.CommandText = "SELECT kind, key, plays, last_played_utc_ticks FROM playlist_play WHERE kind = $kind";
        cmd.Parameters.AddWithValue("$kind", (int)PlaylistPlayKind.Kept);
        using var reader = cmd.ExecuteReader();
        var all = new List<PlaylistPlayRow>();
        while (reader.Read())
            if (siblings.Contains(reader.GetString(1)))
                all.Add(new PlaylistPlayRow(
                    PlaylistPlayKind.Kept, reader.GetString(1), (int)reader.GetInt64(2), reader.GetInt64(3)));
        return all.Count > 0 ? all : changed;
    }

    /// <summary>The cloud id of each kept list that is in the cloud. Held under <see cref="ReadLock"/>.</summary>
    private Dictionary<long, string> KeptCloudIdsLocked()
    {
        using var cmd = Reader.CreateCommand();
        cmd.CommandText =
            "SELECT id, cloud_id FROM pl_node " +
            "WHERE kind = 'playlist' AND cloud_selected = 1 AND cloud_id IS NOT NULL AND cloud_id <> ''";
        using var reader = cmd.ExecuteReader();
        var ids = new Dictionary<long, string>();
        while (reader.Read())
            ids[reader.GetInt64(0)] = reader.GetString(1);
        return ids;
    }

    /// <summary>The node of this tree each cloud id stands for, in the cloud now or not: a phone's count of a list
    /// is still that list's here. Held under <see cref="ReadLock"/>.</summary>
    private Dictionary<string, long> NodesByCloudIdLocked()
    {
        using var cmd = Reader.CreateCommand();
        cmd.CommandText =
            "SELECT id, cloud_id FROM pl_node WHERE kind = 'playlist' AND cloud_id IS NOT NULL AND cloud_id <> '' ORDER BY id";
        using var reader = cmd.ExecuteReader();
        var nodes = new Dictionary<string, long>(StringComparer.Ordinal);
        while (reader.Read())
            nodes.TryAdd(reader.GetString(1), reader.GetInt64(0));
        return nodes;
    }
}
