using Microsoft.Data.Sqlite;
using RPM.Core.Cloud;
using RPM.Core.Cloud.Linked;

namespace RPM.Core.Library;

/// <summary>What one pass over the user's cloud catalogue changed in the mirror.</summary>
/// <param name="Adopted">Cloud tracks that this library did not know about, now added as rows.</param>
/// <param name="Updated">Adopted rows that the catalogue has since corrected, for example a retitled
/// track, or a record re-filed on the machine that owns the files.</param>
/// <param name="Forgotten">Adopted rows whose track is no longer in the cloud at all.</param>
/// <param name="Renamed">Cloud-only rows of this library's own that now carry the id the store holds
/// their audio under. See <c>LibraryDatabase.ResolveUnlistedCloudOnlyLocked</c>.</param>
/// <param name="Split">Rows of this library's own that share an rpm id with another row, now marked for a
/// copy under an id of their own. See <c>LibraryDatabase.SplitSharedIdsLocked</c>.</param>
/// <param name="SharedLeft">Groups of rows that share an rpm id and were not split: one of them has its
/// file on this disk, or the catalogue does not list the id. They are reported and left as they are.</param>
/// <param name="PathsUnread">Split rows whose path is not <c>Artist/Album/NN - Title.ext</c>. They keep
/// their tags.</param>
/// <param name="LinkedHeld">For each linked storage provider, how many of its tracks this library already
/// holds as files of its own, so they get no row of their own. Null when the pass did not see the whole
/// catalogue or stopped before its last step. See <c>LibraryDatabase.LinkedHeldLocked</c>.</param>
public readonly record struct CloudMirrorResult(
    int Adopted, int Updated, int Forgotten, int Renamed, int Split, int SharedLeft, int PathsUnread,
    IReadOnlyDictionary<string, int>? LinkedHeld = null)
{
    /// <summary>The rows this pass changed. The groups left and the paths not read change nothing.</summary>
    public int Total => Adopted + Updated + Forgotten + Renamed + Split;
}

/// <summary>A row due for a copy. See <see cref="LibraryDatabase.QueryDueForCopy"/>.</summary>
/// <param name="TrackId">The row.</param>
/// <param name="From">The listing to copy: the id the row shares with the row that keeps it.</param>
/// <param name="To">The id the copy is listed under, and the row's id once it is made.</param>
/// <param name="Listing">Where the copy is filed and its names. The row takes the same ones once the copy
/// is made (<see cref="LibraryDatabase.CompleteCopy"/>).</param>
public sealed record CopyDue(long TrackId, string From, string To, CopyListing Listing);

public sealed partial class LibraryDatabase
{
    /// <summary>
    /// Brings the mirror in line with the user's cloud catalogue: every track up there that this
    /// machine does not hold becomes a row of its own, and rows adopted earlier that have since left
    /// the cloud are dropped.
    ///
    /// <para>
    /// <b>What counts as "this machine already has it"</b>, in the order in which the questions are
    /// cheap to ask: the same RPM id (the file itself, moved between installs), the same canonical hash
    /// on the same release (the same audio, uploaded from here), or the same library path (the same rip,
    /// filed by the same naming template on both machines). If any of the three matches, nothing is
    /// adopted. The local row is the track, and a second row beside it would draw the album twice. The
    /// same audio on another release (an album track and the same master on a compilation) is another
    /// track, and it is adopted as a row of its own.
    /// </para>
    ///
    /// <para>
    /// This method writes one thing on a local row and nothing else: the rpm id of a cloud-only row
    /// whose id the catalogue does not list, when the catalogue holds the same audio on the same release
    /// under another id (<see cref="ResolveUnlistedCloudOnlyLocked"/>). The insert refuses the conflict
    /// unless the row it lands on is itself adopted.
    /// </para>
    /// </summary>
    /// <param name="cloud">The whole catalogue, as <c>/cloud/list</c> returns it. A partial listing
    /// would read as "the rest was deleted": see <paramref name="prune"/>.</param>
    /// <param name="prune">Whether rows missing from <paramref name="cloud"/> should be forgotten.
    /// True for a complete listing; false when the caller only knows part of the catalogue.</param>
    /// <remarks>
    /// <b>The write gate is taken several times, not once.</b> A single hold around the whole pass
    /// took about 20 s on a 13,000-track catalogue, and for about 18 s of that the interface's own
    /// queue count was waiting behind it. That was the worst single stall in the app, and a user feels
    /// it about half a minute after opening the app. A pass that cannot be interrupted is one that the
    /// window has to wait out, and no admission rule can help: once the gate is held, the interface is
    /// already waiting behind it.
    ///
    /// <para><b>What a writer getting in between two batches cannot do.</b> The three sets read at the
    /// start (known, here, adopted) describe the library as it was when the first hold ended. If
    /// someone else writes between two batches, they would describe a library that no longer exists.
    /// So they are not trusted across a gap. <see cref="WriteTurns"/> is read when the sets are taken
    /// and again inside every batch. If the value has changed, someone else wrote, and all three sets
    /// are read again before any row of that batch is touched. This pass's own holds also step the
    /// counter, which is why the expected value is read again after each hold and not counted up. See
    /// <see cref="Gate.Turns"/>, which exists for exactly this and explains why it is stepped on
    /// release and not on take.</para>
    ///
    /// <para>The check can never say that the collection has not moved when it has, which is the one
    /// answer that would be unsafe. It can say that it HAS moved when the only writer was this pass.
    /// That costs a re-read of three queries, on a path that only happens when something else is
    /// writing anyway.</para>
    ///
    /// <para><b>What it still gives up.</b> Atomicity against a crash. With one transaction, a pass
    /// that died applied nothing. With several, it applies the batches that committed. That is a valid
    /// half-reconciled state and not a wrong one: the pass runs on a timer, can be run again, and the
    /// next pass finishes the job. It is the only property given up here.</para>
    ///
    /// <para>The order is NOT split. The listing is written and the three sets are read in the first
    /// hold, and the prune happens in the last. The prune asks the temp listing table, which is
    /// written whole before any batch runs, so it cannot forget a row because it saw half a
    /// catalogue.</para>
    /// </remarks>
    public CloudMirrorResult MirrorCloudLibrary(IReadOnlyList<CloudTrack> cloud, bool prune = true) =>
        MirrorCloudLibrary(cloud, CancellationToken.None, prune);

    /// <summary>
    /// <see cref="MirrorCloudLibrary(IReadOnlyList{CloudTrack}, bool)"/>, which can be stopped between two
    /// batches of albums.
    /// </summary>
    /// <param name="cloud">The whole catalogue. See the other overload.</param>
    /// <param name="ct">Checked before each batch and before the last step. A stop is never inside a
    /// batch, so a record is never half mirrored. The batches before the stop stay committed, and the
    /// last step (taking over local copies, and the prune) does not run. That is the same state as a pass
    /// that died between two batches, which the remarks on the other overload describe as valid: the
    /// next pass finishes the job. In particular nothing is forgotten because the pass saw only part of
    /// the catalogue.</param>
    /// <param name="prune">See the other overload.</param>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> was cancelled.</exception>
    public CloudMirrorResult MirrorCloudLibrary(IReadOnlyList<CloudTrack> cloud, CancellationToken ct, bool prune = true)
    {
        ArgumentNullException.ThrowIfNull(cloud);
        ct.ThrowIfCancellationRequested();

        // One row per library path and one per track id, decided before the database is touched.
        // See CloudLibraryMirror.OneRowPerTrack.
        var wanted = CloudLibraryMirror.OneRowPerTrack(cloud);

        // Grouped before the gate is taken at all. An album is the unit in which a duplicate is
        // decided, so it is also the unit a batch is cut on: a record is never half mirrored.
        var albums = wanted
            .GroupBy(CloudLibraryMirror.AlbumKeyOf, StringComparer.Ordinal)
            .Select(group => group.ToList())
            .ToList();

        // What this machine holds at the moment the batch about to run reads it. Declared out here
        // and not inside the hold, because every batch below may replace it.
        Here here;

        // ── the listing, and what this machine already has ───────────────────────────────────────
        //
        // The whole listing goes into the temp table in one hold, because the prune at the end asks
        // that table what the cloud holds. If it were written in pieces, a pass that stopped half way
        // would look to the prune like a catalogue that had lost the other half.
        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            WriteListing(wanted);
            tx.Commit();

            here = Read();
        }

        // What the collection had been written to when the sets above were taken. It is read AFTER the
        // hold, because the counter steps on release. Inside the hold it still shows the value from
        // before this pass took the gate, and comparing against that would report our own write as
        // somebody else's.
        var asOf = WriteTurns;

        int added = 0, updated = 0, forgotten = 0, renamed = 0;

        // ── the records, a batch at a time ───────────────────────────────────────────────────────
        //
        // The gate is given back at the end of every batch, and that is the moment a waiting window
        // gets in. The loop takes it again on the next turn.
        for (var from = 0; from < albums.Count; from += MirrorBatchAlbums)
        {
            ct.ThrowIfCancellationRequested();
            using (_gate.Take())
            {
                // Somebody else wrote while the gate was free. The three sets describe a library that
                // no longer exists, so they are read again before any row of this batch is touched.
                // This is inside the hold, so nothing can change between the check and the re-read.
                if (WriteTurns != asOf)
                    here = Read();

                using var tx = _connection.BeginTransaction();

                var to = Math.Min(from + MirrorBatchAlbums, albums.Count);
                for (var i = from; i < to; i++)
                    MirrorOneAlbum(albums[i], here, ref added, ref updated, ref forgotten);

                tx.Commit();
            }

            asOf = WriteTurns;
        }

        // ── what this machine has taken over, and what has left the cloud ────────────────────────
        ct.ThrowIfCancellationRequested();
        SplitCounts split;
        Dictionary<string, int>? held;
        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();

            // A track that this machine has since taken over (downloaded, or found on the disk) may
            // still have the row that the catalogue put here. One of the two is a duplicate.
            forgotten += ForgetAdoptedAlsoLocalLocked();

            // The same for a linked copy, which sits at a longer path than the local file, and the
            // mark that keeps the local file from being uploaded. Read again here, because files may
            // have arrived since the batches read the library.
            var twins = LinkedTwinsLocked(wanted);
            forgotten += ForgetAdoptedLocked([.. twins.LinkedIds]);
            MarkLinkedTwinsLocked(twins.LocalPaths, wholeListing: prune);
            if (prune)
            {
                // The same rules as the batches, so the count is the rows the batches did not adopt.
                if (WriteTurns != asOf)
                    here = Read();
                held = LinkedHeldLocked(albums, here, twins);
            }
            else
            {
                held = null;
            }

            // After the duplicates are gone, so an adopted row cannot be the row that holds the store's
            // id. The listing in the temp table is the whole catalogue, written before any batch ran.
            // Stale marks go first, so the split sees only the marks that still apply. Before the
            // unlisted rows are put right, so that rule finds every new mark and leaves its row alone.
            ClearStaleCopyMarksLocked(tx);
            split = SplitSharedIdsLocked(tx, wanted);
            renamed += ResolveUnlistedCloudOnlyLocked(tx);

            if (prune) forgotten += ForgetMissingLocked();

            tx.Commit();
        }

        return new CloudMirrorResult(
            added, updated, forgotten, renamed, split.Split, split.Left, split.PathsUnread, held);

        // What this machine holds. It is read with the write gate held, and read again whenever
        // somebody else has written since the last time: see the note above.
        Here Read()
        {
            var albumsHere = LocalAlbums();
            var known = KnownLocally();

            // A linked copy of a file this machine holds is the same track filed under the linked
            // folder, so it is not adopted. See CloudLibraryMirror.LinkedTwins.
            known.UnionWith(LinkedTwinsLocked(wanted).LinkedIds);

            return new Here(known, albumsHere.Folders, albumsHere.Tagged, AdoptedByRpmId());
        }
    }

    /// <summary>
    /// What this machine holds, as the mirror pass needs to ask about it.
    /// </summary>
    /// <remarks>
    /// This is one value and not three locals, because the three are only ever true TOGETHER. They
    /// describe the library at one instant, and the pass gives the write gate back between batches,
    /// so when somebody else writes, all three must be replaced at once. Three separate variables
    /// would make it possible to refresh only two of them.
    /// </remarks>
    /// <param name="Known">Cloud tracks this machine already holds, by id.</param>
    /// <param name="Folders">Album folders on this disk.</param>
    /// <param name="Tagged">Albums this disk holds under their artist and title, whatever they are
    /// filed as.</param>
    /// <param name="Adopted">Rows this library took from the catalogue on an earlier pass, by id.</param>
    private readonly record struct Here(
        HashSet<string> Known,
        HashSet<string> Folders,
        HashSet<string> Tagged,
        Dictionary<string, LibraryTrack> Adopted);

    /// <summary>
    /// How many records one hold of the write gate covers.
    ///
    /// <para>The value is 64. On a 13,000-track catalogue that is about a fifth of a second inside the
    /// gate. It is small enough that a window waiting for the database waits a frame or two and not
    /// twenty seconds. It is large enough that the pass is not mostly the cost of taking a lock: the
    /// transaction per batch is the real minimum cost, and one per album would mean hundreds of
    /// them.</para>
    /// </summary>
    private const int MirrorBatchAlbums = 64;

    /// <summary>
    /// One record's worth of the catalogue, reconciled against what this machine holds.
    /// </summary>
    /// <remarks>
    /// It works album by album, because the thing a duplicate is a duplicate OF is a record and not a
    /// track. A cloud album filed at a path this library does not use is the same record under another
    /// name whenever its artist and title say so. Adopting it would draw the album twice, which is the
    /// one thing this method must never do.
    ///
    /// <para><b>Call it with the write gate held and inside a transaction.</b> This is what the Locked
    /// suffix on everything it calls means. It does not take the gate itself, because taking the gate
    /// once per album is what the batching above exists to avoid.</para>
    /// </remarks>
    private void MirrorOneAlbum(
        List<CloudTrack> rows,
        Here here,
        ref int added,
        ref int updated,
        ref int forgotten)
    {
        if (CloudLibraryMirror.IsSameAlbumElsewhere(rows, here.Folders, here.Tagged))
        {
            // Already on this shelf under a different path. Anything adopted for it in an earlier pass
            // is exactly the duplicate the user would see, so it is removed.
            forgotten += ForgetAdoptedLocked([.. rows.Select(r => r.RpmId)]);
            return;
        }

        foreach (var track in rows)
        {
            if (here.Known.Contains(track.RpmId))
                continue;

            var fresh = CloudLibraryMirror.ToTrack(track);

            if (here.Adopted.TryGetValue(track.RpmId, out var standing))
            {
                if (CloudLibraryMirror.Same(standing, fresh))
                    continue;

                // Edited on this machine and not yet accepted by the store. The catalogue still shows
                // what the track was called before, and writing that over the user's correction a few
                // seconds after they made it would make the edit seem not to save. The edit goes up
                // on the next catalogue pass. Until then this row is the newer of the two.
                //
                // Where a linked file is, and whether it can be read, come from the store and never from
                // the person, so they are written even then: a file deleted from Dropbox is hidden at once.
                if (standing.MetadataEditedUtcTicks > standing.CloudSyncedUtcTicks)
                {
                    if (standing.CloudProvider != fresh.CloudProvider || standing.LinkedState != fresh.LinkedState)
                        UpdateLinkedPlaceLocked(standing.Id, fresh);
                    continue;
                }

                Displace(fresh.RelativePath, track.RpmId);

                UpdateAdoptedLocked(standing.Id, fresh);
                updated++;
                continue;
            }

            Displace(fresh.RelativePath, track.RpmId);

            if (InsertAdoptedLocked(fresh))
                added++;
        }

        // A path is unique in the mirror, and the row moving onto a path is not always the row that
        // moves first. For example, an album renumbered on another machine gives every track the name
        // of the one before it, and the pass meets them in whatever order the catalogue is grouped in.
        // The row in the way was put here by the catalogue, so it is removed now and not at the prune.
        // It is also taken out of the standing set, so that its own turn writes it fresh at the name
        // it has moved to, and does not update a row that no longer exists.
        void Displace(string path, string keep)
        {
            if (DisplaceAdoptedAtLocked(path, keep) is { } moved)
                here.Adopted.Remove(moved);
        }
    }

    /// <summary>
    /// Drops every row this library adopted from the cloud, leaving its own rows untouched.
    ///
    /// <para>It is used on sign-out, and when a different account is signed in. The catalogue names
    /// every record the user owns. An install that is no longer signed in should not draw a wall of
    /// records it cannot play, nor show the next person who signs in the last person's
    /// collection.</para>
    /// </summary>
    public int ForgetAdopted()
    {
        using (_gate.Take())
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "DELETE FROM tracks WHERE cloud_adopted = 1";
            return cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// The same, inside a pass and for one track's sake: the adopted row sitting where another
    /// catalogue row is about to be written is dropped, and named so the pass can stop expecting it.
    /// </summary>
    /// <returns>The id of the track whose row was dropped, or null if the path was free.</returns>
    private string? DisplaceAdoptedAtLocked(string relativePath, string keepRpmId)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText =
            """
            DELETE FROM tracks
            WHERE cloud_adopted = 1 AND relative_path = $path AND rpm_id IS NOT $gid
            RETURNING rpm_id
            """;
        cmd.Parameters.AddWithValue("$path", relativePath);
        cmd.Parameters.AddWithValue("$gid", keepRpmId);

        using var reader = cmd.ExecuteReader();
        return reader.Read() && !reader.IsDBNull(0) ? reader.GetString(0) : null;
    }

    /// <summary>
    /// Marks the row as this library's own from now on, because its file is on this disk.
    ///
    /// <para>Call it when an adopted track is brought down, and when sync finds that its file has
    /// turned up on the drive. Both mean the same thing: the row no longer lives and dies with the
    /// cloud listing.</para>
    /// </summary>
    public void ClearAdopted(long trackId)
    {
        using (_gate.Take())
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE tracks SET cloud_adopted = 0 WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// The row and the store's copy of it now say the same thing.
    ///
    /// <para>
    /// Both stamps move together, and that is the point: the local one says "nothing has been edited
    /// here since", and the server's says "this is the version I have accepted". Until the next change
    /// on either side, both questions answer no and both directions of the sync leave the track alone.
    /// See <see cref="Cloud.CloudSyncPlan"/>.
    /// </para>
    /// </summary>
    /// <param name="cloudUpdatedAt">The store's stamp on the row that was just agreed with.</param>
    public void NoteCloudInStep(long trackId, long cloudUpdatedAt, long atUtcTicks)
    {
        using (_gate.Take())
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText =
                """
                UPDATE tracks SET
                    cloud_synced_utc_ticks = $at,
                    cloud_updated_at = MAX(cloud_updated_at, $cloud)
                WHERE id = $id
                """;
            cmd.Parameters.AddWithValue("$at", atUtcTicks);
            cmd.Parameters.AddWithValue("$cloud", cloudUpdatedAt);
            cmd.Parameters.AddWithValue("$id", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Records the store's stamp on a row that the catalogue push just wrote, and leaves
    /// <c>cloud_synced_utc_ticks</c> where it is.
    ///
    /// <para>It is for a row whose sidecar is still owed (<see cref="Cloud.CloudSyncPlan.OwesSidecar"/>).
    /// The catalogue row now agrees, so the store's stamp is this machine's own write and must not be
    /// read as another machine's change on the next listing. The local stamp stays behind, because it
    /// is the only record that the sidecar has not been sent. The sidecar pass moves it with
    /// <see cref="NoteCloudMetadata"/>.</para>
    /// </summary>
    public void NoteCloudStamp(long trackId, long cloudUpdatedAt)
    {
        using (_gate.Take())
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = "UPDATE tracks SET cloud_updated_at = MAX(cloud_updated_at, $cloud) WHERE id = $id";
            cmd.Parameters.AddWithValue("$cloud", cloudUpdatedAt);
            cmd.Parameters.AddWithValue("$id", trackId);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Records that this machine has just changed a row's metadata. This tells an edit made here from
    /// the catalogue's own idea of the track. See <see cref="LibraryTrack.MetadataEditedUtcTicks"/>.
    /// </summary>
    public void NoteMetadataEdited(IEnumerable<string> relativePaths, long atUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(relativePaths);

        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText =
                "UPDATE tracks SET metadata_edited_utc_ticks = $at WHERE relative_path = $path";
            cmd.Parameters.AddWithValue("$at", atUtcTicks);
            var path = cmd.Parameters.Add("$path", SqliteType.Text);

            foreach (var relative in relativePaths)
            {
                path.Value = relative;
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
        }
    }

    /// <summary>
    /// Sets the advisory flag on tracks that have no file on this machine, as an edit made here.
    ///
    /// <para>Use it only for cloud-only rows. A track with a file keeps the flag in its tags, and the
    /// next scan would put the file's value back over a change made only in the row. For such a track,
    /// write the file instead.</para>
    ///
    /// <para>A row is changed only if its flag is still <paramref name="replacing"/>, which the caller
    /// states: Unknown (which also matches a row never read) to fill a blank, or another flag to
    /// correct it. The check is in the UPDATE itself, so a row edited after the caller decided is left
    /// alone.</para>
    ///
    /// <para>It stamps <c>metadata_edited_utc_ticks</c>, as <see cref="NoteMetadataEdited"/> does for
    /// any edit to a row with no file. The catalogue push then sends the flag, and the sidecar pass
    /// writes it into the sidecar (see <see cref="Cloud.CloudSyncPlan.OwesSidecar"/>).</para>
    /// </summary>
    /// <param name="advisory">The flag to set. It is never Unknown: the catalogue push never sends 0,
    /// so the cloud would keep the old flag and the two would disagree for good.</param>
    /// <returns>How many rows were changed.</returns>
    public int ReplaceCloudOnlyAdvisory(
        IEnumerable<string> rpmIds, Models.ContentAdvisory replacing, Models.ContentAdvisory advisory, long atUtcTicks)
    {
        ArgumentNullException.ThrowIfNull(rpmIds);
        if (advisory == Models.ContentAdvisory.Unknown)
            throw new ArgumentException("Unknown cannot be sent to the cloud, so it is not set here.", nameof(advisory));
        if (advisory == replacing)
            throw new ArgumentException("Replacing a flag with itself changes nothing.", nameof(advisory));

        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            using var cmd = _connection.CreateCommand();
            cmd.CommandText =
                """
                UPDATE tracks SET
                    advisory = $advisory,
                    metadata_edited_utc_ticks = MAX(metadata_edited_utc_ticks, $at)
                WHERE rpm_id = $id
                  AND cloud_state = $cloudOnly
                  AND COALESCE(advisory, 0) = $replacing
                """;
            cmd.Parameters.AddWithValue("$advisory", (int)advisory);
            cmd.Parameters.AddWithValue("$replacing", (int)replacing);
            cmd.Parameters.AddWithValue("$at", atUtcTicks);
            cmd.Parameters.AddWithValue("$cloudOnly", (int)CloudState.CloudOnly);
            var id = cmd.Parameters.Add("$id", SqliteType.Text);

            var changed = 0;
            foreach (var rpmId in rpmIds)
            {
                id.Value = rpmId;
                changed += cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return changed;
        }
    }

    /// <summary>
    /// Gives a row the id that the cloud already knows its audio by.
    ///
    /// <para>Use it only after the canonical hashes have been found to match, which proves the two
    /// are the same recording. See <see cref="Metadata.TagReader.WriteRpmId"/>, which writes the same
    /// id into the file so that the mirror and the file keep agreeing.</para>
    ///
    /// <para>The playlist entries that named the song by its old id move to the new one, and the old id
    /// is kept as an alias of the new one (see LibraryDatabase.IdAliases). Without that, every playlist
    /// holding the song would name a song that no longer exists, and every other screen would count it
    /// as a song it cannot find.</para>
    /// </summary>
    public void SetRpmId(long trackId, string rpmId)
    {
        ArgumentException.ThrowIfNullOrEmpty(rpmId);

        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();

            string? oldId;
            using (var read = _connection.CreateCommand())
            {
                read.Transaction = tx;
                read.CommandText = "SELECT rpm_id FROM tracks WHERE id = $id";
                read.Parameters.AddWithValue("$id", trackId);
                oldId = read.ExecuteScalar() as string;
            }

            using (var cmd = _connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE tracks SET rpm_id = $gid WHERE id = $id";
                cmd.Parameters.AddWithValue("$gid", rpmId);
                cmd.Parameters.AddWithValue("$id", trackId);
                cmd.ExecuteNonQuery();
            }

            if (!string.IsNullOrEmpty(oldId) && !string.Equals(oldId, rpmId, StringComparison.Ordinal))
                FollowIdChangeLocked(tx, oldId, rpmId);

            tx.Commit();
        }
    }

    /// <summary>
    /// The rows marked for a copy (<see cref="SplitSharedIdsLocked"/>) whose mark still applies, each with
    /// the listing to ask for: <c>POST cloud/track/{From}/copy</c> under <see cref="CopyDue.To"/>, filed
    /// where <see cref="CopyDue.Listing"/> says.
    ///
    /// <para>The mark stays until <see cref="CompleteCopy"/> or <see cref="ClearCopyMark"/> is called for
    /// it. A refused or failed copy leaves it, so the next pass asks again.</para>
    /// </summary>
    public IReadOnlyList<CopyDue> QueryDueForCopy()
    {
        var due = new List<CopyDue>();

        using (ReadLock.Take())
        {
            using var cmd = Reader.CreateCommand();
            cmd.CommandText = $"SELECT * FROM tracks WHERE {CopyMarkApplies} ORDER BY id";
            using var reader = cmd.ExecuteReader();
            var from = reader.GetOrdinal("cloud_copy_from");
            var to = reader.GetOrdinal("cloud_copy_to");
            while (reader.Read())
            {
                var row = ReadTrack(reader);
                due.Add(new CopyDue(row.Id, reader.GetString(from), reader.GetString(to), SharedIdSplit.ListingFor(row)));
            }
        }

        return due;
    }

    /// <summary>
    /// The rows that the catalogue row under their rpm id describes: every synced row, and every
    /// cloud-only row except one marked for a copy (<see cref="CopyMarkApplies"/>). The catalogue pass
    /// compares these with the store, in both directions.
    ///
    /// <para>A marked row plays from the shared listing, but that listing describes the row that keeps
    /// the id. Compared with it, the marked row would send its own path and tags over the other row's,
    /// and the other row's would come back on the next pass. So it is left out until
    /// <see cref="CompleteCopy"/> gives it its own listing.</para>
    /// </summary>
    public IReadOnlyList<LibraryTrack> QueryRowsWithOwnListing(int limit)
    {
        using (ReadLock.Take())
        {
            using var cmd = Reader.CreateCommand();
            cmd.CommandText =
                $"""
                SELECT * FROM tracks
                WHERE cloud_state IN ($synced, $cloudOnly) AND COALESCE(({CopyMarkApplies}), 0) = 0
                ORDER BY id LIMIT $limit
                """;
            cmd.Parameters.AddWithValue("$synced", (int)CloudState.Synced);
            cmd.Parameters.AddWithValue("$cloudOnly", (int)CloudState.CloudOnly);
            cmd.Parameters.AddWithValue("$limit", limit);
            using var reader = cmd.ExecuteReader();
            var rows = new List<LibraryTrack>();
            while (reader.Read())
                rows.Add(ReadTrack(reader));
            return rows;
        }
    }

    /// <summary>
    /// The store lists <paramref name="due"/>'s copy: the row takes the new id and the details the copy
    /// was filed with, and loses the mark. The fields that describe the other release (year, disc,
    /// release type) are cleared. The favourite and the rating were the shared listing's, and stay with
    /// the row that keeps it. A rating not sent yet is kept: a marked row does not send or take a rating
    /// (<see cref="RatingsToSend"/>), so an unsent one was given to this row, and it goes to the copy. The
    /// edit stamp is raised, so the catalogue pass sends the row's tags to its listing and does not take
    /// the listing's back.
    ///
    /// <para>The playlist entries that name the shared id and the row's path follow the row to its new id.
    /// The others stay with the row that keeps the shared id. No alias is written: the shared id is
    /// still a track, the keeper's.</para>
    /// </summary>
    /// <returns>False when the mark no longer applies (the row was downloaded or given another id since it
    /// was read), and nothing was written.</returns>
    public bool CompleteCopy(CopyDue due)
    {
        ArgumentNullException.ThrowIfNull(due);

        using (_gate.Take())
        {
            using var tx = _connection.BeginTransaction();
            var now = DateTime.UtcNow.Ticks;

            using (var update = _connection.CreateCommand())
            {
                update.Transaction = tx;
                update.CommandText =
                    $"""
                    UPDATE tracks SET
                        rpm_id = $to, cloud_copy_from = NULL, cloud_copy_to = NULL, metadata_edited_utc_ticks = $now,
                        year = 0, disc_number = 0, disc_count = 0, disc_subtitle = NULL, release_type = NULL,
                        favorite = 0, favorited_utc_ticks = 0, rating = CASE WHEN rating_sent = 0 THEN rating ELSE 0 END,
                        title = $title, artist = $artist, album_artist = $albumArtist, album = $album,
                        track_number = $track
                    WHERE id = $id AND cloud_copy_from = $from AND cloud_copy_to = $to AND {CopyMarkApplies}
                    """;
                update.Parameters.AddWithValue("$to", due.To);
                update.Parameters.AddWithValue("$from", due.From);
                update.Parameters.AddWithValue("$now", now);
                update.Parameters.AddWithValue("$title", (object?)due.Listing.Title ?? DBNull.Value);
                update.Parameters.AddWithValue("$artist", (object?)due.Listing.Artist ?? DBNull.Value);
                update.Parameters.AddWithValue("$albumArtist", (object?)due.Listing.AlbumArtist ?? DBNull.Value);
                update.Parameters.AddWithValue("$album", (object?)due.Listing.Album ?? DBNull.Value);
                update.Parameters.AddWithValue("$track", due.Listing.TrackNumber);
                update.Parameters.AddWithValue("$id", due.TrackId);
                if (update.ExecuteNonQuery() == 0)
                    return false;
            }

            using (var entries = _connection.CreateCommand())
            {
                entries.Transaction = tx;
                entries.CommandText =
                    """
                    UPDATE pl_node SET modified_utc_ticks = $now
                    WHERE id IN (SELECT playlist_id FROM pl_item
                                 WHERE rpm_id = $from AND rel_path = $path COLLATE NOCASE);
                    UPDATE pl_item SET rpm_id = $to
                    WHERE rpm_id = $from AND rel_path = $path COLLATE NOCASE;
                    """;
                entries.Parameters.AddWithValue("$to", due.To);
                entries.Parameters.AddWithValue("$from", due.From);
                entries.Parameters.AddWithValue("$path", due.Listing.RelativePath);
                entries.Parameters.AddWithValue("$now", now);
                entries.ExecuteNonQuery();
            }

            tx.Commit();
            return true;
        }
    }

    /// <summary>Takes the mark of <paramref name="due"/> away without a copy: the store no longer lists
    /// the source, so there is nothing to copy from. The row keeps the id it has.</summary>
    public void ClearCopyMark(CopyDue due)
    {
        ArgumentNullException.ThrowIfNull(due);

        using (_gate.Take())
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText =
                "UPDATE tracks SET cloud_copy_from = NULL, cloud_copy_to = NULL WHERE id = $id AND cloud_copy_to = $to";
            cmd.Parameters.AddWithValue("$id", due.TrackId);
            cmd.Parameters.AddWithValue("$to", due.To);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>How many rows this library is showing on the cloud's word alone. A settings page
    /// states it, and it tells "nothing adopted yet" from "nothing up there".</summary>
    public int CountAdopted()
    {
        using (ReadLock.Take())
        {
            using var cmd = Reader.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM tracks WHERE cloud_adopted = 1";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    /// <summary>
    /// How many adopted rows the catalogue could not say the length of.
    ///
    /// <para>
    /// A row uploaded before the catalogue carried more than a name arrives here with no length, no
    /// sample rate and no track number. The track info pane then shows a file with nothing known about
    /// it, and the tracklist cannot put the record in order. The store can fill these in from the
    /// sidecars it already holds, so this count says whether it is worth asking. The length stands for
    /// all of them: a row that has a length was written by a client that wrote the rest.
    /// </para>
    /// </summary>
    public int CountAdoptedWithoutFacts()
    {
        using (ReadLock.Take())
        {
            using var cmd = Reader.CreateCommand();
            cmd.CommandText =
                "SELECT COUNT(*) FROM tracks WHERE cloud_adopted = 1 AND duration_seconds <= 0";
            return Convert.ToInt32(cmd.ExecuteScalar());
        }
    }

    // ── the pass itself ──

    /// <summary>The catalogue, in a temp table, so that the three "do we already have this?"
    /// questions are index joins over the mirror and not a query per cloud row.</summary>
    private void WriteListing(IReadOnlyList<CloudTrack> cloud)
    {
        Execute("DROP TABLE IF EXISTS temp.cloud_listing");
        Execute(
            """
            CREATE TEMP TABLE cloud_listing (
                rpm_id TEXT PRIMARY KEY,
                sha TEXT,
                rel_path TEXT COLLATE NOCASE,
                twin_source INTEGER NOT NULL,
                release TEXT,
                track INTEGER NOT NULL,
                disc INTEGER NOT NULL
            )
            """);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText =
            """
            INSERT OR REPLACE INTO temp.cloud_listing (rpm_id, sha, rel_path, twin_source, release, track, disc)
            VALUES ($id, $sha, $path, $twin, $release, $track, $disc)
            """;
        var id = cmd.Parameters.Add("$id", SqliteType.Text);
        var sha = cmd.Parameters.Add("$sha", SqliteType.Text);
        var path = cmd.Parameters.Add("$path", SqliteType.Text);
        var twin = cmd.Parameters.Add("$twin", SqliteType.Integer);
        var release = cmd.Parameters.Add("$release", SqliteType.Text);
        var number = cmd.Parameters.Add("$track", SqliteType.Integer);
        var disc = cmd.Parameters.Add("$disc", SqliteType.Integer);

        foreach (var track in cloud)
        {
            // The release as the upload reads it, so the mirror and the upload agree on what is one track.
            var copy = StoredCopy.Of(track);

            id.Value = track.RpmId;
            sha.Value = string.IsNullOrWhiteSpace(track.Sha256) ? DBNull.Value : track.Sha256.Trim();
            path.Value = CloudLibraryMirror.PathFor(track);
            twin.Value = IsTwinSource(track) ? 1 : 0;
            release.Value = copy.Release is { } key ? key : DBNull.Value;
            number.Value = copy.TrackNumber;
            disc.Value = copy.DiscNumber;
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// A row that makes a local file with the same id, audio or path a twin: a linked row whose file
    /// is there. A linked row whose file is missing does not, because the local file is then the only
    /// copy, and it may be uploaded.
    /// </summary>
    private static bool IsTwinSource(CloudTrack track) =>
        track.IsLinked && LinkedStates.From(track.State) != LinkedState.Missing;

    /// <summary>The linked rows of <paramref name="wanted"/> whose path ends with the path of a row of
    /// this library's own. See <see cref="CloudLibraryMirror.LinkedTwins"/>.</summary>
    private LinkedTwinMatch LinkedTwinsLocked(IReadOnlyList<CloudTrack> wanted)
    {
        var sources = wanted.Where(IsTwinSource).ToList();
        if (sources.Count == 0)
            return new LinkedTwinMatch(new HashSet<string>(), new HashSet<string>());

        var local = new List<string>();
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT relative_path FROM tracks WHERE cloud_adopted = 0";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            local.Add(reader.GetString(0));

        return CloudLibraryMirror.LinkedTwins(local, sources);
    }

    /// <summary>
    /// For each provider, how many linked rows this library already holds as files of its own, by the
    /// same two rules <see cref="MirrorOneAlbum"/> uses to leave a row out: the whole album is on this
    /// shelf under another path or under the same artist and title
    /// (<see cref="CloudLibraryMirror.IsSameAlbumElsewhere"/>), or the track itself is held by id, by
    /// audio on the same release or by path (<see cref="Here.Known"/> and <paramref name="twins"/>).
    /// Those rows get no row of their own, so the settings can say why the library shows fewer tracks
    /// than the provider holds. A linked row whose file is missing is not counted, as it does not make a
    /// twin (<see cref="IsTwinSource"/>).
    /// </summary>
    /// <param name="albums">The listing cut into albums, as the batches cut it.</param>
    private static Dictionary<string, int> LinkedHeldLocked(
        List<List<CloudTrack>> albums, Here here, LinkedTwinMatch twins)
    {
        var held = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var album in albums)
        {
            if (!album.Any(IsTwinSource))
                continue;

            var wholeAlbum = CloudLibraryMirror.IsSameAlbumElsewhere(album, here.Folders, here.Tagged);
            foreach (var track in album)
            {
                if (!IsTwinSource(track) || track.Provider is not { Length: > 0 } provider)
                    continue;
                if (wholeAlbum || here.Known.Contains(track.RpmId) || twins.LinkedIds.Contains(track.RpmId))
                    held[provider] = held.GetValueOrDefault(provider) + 1;
            }
        }

        return held;
    }

    /// <summary>
    /// Sets <c>cloud_linked_twin</c> on every row of this library's own that a linked row is a copy of:
    /// by path (<paramref name="twinPaths"/>), by id or by audio (the twin sources in the temp listing).
    /// A queued twin goes back to <see cref="CloudState.Local"/>, so its album stops showing an upload
    /// that will not happen.
    /// </summary>
    /// <param name="twinPaths">The local paths that <see cref="CloudLibraryMirror.LinkedTwins"/> matched.</param>
    /// <param name="wholeListing">The listing is the whole catalogue, so a mark it does not support is
    /// cleared. With part of the catalogue, marks are only added: a linked row that is not in the part
    /// may still be there.</param>
    private void MarkLinkedTwinsLocked(IReadOnlySet<string> twinPaths, bool wholeListing)
    {
        Execute("DROP TABLE IF EXISTS temp.linked_twin_path");
        Execute("CREATE TEMP TABLE linked_twin_path (rel_path TEXT PRIMARY KEY COLLATE NOCASE)");

        using (var insert = _connection.CreateCommand())
        {
            insert.CommandText = "INSERT OR IGNORE INTO temp.linked_twin_path (rel_path) VALUES ($path)";
            var path = insert.Parameters.Add("$path", SqliteType.Text);
            foreach (var twin in twinPaths)
            {
                path.Value = twin;
                insert.ExecuteNonQuery();
            }
        }

        const string IsTwin =
            """
            CASE WHEN relative_path IN (SELECT rel_path FROM temp.linked_twin_path)
                   OR rpm_id IN (SELECT rpm_id FROM temp.cloud_listing WHERE twin_source = 1)
                   OR content_hash IN (SELECT sha FROM temp.cloud_listing WHERE twin_source = 1 AND sha IS NOT NULL)
                 THEN 1 ELSE 0 END
            """;

        // Only rows whose mark changes are written, so a pass that finds nothing new writes nothing.
        Execute(
            $"""
            UPDATE tracks SET cloud_linked_twin = {IsTwin}
            WHERE cloud_adopted = 0
              AND cloud_linked_twin <> {IsTwin}
              {(wholeListing ? "" : "AND cloud_linked_twin = 0")}
            """);

        // A twin is never uploaded, so one that was queued, or whose upload failed, goes back to Local,
        // and a failure it held is forgotten: it would show an error that no retry clears.
        Execute(
            $"""
            UPDATE tracks SET cloud_state = {(int)CloudState.Local}, cloud_error = NULL, cloud_attempts = 0,
                cloud_next_attempt_utc_ticks = 0
            WHERE cloud_linked_twin = 1 AND cloud_state IN ({(int)CloudState.Queued}, {(int)CloudState.Error})
            """);

        Execute("DROP TABLE temp.linked_twin_path");
    }

    /// <summary>The cloud tracks this machine already holds: by id, by canonical hash on the same
    /// release (<see cref="HeldOnSameReleaseLocked"/>), or by the path they are filed at. It uses three
    /// index joins and not one OR, which SQLite would answer with a table scan per row.</summary>
    private HashSet<string> KnownLocally()
    {
        var known = new HashSet<string>(StringComparer.Ordinal);

        Collect(
            """
            SELECT c.rpm_id FROM temp.cloud_listing c
            JOIN tracks t ON t.rpm_id = c.rpm_id
            WHERE t.cloud_adopted = 0
            """);
        Collect(
            """
            SELECT c.rpm_id FROM temp.cloud_listing c
            JOIN tracks t ON t.relative_path = c.rel_path
            WHERE t.cloud_adopted = 0
            """);
        known.UnionWith(HeldOnSameReleaseLocked());

        return known;

        void Collect(string sql)
        {
            using var cmd = _connection.CreateCommand();
            cmd.CommandText = sql;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                known.Add(reader.GetString(0));
        }
    }

    /// <summary>The listings whose audio a row of this library's own holds on the same release
    /// (<see cref="ListingsHeldOnSameReleaseLocked"/>).</summary>
    private HashSet<string> HeldOnSameReleaseLocked() =>
        ListingsHeldOnSameReleaseLocked("t.cloud_adopted = 0", peerDeviceId: null);

    /// <summary>
    /// The listings in <c>temp.cloud_listing</c> whose audio a row that meets <paramref name="rows"/>
    /// holds on the same release.
    ///
    /// <para>The same audio is not always the same track. One master is on an album and again on a
    /// compilation, and the canonical hash of the two files is the same. Each copy is a track of its own,
    /// with its own path, tags and listing. So a hash match counts only when the two are on the same
    /// release, by the rule the upload uses (<see cref="CloudAdoption.SameRelease"/>). The join finds
    /// the pairs with the same audio, and the release is compared here, because SQLite cannot compute
    /// the album key.</para>
    ///
    /// <para>The cloud mirror and the peer mirror both ask this, so the two agree on what is one
    /// track.</para>
    /// </summary>
    /// <param name="rows">A SQL condition on the row alias <c>t</c>. It may name <c>$peer</c>.</param>
    /// <param name="peerDeviceId">The value bound to <c>$peer</c>, or null when the condition does not
    /// name it.</param>
    private HashSet<string> ListingsHeldOnSameReleaseLocked(string rows, string? peerDeviceId)
    {
        var held = new HashSet<string>(StringComparer.Ordinal);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText =
            $"""
            SELECT c.rpm_id, {ListingPlaceColumns}, {RowPlaceColumns("t")}
            FROM temp.cloud_listing c
            JOIN tracks t ON t.content_hash = c.sha
            WHERE ({rows}) AND c.sha IS NOT NULL
            """;
        cmd.Parameters.AddWithValue("$peer", (object?)peerDeviceId ?? DBNull.Value);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            if (ListingPlace(reader, 1).SameReleaseAs(RowPlace(reader, 4)))
                held.Add(reader.GetString(0));
        }

        return held;
    }

    /// <summary>Where a track sits on its record, as <see cref="CloudAdoption.SameRelease"/> compares
    /// it.</summary>
    private readonly record struct ReleasePlace(string? Release, int Track, int Disc)
    {
        public bool SameReleaseAs(ReleasePlace other) =>
            CloudAdoption.SameRelease(Release, Track, Disc, other.Release, other.Track, other.Disc);
    }

    /// <summary>The listing's release, track and disc, in the order <see cref="ListingPlace"/> reads them.</summary>
    private const string ListingPlaceColumns = "c.release, c.track, c.disc";

    /// <summary>A row's album tags, in the order <see cref="RowPlace"/> reads them.</summary>
    private static string RowPlaceColumns(string alias) =>
        $"{alias}.album_artist, {alias}.artist, {alias}.album, {alias}.track_number, {alias}.disc_number";

    private static ReleasePlace ListingPlace(SqliteDataReader reader, int at) => new(
        reader.IsDBNull(at) ? null : reader.GetString(at),
        reader.GetInt32(at + 1),
        reader.GetInt32(at + 2));

    private static ReleasePlace RowPlace(SqliteDataReader reader, int at)
    {
        return new ReleasePlace(
            CloudAdoption.ReleaseOf(Text(at), Text(at + 1), Text(at + 2)),
            reader.GetInt32(at + 3),
            reader.GetInt32(at + 4));

        string? Text(int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
    }

    /// <summary>
    /// The albums this library holds on its own disk, in the two forms by which an album can be
    /// recognised: the folder it is filed in and, for a record that the same user filed somewhere
    /// else on another machine, its album artist and title.
    ///
    /// <para>It is one grouped read over the mirror. The folder space is the collection and not the
    /// track space, so this is cheap where a read per track would not be.</para>
    /// </summary>
    private (HashSet<string> Folders, HashSet<string> Tagged) LocalAlbums()
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tagged = new HashSet<string>(StringComparer.Ordinal);

        using var cmd = _connection.CreateCommand();
        cmd.CommandText =
            """
            SELECT folder, MIN(album), MIN(album_artist), MIN(artist)
            FROM tracks
            WHERE cloud_adopted = 0
            GROUP BY folder
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            folders.Add(reader.GetString(0));

            var album = reader.IsDBNull(1) ? null : reader.GetString(1);
            var albumArtist = reader.IsDBNull(2) ? null : reader.GetString(2);
            var artist = reader.IsDBNull(3) ? null : reader.GetString(3);

            if (CloudLibraryMirror.TaggedAlbumKey(albumArtist, artist, album) is { } key)
                tagged.Add(key);
        }

        return (folders, tagged);
    }

    /// <summary>Drops adopted rows by the id they were adopted under. These are the duplicates of a
    /// record that this library turns out to have already.</summary>
    private int ForgetAdoptedLocked(IReadOnlyList<string> rpmIds)
    {
        if (rpmIds.Count == 0) return 0;

        var dropped = 0;
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "DELETE FROM tracks WHERE cloud_adopted = 1 AND rpm_id = $gid";
        var id = cmd.Parameters.Add("$gid", SqliteType.Text);

        foreach (var rpmId in rpmIds)
        {
            id.Value = rpmId;
            dropped += cmd.ExecuteNonQuery();
        }

        return dropped;
    }

    /// <summary>
    /// Drops an adopted row whose track this library also holds itself.
    ///
    /// <para>The pass refuses to adopt such a track in the first place. But a row adopted before the
    /// local copy existed (the file downloaded, dropped in by hand, or ripped from the same CD) would
    /// otherwise stay beside the real one for ever. It is matched in the same three ways an adoption
    /// is refused: the id, the path, and the audio on the same release. The audio is asked of the
    /// listing and not of the adopted row, so that this rule and the refusal give one answer, and a
    /// row is never adopted on one pass and dropped on the next.</para>
    /// </summary>
    private int ForgetAdoptedAlsoLocalLocked()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText =
            """
            DELETE FROM tracks
            WHERE cloud_adopted = 1
              AND EXISTS (
                  SELECT 1 FROM tracks AS mine
                  WHERE mine.cloud_adopted = 0
                    AND (mine.rpm_id = tracks.rpm_id
                         OR mine.relative_path = tracks.relative_path)
              )
            """;
        return cmd.ExecuteNonQuery() + ForgetAdoptedLocked([.. HeldOnSameReleaseLocked()]);
    }

    /// <summary>
    /// Puts right a cloud-only row of this library's own whose id the catalogue does not list, when the
    /// catalogue holds the same track under another id: the row takes that id.
    ///
    /// <para>A cloud-only track is played and brought down by asking the store for its id. A row whose id
    /// the store does not hold gets a 404 every time: the player skips it and nothing says why. The
    /// canonical hash is the audio with the tags stripped off, so a catalogue row with the same hash is
    /// the same recording. When it is also on the same release (<see cref="CloudAdoption.SameRelease"/>)
    /// it is the same track, and its id is the one that works.</para>
    ///
    /// <para><b>Otherwise the row is left as it is.</b> A listing of another release is another track:
    /// its id would bring that record's tags into this row. A listing that another row of this library
    /// already holds is that row's track, and two rows with one id would draw the song twice. The row is
    /// not listed again as a copy either: its id is also what a track deleted on another device looks
    /// like from here, and a copy would bring that track back and charge for it.</para>
    ///
    /// <para>A row marked for a copy (<see cref="SplitSharedIdsLocked"/>) is left alone. Its mark is the
    /// one answer for it until the copy is made or its source is gone.</para>
    ///
    /// <para><b>Cloud-only rows only.</b> A row with its file on this disk is put right by the upload
    /// (<c>CloudSyncService.AdoptCloudIdentityAsync</c>), which also writes the id into the file. Changing
    /// only the row here would leave the file naming the old id, and the next scan would read it back.
    /// A cloud-only row has no file to disagree with.</para>
    ///
    /// <para><b>Safe against a listing that is minutes old.</b> The row's own id is missing from the same
    /// listing, so it already names nothing the store holds. The id taken over can only be as wrong as
    /// the one it replaces.</para>
    ///
    /// <para>Call it with the write gate held, inside <paramref name="tx"/>, after the listing is written.
    /// The old id becomes an alias and the playlist entries follow it, as in <see cref="SetRpmId"/>.</para>
    /// </summary>
    /// <returns>How many rows took a new id.</returns>
    private int ResolveUnlistedCloudOnlyLocked(SqliteTransaction tx)
    {
        // One answer per row, from its candidates in this order: the copy at the row's own path, then
        // the lowest id, so every pass picks the same one. The first listing that is the same track
        // and that no other row holds gives the row its id. When there is none, the row is left.
        var moves = new List<(long Id, string? Old, string New)>();
        using (var find = _connection.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText =
                $"""
                SELECT t.id, t.rpm_id, c.rpm_id,
                       EXISTS (SELECT 1 FROM tracks other WHERE other.rpm_id = c.rpm_id AND other.id <> t.id),
                       {ListingPlaceColumns}, {RowPlaceColumns("t")}
                FROM tracks t
                JOIN temp.cloud_listing c ON c.sha = t.content_hash
                WHERE t.cloud_adopted = 0
                  AND t.cloud_state = $cloudOnly
                  AND t.cloud_copy_to IS NULL
                  AND t.content_hash IS NOT NULL AND t.content_hash <> ''
                  AND (t.rpm_id IS NULL
                       OR NOT EXISTS (SELECT 1 FROM temp.cloud_listing own WHERE own.rpm_id = t.rpm_id))
                ORDER BY t.id, (c.rel_path = t.relative_path) DESC, c.rpm_id
                """;
            find.Parameters.AddWithValue("$cloudOnly", (int)CloudState.CloudOnly);

            using var reader = find.ExecuteReader();
            long current = -1;
            var decided = false;
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (id != current)
                {
                    current = id;
                    decided = false;
                }

                if (decided) continue;

                var heldByAnother = reader.GetBoolean(3);
                if (!heldByAnother && ListingPlace(reader, 4).SameReleaseAs(RowPlace(reader, 7)))
                {
                    moves.Add((id, reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2)));
                    decided = true;
                }
            }
        }

        if (moves.Count == 0)
            return 0;

        using var update = _connection.CreateCommand();
        update.Transaction = tx;
        update.CommandText =
            "UPDATE tracks SET rpm_id = $new WHERE id = $id AND cloud_state = $cloudOnly AND cloud_adopted = 0";
        update.Parameters.AddWithValue("$cloudOnly", (int)CloudState.CloudOnly);
        var newId = update.Parameters.Add("$new", SqliteType.Text);
        var rowId = update.Parameters.Add("$id", SqliteType.Integer);

        // Two rows with the same audio would both pick the same id. The first takes it, and the second
        // keeps its own: on a later pass the first holds the listing, and the second is left.
        var taken = new HashSet<string>(StringComparer.Ordinal);
        var renamed = 0;
        foreach (var (id, old, to) in moves)
        {
            if (!taken.Add(to)) continue;

            newId.Value = to;
            rowId.Value = id;
            if (update.ExecuteNonQuery() == 0) continue;

            if (!string.IsNullOrEmpty(old))
                FollowIdChangeLocked(tx, old, to);
            renamed++;
        }

        return renamed;
    }

    /// <summary>What <see cref="SplitSharedIdsLocked"/> did. See <see cref="CloudMirrorResult"/>.</summary>
    private readonly record struct SplitCounts(int Split, int Left, int PathsUnread);

    /// <summary>
    /// Marks each row of this library's own that shares an rpm id with another row for a copy of that
    /// listing under a new id, except the row the listing describes.
    ///
    /// <para>An rpm id is one cloud listing with one set of tags, so rows that share it take turns
    /// writing their tags into it, and each takes the other's back. The row the listing describes keeps
    /// the id (<see cref="SharedIdSplit.Keeper"/>). Each other row gets <c>cloud_copy_from</c> = the
    /// shared id and <c>cloud_copy_to</c> = a new id, and the sync lists the new id as a copy of the same
    /// audio (<see cref="QueryDueForCopy"/>).</para>
    ///
    /// <para><b>The row keeps the shared id until the copy is made.</b> The store lists only the shared
    /// id, so it is the id that plays. <see cref="CompleteCopy"/> gives the row its new id and its own
    /// details once the store lists the copy. A full account or a long time offline leaves the row as it
    /// was, playing.</para>
    ///
    /// <para><b>Only cloud-only rows.</b> A row with its file on this disk has the id written into the
    /// file, and only the upload can change both. A group with such a row is left whole and counted, not
    /// half split. A group whose id the catalogue does not list has nothing to copy from, and is left
    /// and counted too.</para>
    ///
    /// <para><b>A marked row is never the keeper.</b> A pass before the copy is made finds the same group
    /// and chooses the keeper from the rows without a mark, so it marks no row twice and never marks the
    /// row that keeps the id.</para>
    ///
    /// <para>Call it with the write gate held, inside <paramref name="tx"/>, after the listing is written
    /// and after <see cref="ClearStaleCopyMarksLocked"/>.</para>
    /// </summary>
    private SplitCounts SplitSharedIdsLocked(SqliteTransaction tx, IReadOnlyList<CloudTrack> wanted)
    {
        var groups = new Dictionary<string, List<LibraryTrack>>(StringComparer.Ordinal);
        var marked = new HashSet<long>();
        using (var find = _connection.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText =
                """
                SELECT * FROM tracks
                WHERE cloud_adopted = 0 AND peer_adopted = 0
                  AND rpm_id IN (
                      SELECT rpm_id FROM tracks
                      WHERE cloud_adopted = 0 AND peer_adopted = 0 AND rpm_id IS NOT NULL
                      GROUP BY rpm_id HAVING COUNT(*) > 1)
                ORDER BY id
                """;
            using var reader = find.ExecuteReader();
            var copyTo = reader.GetOrdinal("cloud_copy_to");
            while (reader.Read())
            {
                var row = ReadTrack(reader);
                if (!groups.TryGetValue(row.RpmId!, out var group))
                    groups[row.RpmId!] = group = [];
                group.Add(row);
                if (!reader.IsDBNull(copyTo)) marked.Add(row.Id);
            }
        }

        if (groups.Count == 0)
            return default;

        var listed = new Dictionary<string, CloudTrack>(StringComparer.Ordinal);
        foreach (var track in wanted)
            listed.TryAdd(track.RpmId, track);

        using var mark = _connection.CreateCommand();
        mark.Transaction = tx;
        mark.CommandText =
            """
            UPDATE tracks SET cloud_copy_from = $shared, cloud_copy_to = $new
            WHERE id = $id AND rpm_id = $shared AND cloud_adopted = 0 AND cloud_state = $cloudOnly
              AND cloud_copy_to IS NULL
            """;
        mark.Parameters.AddWithValue("$cloudOnly", (int)CloudState.CloudOnly);
        var shared = mark.Parameters.Add("$shared", SqliteType.Text);
        var newId = mark.Parameters.Add("$new", SqliteType.Text);
        var rowId = mark.Parameters.Add("$id", SqliteType.Integer);

        int split = 0, left = 0, unread = 0;
        foreach (var (sharedId, group) in groups)
        {
            if (!listed.TryGetValue(sharedId, out var listing) || !group.All(CanTakeNewId))
            {
                left++;
                continue;
            }

            var unmarked = group.Where(row => !marked.Contains(row.Id)).ToList();
            if (unmarked.Count < 2)
                continue;

            var keeper = SharedIdSplit.Keeper(unmarked, listing);
            foreach (var row in unmarked)
            {
                if (row.Id == keeper) continue;

                // The form the store accepts: a GUID with hyphens.
                shared.Value = sharedId;
                newId.Value = Guid.NewGuid().ToString("D");
                rowId.Value = row.Id;
                if (mark.ExecuteNonQuery() == 0)
                    continue;

                split++;
                if (SharedIdSplit.DetailsFromPath(row.RelativePath) is null) unread++;
            }
        }

        return new SplitCounts(split, left, unread);

        static bool CanTakeNewId(LibraryTrack row) =>
            row.CloudState == CloudState.CloudOnly && !row.CloudAdopted && !row.IsLinked;
    }

    /// <summary>
    /// The rows whose copy mark still applies: a cloud-only row of this library's own that still has the
    /// id it shares (<c>cloud_copy_from</c>), with a new id for its copy (<c>cloud_copy_to</c>). A mark on
    /// any other row is stale: the row was downloaded, adopted, or given another id since.
    /// <see cref="QueryDueForCopy"/>, <see cref="CompleteCopy"/>, <see cref="ClearStaleCopyMarksLocked"/>,
    /// <see cref="QueryRowsWithOwnListing"/>, <see cref="RatingsToSend"/> and
    /// <see cref="AcceptTrackRatings"/> all ask this one condition.
    /// </summary>
    private static readonly string CopyMarkApplies =
        $"""
        cloud_copy_from IS NOT NULL AND cloud_copy_to IS NOT NULL AND cloud_copy_to <> cloud_copy_from
        AND rpm_id = cloud_copy_from AND cloud_adopted = 0 AND cloud_state = {(int)CloudState.CloudOnly}
        """;

    /// <summary>Takes away the copy marks that no longer apply (<see cref="CopyMarkApplies"/>), so that the
    /// sync never asks for a copy that would be refused for ever. Call it with the write gate held,
    /// inside <paramref name="tx"/>, before <see cref="SplitSharedIdsLocked"/>.</summary>
    private void ClearStaleCopyMarksLocked(SqliteTransaction tx)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            $"""
            UPDATE tracks SET cloud_copy_from = NULL, cloud_copy_to = NULL
            WHERE (cloud_copy_from IS NOT NULL OR cloud_copy_to IS NOT NULL) AND NOT ({CopyMarkApplies})
            """;
        cmd.ExecuteNonQuery();
    }

    /// <summary>What this library has adopted so far, by the id it was adopted under. It is bounded by
    /// the catalogue and not by the collection: a machine that holds all its own files adopts nothing
    /// and reads back an empty set.</summary>
    private Dictionary<string, LibraryTrack> AdoptedByRpmId()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM tracks WHERE cloud_adopted = 1";
        using var reader = cmd.ExecuteReader();

        var rows = new Dictionary<string, LibraryTrack>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var row = ReadTrack(reader);
            if (row.RpmId is { Length: > 0 } id)
                rows[id] = row;
        }
        return rows;
    }

    /// <summary>
    /// Puts an adopted row in, unless a row of this library's own is already at that path.
    ///
    /// <para>The conflict clause is the guard. A local row and a cloud row at one path mean that this
    /// machine holds the file. The match should have caught it, and if it did not, the file on the
    /// disk wins over a listing.</para>
    /// </summary>
    private bool InsertAdoptedLocked(LibraryTrack t)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText =
            """
            INSERT INTO tracks (relative_path, folder, file_name, extension, size_bytes,
                                modified_utc_ticks, duration_seconds, title, artist,
                                album_artist, album, genre, track_number, disc_number,
                                disc_count, disc_subtitle, work, movement_name, movement_no,
                                composer, year,
                                channels, sample_rate, bits_per_sample, bitrate_kbps,
                                codec_description, loudness_lufs, true_peak,
                                rpm_id, content_hash, cloud_state, cloud_selected, cloud_pinned,
                                canonical_size_bytes, cloud_synced_utc_ticks, cloud_error,
                                added_utc_ticks, cloud_adopted, cloud_updated_at,
                                favorite, favorited_utc_ticks, advisory,
                                cloud_provider, cloud_linked_state)
            VALUES ($path, $folder, $name, $ext, $size, $mtime, $dur, $title, $artist,
                    $albumartist, $album, $genre, $track, $disc, $disccount, $discsub,
                    $work, $movement, $movementno, $composer, $year,
                    $chan, $rate, $bits, $kbps, $codec, $lufs, $peak,
                    $gid, $hash, $cstate, $csel, $cpin, $csize, $cticks, $cerr,
                    $added, 1, $cloudat, $fav, $favat, $advisory,
                    $provider, $linked)
            ON CONFLICT(relative_path) DO UPDATE SET
                folder = $folder, file_name = $name, extension = $ext, size_bytes = $size,
                duration_seconds = $dur, title = $title, artist = $artist,
                album_artist = $albumartist, album = $album, genre = $genre,
                track_number = $track, disc_number = $disc, disc_count = $disccount,
                -- Which composition each track belongs to, so a classical record adopted from the
                -- catalog is drawn as works with their movements rather than as twenty untitled
                -- tracks. The row has no file here to read them back off.
                work = $work, movement_name = $movement, movement_no = $movementno,
                composer = $composer,
                year = $year, channels = $chan, sample_rate = $rate, bits_per_sample = $bits,
                bitrate_kbps = $kbps, codec_description = $codec,
                -- Only where the catalog has a reading. A row whose loudness the cloud does not know
                -- yet must not have this machine's own measurement wiped by the listing.
                loudness_lufs = COALESCE($lufs, loudness_lufs),
                true_peak = COALESCE($peak, true_peak),
                rpm_id = $gid, content_hash = $hash, cloud_state = $cstate,
                cloud_updated_at = $cloudat,
                -- The listener's mark, as the catalog now states it. Taken on an adopted row without
                -- ceremony: the row has no file and no life of its own here, and the machine that
                -- holds the record is the one that made the mark.
                favorite = $fav, favorited_utc_ticks = $favat,
                -- Only where the catalog states a flag, as with the loudness above.
                advisory = COALESCE($advisory, advisory),
                cloud_provider = $provider, cloud_linked_state = $linked
            WHERE tracks.cloud_adopted = 1
            """;
        BindAdopted(cmd, t);
        return cmd.ExecuteNonQuery() > 0;
    }

    /// <summary>An adopted row, brought up to date with what the catalogue now says. It works by id, so
    /// a record re-filed on the machine that owns it moves here and does not appear twice.</summary>
    private void UpdateAdoptedLocked(long id, LibraryTrack t)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText =
            """
            UPDATE tracks SET
                relative_path = $path, folder = $folder, file_name = $name, extension = $ext,
                size_bytes = $size, duration_seconds = $dur, title = $title, artist = $artist,
                album_artist = $albumartist, album = $album, genre = $genre,
                track_number = $track, disc_number = $disc, disc_count = $disccount,
                -- Which composition each track belongs to, so a classical record adopted from the
                -- catalog is drawn as works with their movements rather than as twenty untitled
                -- tracks. The row has no file here to read them back off.
                work = $work, movement_name = $movement, movement_no = $movementno,
                composer = $composer,
                year = $year, channels = $chan, sample_rate = $rate, bits_per_sample = $bits,
                bitrate_kbps = $kbps, codec_description = $codec,
                loudness_lufs = COALESCE($lufs, loudness_lufs),
                true_peak = COALESCE($peak, true_peak),
                content_hash = $hash, cloud_state = $cstate, cloud_updated_at = $cloudat,
                favorite = $fav, favorited_utc_ticks = $favat,
                -- Only where the catalog states a flag: a catalog that says nothing keeps the row's.
                advisory = COALESCE($advisory, advisory),
                cloud_provider = $provider, cloud_linked_state = $linked
            WHERE id = $id AND cloud_adopted = 1
            """;
        BindAdopted(cmd, t);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    /// <summary>Writes only where a linked row's file is and whether it can be read.</summary>
    private void UpdateLinkedPlaceLocked(long id, LibraryTrack t)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText =
            """
            UPDATE tracks SET cloud_provider = $provider, cloud_linked_state = $linked
            WHERE id = $id AND cloud_adopted = 1
            """;
        cmd.Parameters.AddWithValue("$provider", (object?)t.CloudProvider ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$linked", (int)t.LinkedState);
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    private static void BindAdopted(SqliteCommand cmd, LibraryTrack t)
    {
        BindTrack(cmd, t);
        cmd.Parameters.AddWithValue("$added", t.AddedUtcTicks > 0 ? t.AddedUtcTicks : DateTime.UtcNow.Ticks);
        // The store's own stamp on the row this came from. It tells, next time, whether the catalogue
        // has moved on since this library last agreed with it. See CloudSyncPlan.
        cmd.Parameters.AddWithValue("$cloudat", t.CloudUpdatedAt);
        cmd.Parameters.AddWithValue("$fav", t.IsFavorite ? 1 : 0);
        cmd.Parameters.AddWithValue("$favat", t.FavoritedUtcTicks);
        // Where the file is, for a row from the person's linked storage. Null and Available otherwise.
        cmd.Parameters.AddWithValue("$provider", (object?)t.CloudProvider ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$linked", (int)t.LinkedState);
    }

    /// <summary>Rows adopted from a catalogue that no longer names them: the track was deleted from
    /// the cloud, here or on another install. Its bytes are gone from everywhere this machine can
    /// reach, so the row goes with them.</summary>
    private int ForgetMissingLocked()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText =
            """
            DELETE FROM tracks
            WHERE cloud_adopted = 1
              AND (rpm_id IS NULL
                   OR rpm_id NOT IN (SELECT rpm_id FROM temp.cloud_listing))
            """;
        return cmd.ExecuteNonQuery();
    }
}
