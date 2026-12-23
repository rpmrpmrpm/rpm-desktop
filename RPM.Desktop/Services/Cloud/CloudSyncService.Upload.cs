using RPM.Core.Import;
using RPM.Core.Cloud;
using RPM.Core.Files;
using RPM.Core.Library;
using RPM.Core.Threading;

namespace RPM.Desktop.Services.Cloud;

/// <summary>
/// Sends the collection up: each track with its album art, the renditions the server still owes, and the
/// repairs that a half-finished earlier run left behind.
/// </summary>
public sealed partial class CloudSyncService
{
    /// <summary>What the uploads of one run share.</summary>
    private sealed partial class UploadRun(RpmCloudClient cloud, Func<CloudSpace> space, CancellationToken ct) : IDisposable
    {
        public UploadLanes Lanes { get; } = new(TimeProvider.System);
        public UploadRoom Room { get; } = new(space);
        public UploadConfirmations Confirmations { get; } = new(cloud.ConfirmUploadsAsync, TimeProvider.System, ct);

        /// <summary>Taken while a tag-free copy is made. The copies use the disk and the processor of this
        /// computer, so they do not grow with the number of lanes.</summary>
        public SemaphoreSlim Copies { get; } = new(CopiesAtOnce, CopiesAtOnce);

        public void Dispose() => Copies.Dispose();
    }

    /// <summary>The tracks that are being sent, in the order they started. Only
    /// <see cref="ShowSending"/> touches it, under the lock of the status.</summary>
    private readonly List<(long Id, string Title)> _sending = [];

    /// <summary>Adds a track to the ones being sent, or takes it out. The status names the one that started
    /// last.</summary>
    private void ShowSending(LibraryTrack track, bool sending)
    {
        _live.Change(s =>
        {
            _sending.RemoveAll(t => t.Id == track.Id);
            if (sending)
                _sending.Add((track.Id, track.Title ?? track.FileName));
            return s with { CurrentTitle = _sending.Count > 0 ? _sending[^1].Title : null };
        });
        Changed?.Invoke();
    }

    /// <summary>
    /// Sends one track, from the file on this computer to a row in the account.
    ///
    /// <para>A failure of this track only is written on its row and does not leave this method. What leaves
    /// it stops the whole run: a pause, a full store, and a line that is down.</para>
    /// </summary>
    /// <remarks>The state of the row changes before the first await. The run's loop counts the queue after
    /// this method has given control back, and must not count this track again.</remarks>
    private async Task UploadOneAsync(LibraryDatabase db, LibraryTrack track, UploadRun run, CancellationToken ct)
    {
        // The run's own library, not whichever library is open when this track is reached. A key belongs to
        // the mirror it was read from. Looking it up in a library that has since changed in the settings
        // would name a file in the wrong collection.
        var path = db.Files.PathOf(track);

        if (!File.Exists(path))
        {
            // A row whose bytes are in the store is expected to have no file. That is what offloading is,
            // and another pass may have done it while this track waited in the queue. Describing it as
            // "on disk, not in the cloud" would be wrong in the way that costs most. Sync reads such a row
            // as a track the user deleted, and drops it. That takes the only pointer to the copy in the
            // store with it.
            if (track.CloudState is CloudState.CloudOnly)
                return;

            // Otherwise the file really did go away between being queued and being reached. This is not an
            // error worth reporting. The next sync sets the right state.
            db.SetCloudState(track.Id, CloudState.Local);
            return;
        }

        // A track must have an id before it can have a place in the cloud, because the id is its name
        // there. Sync gives every track an id, so this happens only when the file cannot hold one, or when
        // the import has not reached it yet. The refusal is final only when it repeats, like any other.
        if (!RPM.Core.Metadata.RpmTag.IsId(track.RpmId))
        {
            var sentence = Loc.Get(CloudFailure.NoId);
            db.MarkCloudAttemptFailed(track.Id, sentence, CloudRetrySchedule.AfterFailure(
                new CloudFailureKind(CloudFailure.NoId, Permanent: true),
                sentence, track.CloudError, track.CloudAttempts, DateTime.UtcNow));
            return;
        }

        // Something is writing the file right now: the import, a tag edit, the analysis tags, or another
        // program. ffmpeg would read straight through the write, so the track waits a minute instead. This
        // is not a failure, and it is not shown as one.
        if (FileHandles.IsBeingWritten(path))
        {
            Defer(db, track, "is being written");
            return;
        }

        // Compared after the transcode. A writer can still start between this check and the one above. A
        // file that changed while ffmpeg read it gives a copy that is not the file.
        var stamp = FileStamp.Of(path);

        CanonicalFile? canonical = null;
        db.SetCloudState(track.Id, CloudState.Uploading);
        _jobs.Begin(track.Id, CloudOp.Upload, track.Title ?? track.FileName, track.Album);
        ShowSending(track, sending: true);

        try
        {
            // Both halves are made here, from the file as it is now: the anonymous audio that everyone
            // shares, and the tags that belong only to this user.
            canonical = await CopyForUploadAsync(track, path, run, ct);

            // Written while it was read. The copy may be torn, and its hash would name audio that nobody
            // has. Discard it (the finally block deletes it) and try again once the write is over.
            if (FileStamp.Of(path) != stamp)
            {
                Defer(db, track, "changed while it was being read");
                return;
            }

            // The account may already hold this exact recording, stored by another of the user's installs.
            // The same CD ripped on two machines gives the same canonical audio. Storing it again would add
            // a second catalogue row and a second charge against the same storage. Every record would also
            // show the song twice on the other screens. So take that identity instead. The hashes match, so
            // the two files are the same track.
            if (await AdoptCloudIdentityAsync(db, track, path, canonical.Sha256, canonical.SizeBytes, ct))
            {
                _jobs.Complete(track.Id, canonical.SizeBytes);
                return;
            }

            // The second limit: a store with room, but not room for this track beside the ones under way. The
            // run stops here rather than sending it. The server would refuse the track at the confirmation,
            // after the upload, having used the user's connection for all of it.
            //
            // This is not a per-track skip. A track that does not fit means the queue has reached the
            // limit. Walking the rest of the library to find a smaller track is the same wasted pass under
            // another name. Room is checked again on the next run, when the numbers are fresh.
            using var place = await run.Room.ReserveAsync(canonical.SizeBytes, ct)
                ?? throw new OperationCanceledException(ct);

            // The file's own tags (with the row's edits, for a file rpm writes no tags into), plus the one
            // mark that the file cannot carry: whether the listener has made this song a favourite. That
            // mark belongs to the row. The sidecar is the private part of the upload, so a library rebuilt
            // from the cloud gets its favourites back.
            var sidecar = TagSidecar.FromRow(path, track, db.Root)
                .WithFavorite(track.IsFavorite, track.FavoritedUtcTicks);

            _jobs.Stage(track.Id, CloudStage.Uploading, 0.55);
            var sent = await _cloud.SendUploadAsync(
                track.RpmId!, canonical, sidecar, new FileInfo(path).Length, PlayClock.Seconds(track.AddedUtcTicks),
                run.Lanes.Sent, ct);
            var quota = await run.Confirmations.ConfirmAsync(sent);

            // What the store says it holds now. This is the number that the next track is measured against,
            // so it is written before the room of this track is given back.
            _live.Change(s => s with
            {
                UsedBytes = quota.UsedBytes,
                QuotaBytes = quota.QuotaBytes,
                Unlimited = quota.Unlimited,
            });
            place.Dispose();

            // Before the row says Synced. An import into the cloud alone deletes the file as soon as it says
            // so, and the cover can be inside the file.
            await UploadAlbumArtAsync(path, PictureFolder(db, track), sidecar, ct);

            db.MarkSynced(track.Id, canonical.Sha256, canonical.SizeBytes, DateTime.UtcNow.Ticks);

            // The confirmation asked for the 128 kbit/s copy, so the catch-up pass has nothing to ask.
            db.NoteRenditions(track.Id, DateTime.UtcNow.Ticks);

            if (sent.Deduplicated)
                _log.LogInformation("[Cloud] Already in the store, linked not uploaded: {Path}", track.RelativePath);

            // The local file stays where it is. An upload is a second copy, never a move. rpm does not
            // remove the user's music, and a track that is in both places costs only disk space.
            _jobs.Complete(track.Id, canonical.SizeBytes);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            db.SetCloudState(track.Id, CloudState.Queued);   // Paused mid-flight: back in the line.
            _jobs.Abandon(track.Id);                         // Neither done nor refused: not kept as history.
            throw;
        }
        catch (CloudQuotaExceededException)
        {
            db.SetCloudState(track.Id, CloudState.Queued);
            _jobs.Abandon(track.Id);
            throw;   // Stops the whole run, not just this track.
        }
        catch (CloudOfflineException)
        {
            // The gate refused a request, so the server saw nothing. This is not an attempt and not a
            // failure: the track goes back in the line as it was, with no error and no report to send.
            db.SetCloudState(track.Id, CloudState.Queued);
            _jobs.Abandon(track.Id);
            throw;   // Stops the run. The next kick, or the line coming back, starts it again.
        }
        catch (Exception ex)
        {
            // A failure on a file that was still being written says nothing about the file itself. Without
            // this check, whole imported albums would be refused for good. The import or a tag edit was still
            // writing them, ffmpeg read half a file, and the refusal was recorded as a fault in the audio.
            if (FileStamp.Of(path) != stamp || FileHandles.IsBeingWritten(path))
            {
                _log.LogInformation(ex, "[Cloud] {Path} failed while it was being written", track.RelativePath);
                Defer(db, track, "was being written when the upload failed");
                return;
            }

            _log.LogWarning(ex, "[Cloud] Upload failed: {Path}", track.RelativePath);

            // Too much at once can be the cause, so fewer tracks are sent at the same time from here on.
            if (RPM.Core.Net.TransientHttp.GotNoAnswer(ex))
                run.Lanes.NoAnswer();

            // What the user sees and what the queue does next are two different readings of the same
            // failure. The row stores a short message for the user, not the exception text. Exception text
            // would put ffmpeg's error output in front of a user who asked for their music to be backed up.
            // It would also send a file that cannot be encoded round the retry schedule again and again, at
            // every launch.
            var failure = CloudFailure.Classify(ex.Message);
            var sentence = Loc.Get(failure.MessageKey);
            db.MarkCloudAttemptFailed(
                track.Id,
                sentence,
                CloudRetrySchedule.AfterFailure(
                    failure, sentence, track.CloudError, track.CloudAttempts, DateTime.UtcNow));
            _jobs.Fail(track.Id, sentence, CloudFailure.InFull(ex));
        }
        finally
        {
            if (canonical is not null)
                try { File.Delete(canonical.Path); } catch { }

            ShowSending(track, sending: false);
        }
    }

    /// <summary>
    /// Makes the tag-free copy of a track, when it is its turn. The caller owns the copy and deletes it.
    ///
    /// <para>The chip is told that this step is happening, apart from the upload. They can be minutes apart
    /// on a large FLAC, and they fail for different reasons. A copy that stalls is a fault on this machine,
    /// and an upload that stalls is a fault on the connection. The fractions are the split between the two
    /// steps. They are not measured.</para>
    /// </summary>
    private async Task<CanonicalFile> CopyForUploadAsync(
        LibraryTrack track, string path, UploadRun run, CancellationToken ct)
    {
        if (!await Cancellable.WaitAsync(run.Copies, ct))
            throw new OperationCanceledException(ct);
        try
        {
            // The store can fill up while this track waits for its turn. The copy would be made for nothing.
            if (Status.Space.IsFull)
                throw new CloudQuotaExceededException(Status.UsedBytes, Status.QuotaBytes);

            _jobs.Stage(track.Id, CloudStage.Transcoding, 0.15);
            return await CanonicalAudio.CreateAsync(path, Path.Combine(Path.GetTempPath(), "rpm-cloud"), ct);
        }
        finally
        {
            run.Copies.Release();
        }
    }

    /// <summary>Puts a track whose file was written during its upload back in the queue, to be tried again
    /// in a minute. No failure is counted, and nothing is written to the failure log. The job leaves the
    /// chip as abandoned.
    /// </summary>
    private void Defer(LibraryDatabase db, LibraryTrack track, string why)
    {
        db.DeferCloudUpload(track.Id, CloudRetrySchedule.NextAttemptTicks(0, DateTime.UtcNow));
        _jobs.Abandon(track.Id);
        _log.LogInformation("[Cloud] {Path} {Why}, upload deferred", track.RelativePath, why);
    }

    /// <summary>Takes over the id that the account already stores this recording under, rather than
    /// uploading a second copy of it.
    ///
    /// <para>This is what "an album is a set of files" means once a user has two computers. The canonical
    /// hash is the audio with the tags stripped off. So two rips of one CD by the same encoder match
    /// exactly, and the second machine has nothing to add by storing them again. The file is stamped with
    /// the cloud's id, so the mirror, the file and the store all name the track the same way from then on.
    /// </para>
    ///
    /// <para>Nothing is claimed that is not known. The hash comes from this machine's own transcode of its
    /// own file, and it is the store's key. A file that cannot be stamped is uploaded as itself.</para>
    ///
    /// <para>Only a copy on the same record is taken over. The same audio on another record (an album
    /// track that is also on a compilation) is uploaded as itself. Sharing that copy's id would share its
    /// catalogue row, and the next sync would write the other record's album and track number into this
    /// file. See <see cref="CloudAdoption.CopyOfSameRelease"/>.</para>
    /// </summary>
    /// <returns>True when the row now stands as synced under somebody else's id and the upload
    /// is not needed.</returns>
    private async Task<bool> AdoptCloudIdentityAsync(
        LibraryDatabase db, LibraryTrack track, string path, string sha256, long canonicalSize,
        CancellationToken ct)
    {
        var copies = _mirror.KnownCopies(sha256);
        var theirs = CloudAdoption.CopyOfSameRelease(copies, track);

        if (theirs is null && copies is [var other, ..])
        {
            _log.LogInformation(
                "[Cloud] {File} has the same audio as {Id} on another record ({Count} stored), so it is sent as itself",
                track.FileName, other.RpmId, copies.Count);
            return false;
        }

        if (!CloudAdoption.WorthVerifying(theirs, track.RpmId)) return false;

        // Asked before anything is written down, not only before a file is deleted.
        //
        // The whole decision rests on a hash index built from a catalogue listing that can be ten minutes
        // old. Adopting marks the track as in the cloud without sending a byte. So a stale answer would
        // write a row that says "backed up" about music the store does not have. Nothing corrects that
        // afterwards, because the catalogue pass skips ids that the listing does not contain. The library
        // would show the record as safe for ever.
        _jobs.Stage(track.Id, CloudStage.Verifying, 0.5);

        var stamped = track with { RpmId = theirs, ContentHash = sha256 };
        var vouches = Vouched(await VerifyAsync([stamped], ct), stamped);

        if (!CloudAdoption.MayAdopt(theirs, track.RpmId, vouches))
        {
            _log.LogInformation(
                "[Cloud] {File} looked like a copy of {Id}, but the store does not hold that any more — sending it as itself",
                track.FileName, theirs);
            return false;
        }

        // Taking that id means writing it into the file. A kept file is never written, so it is sent as
        // itself.
        if (RPM.Core.Library.KeptFiles.Covers(path) || !RPM.Core.Metadata.TagReader.WriteRpmId(path, theirs!))
            return false;

        db.SetRpmId(track.Id, theirs!);
        db.MarkSynced(track.Id, sha256, canonicalSize, DateTime.UtcNow.Ticks);

        _log.LogInformation(
            "[Cloud] {File} is already in the cloud under {Id} — the copy up there is this track, so nothing was sent",
            track.FileName, theirs);

        return true;
    }

    /// <summary>The folder of a row's album pictures: its key's folder in the library folder.</summary>
    private static string? PictureFolder(LibraryDatabase db, LibraryTrack track) =>
        Path.GetDirectoryName(db.Files.InFolder(track.RelativePath));

    /// <summary>
    /// Puts the album's cover in the cloud, once per album per run.
    ///
    /// <para>The sidecar cannot carry this. It records the art <em>embedded in the file</em>, because that
    /// is what a restore has to write back. The library shows embedded art or the album folder's image, and
    /// most ripped albums have only the second. Without this, an album whose cover is on screen right now
    /// reaches the cloud with nothing. That is what the phone showed.</para>
    ///
    /// <para>Best effort throughout. A sleeve that will not upload must never fail a track that did. The
    /// audio is the thing being backed up.</para>
    /// </summary>
    /// <param name="pictureFolder">The album's folder in the library folder (<see cref="PictureFolder"/>).
    /// For a file kept outside the library folder it holds the cover chosen in rpm, and it is not the
    /// folder the file is in.</param>
    private async Task UploadAlbumArtAsync(string path, string? pictureFolder, TagSidecar sidecar, CancellationToken ct)
    {
        var albumKey = AlbumArt.KeyForTrack(sidecar.AlbumArtist, sidecar.Artist, sidecar.Album);

        // Checked per run, not per session. A user who fixes a cover and syncs again should see it
        // replaced.
        if (!_artDone.TryAdd(albumKey, true))
            return;

        try
        {
            if (AlbumArt.ForFile(path, pictureFolder) is { } cover)
            {
                if (await _cloud.UploadAlbumArtAsync(albumKey, cover, ct))
                    _log.LogInformation("[Cloud] Album art for {Album} ({Source}, {Bytes} bytes)",
                        sidecar.Album, cover.Source, cover.Bytes.Length);
                else
                    _log.LogInformation(
                        "[Cloud] No album art worth storing for {Album} — {Bytes} bytes from {Source}",
                        sidecar.Album, cover.Bytes.Length, cover.Source);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The track is backed up either way. This is only the sleeve, so it is logged rather than
            // treated as a failed upload. It is never silent, because an album with no cover in the cloud
            // would otherwise leave no trace at all.
            _log.LogWarning(ex, "[Cloud] Could not store album art for {Album}", sidecar.Album);
        }

        await UploadDiscLabelAsync(pictureFolder, sidecar, ct);
    }

    /// <summary>
    /// Puts the album's disc label (disc.png in the album folder) in the cloud, with the cover.
    ///
    /// <para>It must be sent here and not left to <see cref="RepairAlbumArtAsync"/>. The line above adds
    /// the album to <c>_artDone</c>, and the repair pass skips every album in that set. So in the run that
    /// uploads a new album, the repair pass never looks at its disc label. The repair pass is not run again
    /// in that session unless more music uploads, so the phone would show the plain disc until the app
    /// restarts.</para>
    /// </summary>
    private async Task UploadDiscLabelAsync(string? pictureFolder, TagSidecar sidecar, CancellationToken ct)
    {
        if (pictureFolder is not { Length: > 0 } || !Directory.Exists(pictureFolder))
            return;

        try
        {
            if (AlbumArt.DiscForFolder(pictureFolder) is not { } disc)
                return;

            var discKey = AlbumArt.DiscKeyForTrack(sidecar.AlbumArtist, sidecar.Artist, sidecar.Album);
            if (await _cloud.UploadAlbumArtAsync(discKey, disc, ct))
                _log.LogInformation("[Cloud] Disc label for {Album} ({Bytes} bytes)",
                    sidecar.Album, disc.Bytes.Length);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "[Cloud] Could not store the disc label for {Album}", sidecar.Album);
        }
    }

    /// <summary>
    /// Sends up the sleeves of albums that are in the cloud without one.
    ///
    /// <para>Art is stored only while a track uploads. So an album whose cover failed at that time keeps
    /// no record of the failure, and it is never tried again. It sits in the cloud with no cover, and the
    /// phone draws a blank square. This happened because the content type of an embedded <c>image/jpg</c>
    /// cover was sent as it was, into a slot signed for <c>image/jpeg</c>.</para>
    ///
    /// <para>One listing of what is already stored, then at most <see cref="ArtRepairPerRun"/> uploads. So
    /// a library with hundreds of missing covers heals over a few runs, not in one sync that takes an
    /// afternoon. Best effort throughout. This is about the sleeve, not the music.</para>
    /// </summary>
    private const int ArtRepairPerRun = 25;

    /// <summary>How many tracks the store is asked about in one run. That is five requests to check them and
    /// five to ask for their renditions. A larger library is caught up over a few runs.</summary>
    private const int RenditionsPerRun = 1000;

    /// <summary>
    /// Asks the store to make the free rate for tracks that were uploaded without it.
    ///
    /// <para>The store is asked first whether it has each track, because a row can say Synced about a track
    /// that the account does not have. Such a row is put right (<see cref="PutBackDenied"/>).</para>
    ///
    /// <para>Best effort and silent. A track with no stored rendition plays as normal: the server encodes it
    /// while it streams. A request that fails writes nothing down, and the next run asks again.</para>
    ///
    /// <para>The mirror records which tracks are done (<c>renditions_utc_ticks</c>). So a library that is
    /// already caught up sends no request here.</para>
    /// </summary>
    private async Task AskForRenditionsAsync(LibraryDatabase db, CancellationToken ct)
    {
        if (!_auth.IsLoggedIn) return;

        var rows = db.CloudTracksWithLocalFiles(RenditionsPerRun);
        if (rows.Count == 0) return;

        try
        {
            var verdicts = await _cloud.VerifyAsync([.. rows.Select(r => r.RpmId)], ct);

            // A track the store gave no answer about is in neither list, so nothing is written about it.
            var answered = rows.Where(r => verdicts.ContainsKey(r.RpmId)).ToList();
            var denied = answered.Where(r => CloudRowRepair.Denied(verdicts[r.RpmId])).ToList();
            var asked = answered.Where(r => !CloudRowRepair.Denied(verdicts[r.RpmId])).ToList();

            var (ready, queued) = await _cloud.RequestTranscodeAsync(
                [.. asked.Select(r => r.RpmId)], RPM.Fingerprint.AudioLadder.FreeKilobits, ct);
            foreach (var row in asked)
                db.NoteRenditions(row.Id, DateTime.UtcNow.Ticks);

            if (asked.Count > 0)
                _log.LogInformation(
                    "[Cloud] Asked for the renditions of {Count} tracks: {Ready} are there, {Queued} will be made",
                    asked.Count, ready, queued);

            if (denied.Count > 0)
                PutBackDenied(db, denied, verdicts);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "[Cloud] Could not ask for renditions");
        }
    }

    /// <summary>
    /// Puts right the rows that say the cloud has a track, when the store says that the account has none
    /// under that id. Left alone, the library goes on showing a record as backed up that is not.
    ///
    /// <para>Two very different things look like this. Either the account holds this exact audio under
    /// another name (a row whose id drifted, which is put right without saying anything about the account),
    /// or it has never heard of the audio at all (which is where the ceiling and the warning below belong).
    /// The run's own catalogue tells them apart. A hash index that is minutes old can only be wrong in the
    /// cheap direction. The upload path asks the store about the id before it takes it over, so a stale "yes"
    /// costs one upload, not a wrong row.</para>
    /// </summary>
    private void PutBackDenied(
        LibraryDatabase db,
        IReadOnlyList<(long Id, string RpmId, string RelativePath, string? Title, string? Album, string? ContentHash)> rows,
        IReadOnlyDictionary<string, CloudVerification> verdicts)
    {
        var putBack = 0;
        var denied = 0;
        var renamed = 0;

        _jobs.StartBatch(CloudOp.Upload);
        try
        {
            foreach (var (id, rpmId, relativePath, title, album, contentHash) in rows)
            {
                // The row as it is now. A row without its file has nothing to upload again.
                if (db.FindById(id) is not { } row || !File.Exists(db.Files.PathOf(row)))
                    continue;

                _jobs.Begin(id, CloudOp.Upload, title ?? Path.GetFileName(relativePath), album);

                if (CloudRowRepair.ExplainedByTheCatalog(rpmId, _mirror.KnownId(contentHash)))
                {
                    // Put back where it was before anybody offered it. The queue takes it from there if it
                    // still belongs, and the upload takes over the id that the store has.
                    db.SetCloudState(id, CloudRowRepair.PutBackAs);
                    _jobs.Fail(id, Loc.Get("Cloud_TrackNotInCloud"),
                        $"The store holds this audio under {_mirror.KnownId(contentHash)}, not under {rpmId}.");
                    _log.LogWarning(
                        "[Cloud] {Path} is in the cloud under {Theirs}, not under {RpmId} which " +
                        "this row asked about — back in the line, and the upload takes that id over",
                        relativePath, _mirror.KnownId(contentHash), rpmId);
                    renamed++;
                    continue;
                }

                denied++;
                _jobs.Fail(id, Loc.Get("Cloud_TrackNotInCloud"), $"The store has no track under {rpmId}.");

                // Past the ceiling, the rows are left exactly as they are until somebody has looked. This many
                // denials in one run is not a handful of bad rows. See CloudRowRepair.MostPerRun.
                if (!CloudRowRepair.BelongsBackInTheQueue(row.CloudState, verdicts[rpmId], putBack))
                    continue;

                db.SetCloudState(id, CloudRowRepair.PutBackAs);
                _log.LogWarning(
                    "[Cloud] {Path} said it was in the cloud, but the account has no track under {RpmId} — it goes back in the line",
                    relativePath, rpmId);
                putBack++;
            }
        }
        finally
        {
            _jobs.EndBatch();
        }

        if (putBack > 0)
            _log.LogWarning(
                "[Cloud] {Count} tracks said they were in the cloud and are not — back in the line", putBack);

        // This is a different fault with a different cure, so it is logged apart from the line above. These
        // tracks are in the cloud, under ids that their rows have lost. Nothing is missing, and nothing
        // will be uploaded twice. The upload pass takes the store's id over (CloudAdoption) and sends
        // nothing.
        if (renamed > 0)
            _log.LogInformation(
                "[Cloud] {Count} tracks are in the cloud under ids their rows had lost — back in the line to take them over",
                renamed);

        // The account is the cause, not the rows. This is said loudly, and the response is to do nothing.
        // Re-uploading a whole collection because the store answered "no" to everything is the one outcome
        // to avoid, even more than a stale row.
        if (CloudRowRepair.SomethingIsWrongWithTheAccount(denied))
        {
            _live.Change(s => s with { LastError = new CloudTrouble.ManyTracksMissing() });
            _log.LogError(
                "[Cloud] The store says it holds none of {Count} tracks this library believes are up there. " +
                "Nothing more has been changed — this is an account or a connection, not a row",
                denied);
            Changed?.Invoke();
        }
    }

    /// <summary>How many rows are reconciled per sync run. This is five requests' worth of catalogue rows.
    /// It is enough for an ordinary library to be caught up in one run. The cap stops a first run over a
    /// library that has drifted for a year from making many requests in a burst. Rows left over are found
    /// again on the next run, because the answer is read from the server, not remembered here.
    /// </summary>
    private const int CatalogPushPerRun = 500;

    /// <summary>How many sidecars are rewritten per run. This is far smaller than the catalogue cap, on
    /// purpose. A catalogue row is a dozen short fields. A sidecar holds the file's whole tag set, with its
    /// cover encoded inside it, so each one is megabytes.
    /// </summary>
    private const int SidecarPushPerRun = 40;

    /// <summary>Makes the cloud agree with the library again: what tracks are called, where they are
    /// filed, what the files are, and the private tag data that a restore rebuilds them from.
    ///
    /// <para><b>This is the only thing that carries an edit off this machine.</b> A track's names are
    /// written exactly once, by its first upload. An upload that matches an encoding somebody already has
    /// never reaches that write. Retagging a file does not change its canonical audio, so it causes no
    /// upload at all. Correcting a misspelled artist, retitling a track, or re-filing the whole library
    /// under a new naming template would otherwise never leave the desktop. Every phone would keep drawing
    /// the library as it was on the day it was uploaded.</para>
    ///
    /// <para>The work is decided by comparison rather than by dirty flags. See <see
    /// cref="CatalogReconciler"/> for why that is the right approach when there are several unrelated edit
    /// paths in the app. It also means that a library which drifted under an older build repairs itself.
    /// </para>
    ///
    /// <para>Best-effort and silent, like the rest of the catch-up work. Whatever does not get through is
    /// found again on the next run.</para>
    /// </summary>
    private async Task RefreshCatalogAsync(LibraryDatabase db, CancellationToken ct)
    {
        if (!_auth.IsLoggedIn) return;

        CloudListing listing;
        try
        {
            listing = await CloudListing.ReadAsync(c => _cloud.ListAsync(CloudShelf.Own, c), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogDebug(ex, "[Cloud] Could not read the catalog to refresh it");
            return;
        }

        // The listing is the whole catalogue and it is in hand. The records that this machine does not have
        // are as much a part of the user's library as the ones it does. So they are adopted here, rather
        // than waiting for the mirror service's own clock to come round.
        var cloud = _mirror.Adopt(listing, ct);

        await SyncMetadataAsync(db, cloud, ct);
    }

    /// <summary>The metadata half of a sync, over a catalogue that somebody has already read. It decides
    /// who is right about each track, what has to be sent, and what has to be taken in.
    ///
    /// <para>This is kept separate from the upload run. An install that sends nothing still draws the
    /// cloud's records, can still be edited, and still has to hear about corrections made elsewhere.
    /// Hanging this off "is there anything to upload" left such an install unaware of changes. It now runs
    /// whenever the catalogue is read, by whoever reads it. See <see
    /// cref="CloudMirrorService.CatalogRead"/>.</para>
    ///
    /// <para><b>One pass at a time.</b> Two callers reach this: the upload run (<see
    /// cref="RefreshCatalogAsync"/>) and the mirror's catalogue read (<see cref="MetadataOnlyPassAsync"/>).
    /// The second checks that no run is going, but a kick can start one just after that check. Then two
    /// passes would write the same rows and the same sidecars, and could stamp a row with an older time
    /// after a newer one. A pass that finds another one running returns. That pass is doing the same work,
    /// and the next catalogue read comes round within a few minutes.</para>
    /// </summary>
    private async Task SyncMetadataAsync(LibraryDatabase db, IReadOnlyList<CloudTrack> cloud, CancellationToken ct)
    {
        if (!await _metadataPass.WaitAsync(0, ct))
            return;

        try
        {
            await SyncMetadataOnceAsync(db, cloud, ct);
        }
        finally
        {
            _metadataPass.Release();
        }
    }

    /// <summary>Held by the metadata pass that is running, if one is. See <see cref="SyncMetadataAsync"/>.
    /// This is not disposed. It never allocates a wait handle, and a pass may still be releasing it while
    /// the service is being disposed.</summary>
    private readonly SemaphoreSlim _metadataPass = new(1, 1);

    /// <summary>The pass itself. Reached only through <see cref="SyncMetadataAsync"/>, which holds
    /// <see cref="_metadataPass"/> for it.</summary>
    private async Task SyncMetadataOnceAsync(LibraryDatabase db, IReadOnlyList<CloudTrack> cloud, CancellationToken ct)
    {
        var root = db.Root;

        // Taken before the rows are read. Every stamp that this pass writes for this machine's side of a
        // row is this time. So an edit made while the pass is running is newer than the stamp, and it still
        // reads as changed here afterwards.
        var readAt = DateTime.UtcNow.Ticks;

        // Both kinds of row that this library has an opinion about: the tracks it holds, and the tracks it
        // has only in the cloud. The second kind matters, because those can be edited here too. A retitled
        // track, or a re-filed record with no local file, is a correction like any other. The mirror is the
        // only place it exists until this pass sends it. A row waiting for its copy is not read: the
        // listing under its id describes another row. See QueryRowsWithOwnListing.
        //
        // Who is right about each track, this library or the store. This is decided per row, in both
        // directions. See CloudSyncPlan for why neither machine's clock is ever compared with the other's,
        // and why the machine in front of the user wins a genuine tie.
        var mine = db.QueryRowsWithOwnListing(limit: 200_000);

        // The record that each of those folders is, so the rows going up carry the pressing the album is
        // linked to. One query for the whole pass, rather than a lookup per track. An album's rows all read
        // the same answer, and there are far fewer albums than tracks.
        var albums = db.GetAlbumMetaMany(
            mine.Select(t => t.Folder).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase));

        var plan = CloudSyncPlan.Make(mine, cloud, CatalogPushPerRun, albums);

        // Corrections made elsewhere come in first. A row taken in is a row this machine has nothing more
        // to say about. Doing it the other way round would push the stale wording up, and then immediately
        // read it back down.
        var pulled = await ApplyPullsAsync(db, root, plan.Pull, ct);

        var pushFailed = false;
        if (plan.Push.Count > 0)
        {
            // What each row is being sent for. A push that keeps coming back for the same row means a field
            // that one side writes and the other cannot read back. The count on its own cannot tell that
            // apart from a library that is genuinely being corrected.
            if (_log.IsEnabled(LogLevel.Debug))
            {
                var listed = cloud.ToDictionary(t => t.RpmId, StringComparer.Ordinal);
                foreach (var row in plan.Push)
                    if (listed.TryGetValue(row.RpmId, out var theirs))
                        _log.LogDebug("[Cloud] {RpmId} disagrees on {Fields}",
                            row.RpmId, CatalogReconciler.Explain(row, theirs));
            }

            try
            {
                var pushed = await _cloud.PushCatalogAsync(plan.Push, ct);
                if (pushed.Updated > 0)
                {
                    _log.LogInformation("[Cloud] Brought {Count} catalog rows up to date", pushed.Updated);

                    // The store now says what this machine says, on both clocks. The second of those is the
                    // reason the push hands its stamps back. A write moves the store's stamp. A machine
                    // that recorded the stamp from the listing it read at the top of the run would see the
                    // next listing as another machine's change, on every run, for every row it had ever
                    // corrected. That turned one unfixable difference into rows that were pulled and pushed
                    // again at every start.
                    //
                    // A server that predates the per-row stamps sends none, and those rows fall back to the
                    // listing's own stamps. This is the older behaviour, kept for that server.
                    var sent = plan.Push.Select(r => r.RpmId).ToHashSet(StringComparer.Ordinal);

                    // A row that still owes its sidecar takes the store's stamp only. Its local stamp is
                    // the one record that the sidecar has not gone up. The sidecar passes below handle far
                    // fewer rows than this push sends, at most 40 and 20 per run. See
                    // CloudSyncPlan.OwesSidecar.
                    //
                    // The other rows are stamped with readAt, not with the time now. What went up is the
                    // row as it was read. An edit made since then is later than readAt, so it still reads
                    // as changed here. If the row were stamped with the current time, that edit would read
                    // as already sent, and a pull could overwrite it.
                    foreach (var track in mine)
                        if (track.RpmId is { Length: > 0 } id && sent.Contains(id))
                        {
                            var wrote = pushed.Stamps.TryGetValue(id, out var s) ? s : StampOf(cloud, id);
                            if (CloudSyncPlan.OwesSidecar(track))
                                db.NoteCloudStamp(track.Id, wrote);
                            else
                                db.NoteCloudInStep(track.Id, wrote, readAt);
                        }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                pushFailed = true;
                _log.LogWarning(ex, "[Cloud] Could not push the catalog");
            }
        }

        // Tracks whose file is in the person's Dropbox or OneDrive go to their own routes: the store does
        // not take a catalogue push or a sidecar for them. See CloudSyncDecision.Linked.
        if (plan.Linked.Count > 0)
        {
            var linked = await LinkedPushSender.SendAsync(_cloud, db, mine, plan.Linked, readAt, ct);
            if (linked.Sent > 0)
                _log.LogInformation("[Cloud] Sent changes to {Count} linked tracks", linked.Sent);
            foreach (var (id, error) in linked.Failed)
                _log.LogWarning(error, "[Cloud] Could not send the changes to linked track {RpmId}", id);
        }
        LinkedPushSender.Settle(db, mine, plan.LinkedSettled, readAt);

        await RefreshSidecarsAsync(db, plan.Sidecars, ct);

        // Only the cloud-only rows that this run actually corrected are handled here. The pass
        // compares each sidecar with the row, which means downloading it. A sidecar is the file's whole tag
        // set, with its cover encoded inside it. So handing the pass every offloaded track would cost a
        // request to the service, a fetch from storage, and about a megabyte, for every cloud-only track, on
        // every run. The cap only limits what is written, so a library with nothing to edit would fetch
        // everything and write nothing. A row that nobody edited cannot have a sidecar to patch, so this is
        // the list of the rows that somebody did edit.
        //
        // The rows edited here whose sidecar is still owed from an earlier run are included too, once the
        // catalogue agrees with them. The push above sends up to 500 rows, and this pass fetches 20.
        // Without the earlier rows, the rest of a large edit would never reach a sidecar. The plan decides
        // which rows qualify. See CloudSyncDecision.CloudOnlySidecars. A row that the push failed to send
        // waits as well. Patching its sidecar and stamping it would leave the catalogue behind with nothing
        // saying so.
        var corrected = plan.Push.Select(row => row.RpmId).ToHashSet(StringComparer.Ordinal);
        var due = plan.CloudOnlySidecars
            .Where(id => !(pushFailed && corrected.Contains(id)))
            .ToHashSet(StringComparer.Ordinal);
        await RefreshCloudOnlySidecarsAsync(
            db,
            [.. mine.Where(t => t.CloudState == CloudState.CloudOnly && t.RpmId is { Length: > 0 } id && due.Contains(id))],
            readAt, ct);

        // And the marks on whole records, which have no catalogue row to ride on. This is the same pass,
        // because it asks the same question about a bigger thing. See CloudSyncService.AlbumMarks.
        await SyncAlbumMarksAsync(db, ct);

        // Play history is handled the same way. These rows belong to the listener, not to the music, and
        // they are kept in step between the listener's machines. See CloudSyncService.Plays.
        await SyncPlaysAsync(db, ct);

        // The listening log, one row per listen, after the plays, which name this library's device. See
        // CloudSyncService.Listens.
        await SyncListensAsync(db, ct);

        // How often each list has been played, beside the listening log and under the same device. See
        // CloudSyncService.ListPlays.
        await SyncListPlaysAsync(db, ct);

        // What the listener said about the generated lists here, for the lists the store cuts. See
        // CloudSyncService.ListSayings.
        await SyncListSayingsAsync(db, ct);

        // What the catalogues said about the albums here, so the lists the store cuts group records as this
        // library does. See CloudSyncService.AlbumCatalogue.
        await SyncAlbumCatalogueAsync(db, ct);

        // Song ratings, on a pass of their own beside the plays. See CloudSyncService.Ratings.
        await SyncRatingsAsync(db, cloud, ct);

        // Radio listens are handled the same way. See CloudSyncService.StationListens.
        await SyncStationListensAsync(ct);

        // Saved stations are kept in step in the same way. See CloudSyncService.StationFavorites.
        await SyncStationFavoritesAsync(ct);

        // Playlists made somewhere else, on a phone or on another of the user's computers, are pulled here.
        //
        // This happens here, not beside the push, and the difference matters. The push runs once per
        // session, and again after any run that uploaded. That is right for it, because a playlist this
        // machine owns only changes when this machine changes it. Taking playlists in is the opposite. It
        // is news from elsewhere, and a computer left on all day would never hear about it. The album marks
        // are read on every pass for the same reason.
        //
        // This must come after ApplyPullsAsync above. A playlist is taken in whole or not at all. So the
        // pass that brings down the songs of a phone-made playlist is also the pass that can take the
        // playlist itself. See CloudPlaylistIntake.
        await PullCloudPlaylistsAsync(db, ct);

        // The rows taken in have changed, and the mirror pass has already read past them. Read the mirror
        // once more, so that the catalogue's stamps for those rows are the ones this library now holds.
        if (pulled > 0)
            await _mirror.RefreshAsync(force: true, ct);
    }

    /// <summary>
    /// The store's stamp on a row, as the listing read by this run showed it.
    ///
    /// <para>This is the OLD stamp, not the current time. The push has just written the row, so the store's
    /// stamp is newer than anything this machine can know without asking again. Recording the stamp that
    /// was seen means the next listing reads as changed since the push's own write. The comparison then
    /// finds nothing to do, because by then the two agree. Claiming a stamp that was never seen would be
    /// the one way to miss somebody else's edit that landed in the same second.</para>
    /// </summary>
    private static long StampOf(IReadOnlyList<CloudTrack> cloud, string rpmId)
        => cloud.FirstOrDefault(t => string.Equals(t.RpmId, rpmId, StringComparison.Ordinal))
                ?.UpdatedAt ?? 0;

    /// <summary>How many cloud-only sidecars are patched per run. A sidecar holds the file's whole tag set,
    /// with its cover encoded inside it, so this number is kept small. The pass only has work to do just
    /// after somebody edited a record that this machine does not hold.</summary>
    private const int CloudOnlySidecarsPerRun = 20;

    /// <summary>
    /// Writes an edit made to a cloud-only track into the sidecar that the store keeps beside it.
    ///
    /// <para>The catalogue push above is what every device draws. The sidecar is what a download
    /// eventually writes into the file. Without this, correcting a misspelled artist on a record that is
    /// only in the cloud would look right everywhere, and then come back with the old spelling on the day
    /// the user brought it home. The ordinary sidecar refresh cannot do it, because it reads the file, and
    /// there is no file.</para>
    ///
    /// <para>Each sidecar is fetched, compared, and written only when it actually differs. Otherwise every
    /// run would re-upload a megabyte per track, for ever. This is best effort, like the rest of the
    /// catch-up work.</para>
    ///
    /// <para><b>The rows passed in are only the rows that somebody edited.</b> These are the rows this run
    /// just corrected, and the rows whose sidecar is still owed from an earlier run. Fetching is not free.
    /// Every track looked at is a request to the service, a fetch from storage, and a megabyte down the
    /// wire. Handed the whole offloaded list, a library with nothing to do would fetch all of it and write
    /// none of it.</para>
    ///
    /// <para><b>The cap counts fetches, not writes.</b> The list includes rows owed from earlier runs. A
    /// fetch that finds the sidecar already agreeing costs the same request as one that writes.</para>
    ///
    /// <para>A row that owed its sidecar is stamped once the sidecar is written, found to agree, or found
    /// not to exist. That stamp is what takes it off the list. A fetch or write that failed leaves it owed
    /// for the next run.</para>
    /// </summary>
    /// <param name="readAt">When the rows in <paramref name="tracks"/>
    /// were read. The stamp, so an edit made after the read is still owed.</param>
    private async Task RefreshCloudOnlySidecarsAsync(
        LibraryDatabase db, IReadOnlyList<LibraryTrack> tracks, long readAt, CancellationToken ct)
    {
        if (tracks.Count == 0) return;

        var sent = 0;
        var asked = 0;

        foreach (var track in tracks)
        {
            if (ct.IsCancellationRequested || asked >= CloudOnlySidecarsPerRun) break;
            if (track.RpmId is not { Length: > 0 } id) continue;
            asked++;

            try
            {
                var said = await _cloud.GetSidecarStatementAsync(id, ct);

                bool done;
                long stamp = 0;
                if (said is null || said.Sidecar.Matches(track))
                {
                    done = true;    // no sidecar under this id, or it already agrees: nothing to write
                }
                else if (await _cloud.WriteSidecarOverAsync(id, said, said.Sidecar.With(track), ct) is { } written)
                {
                    // Written with the fields the sidecar did not state still left out, and said to be
                    // rewritten, so a computer that holds the file takes the edit.
                    done = true;
                    stamp = written;
                    sent++;
                }
                else
                {
                    done = false;
                }

                if (done && CloudSyncPlan.OwesSidecar(track))
                    db.NoteCloudMetadata(track.Id, readAt);
                if (stamp > 0)
                    db.NoteCloudStamp(track.Id, stamp);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogDebug(ex, "[Cloud] Could not patch the sidecar of {Path}", track.RelativePath);
            }
        }

        if (sent > 0)
            _log.LogInformation(
                "[Cloud] Wrote {Count} edits into the sidecars of tracks this machine does not hold", sent);
    }

    /// <summary>
    /// Sends the tags of files that have been written since they were uploaded.
    ///
    /// <para>The sidecar is the private half. It holds the full tag set, plus the cover embedded in the
    /// file, and a restore puts it back. Without this, a track retagged a year after upload would come back
    /// with the tags it had on its first day.</para>
    /// </summary>
    private async Task RefreshSidecarsAsync(
        LibraryDatabase db, IReadOnlyList<string> ids, CancellationToken ct)
    {
        if (ids.Count == 0) return;

        var byId = new HashSet<string>(ids, StringComparer.Ordinal);
        var sent = 0;

        foreach (var track in db.QueryByCloudState(CloudState.Synced, limit: 100_000))
        {
            if (ct.IsCancellationRequested || sent >= SidecarPushPerRun) break;

            if (track.RpmId is not { Length: > 0 } id || !byId.Contains(id)) continue;

            var path = db.Files.PathOf(track);

            // Offloaded, or moved away since the mirror was last scanned. There are no tags to read.
            if (!File.Exists(path)) continue;

            try
            {
                // Taken before the file is read, and used as the stamp below. A write to the file after
                // this moment is not in the sidecar being sent. Its mtime is later than the stamp, so the
                // file still reads as owed. A stamp taken after the send would hide a write that was never
                // sent.
                var readAt = DateTime.UtcNow.Ticks;
                var sidecar = (await Task.Run(() => TagSidecar.FromRow(path, track, db.Root)))
                    .WithFavorite(track.IsFavorite, track.FavoritedUtcTicks);

                // A person edited the track here (the editors stamp the row as well as writing the file).
                // Then the sidecar states every field, emptied ones included, and the store is told it was
                // rewritten, so the listener's other computers take the edit into their own files. A file
                // written by the app on its own (the tempo and key it measured, the id it stamped) is sent
                // quietly: another computer has no reason to rewrite its file for that.
                var edited = track.MetadataEditedUtcTicks > track.CloudSyncedUtcTicks;

                if (await _cloud.PutSidecarJsonAsync(id, edited ? sidecar.ToStatedJson() : sidecar.ToJson(), ct))
                {
                    // Said only after the sidecar is in place, and before the row is stamped as sent: if
                    // saying it fails, the row is still owed and both go again on the next run.
                    var stamp = edited ? await _cloud.SayRewrittenAsync(id, ct) : 0;

                    // The file is now no newer than what the cloud holds. That stops the next run from
                    // sending it again. This is the same column that the upload stamps, with the same
                    // meaning.
                    db.NoteCloudMetadata(track.Id, readAt);

                    // The store's stamp moved with the saying. Taken as this machine's, so the next listing
                    // does not read this machine's own edit as another's.
                    if (stamp > 0)
                        db.NoteCloudStamp(track.Id, stamp);
                    sent++;
                }

                // The cover that the library shows may have changed with the tags. Covers are stored per
                // album, not per track, so this asks once per album, and the set drops the repeats.
                await UploadAlbumArtAsync(path, PictureFolder(db, track), sidecar, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _log.LogDebug(ex, "[Cloud] Could not refresh the sidecar for {Path}", track.RelativePath);
            }
        }

        if (sent > 0)
            _log.LogInformation("[Cloud] Sent the tags of {Count} edited tracks", sent);
    }

    private async Task RepairAlbumArtAsync(LibraryDatabase db, CancellationToken ct)
    {
        if (!_auth.IsLoggedIn) return;

        Dictionary<string, long> stored;
        try
        {
            stored = (await _cloud.GetAlbumArtCatalogAsync(CloudShelf.Own, ct))
                .ToDictionary(c => c.AlbumKey, c => c.UpdatedAt, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogDebug(ex, "[Cloud] Could not read which album covers are stored");
            return;
        }

        var moved = 0;

        // One row per folder from both lists, so a folder cannot arrive here under two album keys. See
        // LibraryDatabase.CloudAlbumsIn for what that cost. The two lists are still two lists. A folder
        // that holds both synced and offloaded tracks is in each of them, so the folder is claimed here as
        // well as the key.
        //
        // Offloaded albums are included in this pass too. They have no file to read art from. A picture
        // chosen for one is still written into its album folder, and this machine shows the record from
        // that folder. So the phone should not be left holding the old picture.
        foreach (var (albumArtist, artist, album, relativePath) in
                 db.CloudAlbumsWithLocalFiles().Concat(db.OffloadedAlbums()))
        {
            if (ct.IsCancellationRequested || moved >= ArtRepairPerRun)
                break;

            var key = AlbumArt.KeyForTrack(albumArtist, artist, album);
            if (!_artDone.TryAdd(key, true))
                continue;

            // The track's file holds the embedded cover. The album's folder in the library holds the folder
            // pictures. For a file kept outside the library folder these are two different places.
            var path = db.Files.PathOf(relativePath);
            var folder = Path.GetDirectoryName(db.Files.InFolder(relativePath));

            // The folder is where both pictures are read from and written to. Its cover.jpg is the only
            // record of when this end last changed. A second album in the same folder would reconcile
            // against the first album's file.
            if (folder is { Length: > 0 } && !_artFolders.Add(folder))
                continue;

            stored.TryGetValue(key, out var theirs);
            stored.TryGetValue(AlbumArt.DiscKeyForTrack(albumArtist, artist, album), out var theirDisc);

            var cover = await ReconcilePictureAsync(
                new PictureSlot(
                    key, album, "cover",
                    () => File.Exists(path) ? AlbumArt.ForFile(path, folder) : Local(folder, AlbumArt.ForFolder),
                    () => folder is { Length: > 0 } && Directory.Exists(folder)
                        ? FolderArtWriter.FindFolderImage(folder) ?? path
                        : path,
                    () => folder is { Length: > 0 } && Directory.Exists(folder),
                    bytes => FolderArtWriter.WriteCover(folder!, bytes)
                        ? FolderArtWriter.FindFolderImage(folder!)
                        : null),
                theirs, ct);

            // The label printed on the record. It is never stored in a tag or a sidecar. So the folder is
            // the only place it can be read from, and the only place it can be written.
            var disc = ct.IsCancellationRequested || moved + cover.Moved >= ArtRepairPerRun
                ? default
                : await ReconcilePictureAsync(
                    new PictureSlot(
                        AlbumArt.DiscKeyForTrack(albumArtist, artist, album), album, "disc label",
                        () => Local(folder, AlbumArt.DiscForFolder),
                        () => folder is { Length: > 0 } ? FolderArtWriter.FindDiscImage(folder) : null,
                        () => folder is { Length: > 0 } && Directory.Exists(folder),
                        bytes => FolderArtWriter.ReplaceDisc(folder!, bytes)
                            ? FolderArtWriter.FindDiscImage(folder!)
                            : null),
                    theirDisc, ct);

            moved += cover.Moved + disc.Moved;

            // Only when a picture came down. The card on the wall may be holding a picture that is now out
            // of date. An upload changes nothing on this screen. Only one folder is named, so one card
            // re-reads its cover, and the rest of the wall does not move.
            if (cover.Pulled || disc.Pulled)
                AlbumArtChanged?.Invoke(FolderOf(relativePath));
        }

        if (moved > 0)
            _log.LogInformation("[Cloud] {Count} album pictures were missing or out of date", moved);

        static AlbumCover? Local(string? folder, Func<string, AlbumCover?> read)
            => folder is { Length: > 0 } && Directory.Exists(folder) ? read(folder) : null;

        static string FolderOf(string relativePath)
        {
            var slash = relativePath.LastIndexOf('/');
            return slash < 0 ? "" : relativePath[..slash];
        }
    }

    /// <summary>One picture of one album, as this pass has to see it: what it is called, where to read it
    /// from here, which file's timestamp says when it was last changed here, whether it has anywhere to
    /// land, and how to put a downloaded one in its place.</summary>
    /// <param name="HasSomewhereToLand">Whether the album folder is on this disk at all. This is asked
    /// BEFORE a download, not after. An offloaded record has no folder, so fetching its picture first would
    /// pull a megabyte on every run only to throw it away. The store keeps showing the picture either way. That is
    /// where the wall reads a cloud-only record's cover from.</param>
    /// <param name="Write">Writes the
    /// picture into the album folder and hands back the file it landed in, or null when it would not
    /// go.</param>
    private sealed record PictureSlot(
        string StoreKey, string? Album, string What,
        Func<AlbumCover?> Read, Func<string?> TimestampPath,
        Func<bool> HasSomewhereToLand, Func<byte[], string?> Write);

    /// <summary>
    /// Makes one picture the same here and in the cloud, whichever end has the newer one.
    ///
    /// <para>Up when this machine's copy is newer, or when the store has none. A corrected sleeve reaches
    /// every other device. Down when the store's copy is newer. A sleeve corrected at another computer
    /// reaches this one. Without the download half, an album could look right on one machine and wrong on
    /// the next, for ever.</para>
    ///
    /// <para>A downloaded picture is stamped with the store's own time, not with the current time.
    /// Otherwise the file this run just wrote would look newer than what it came from. The next run would
    /// send it straight back up, and two machines would trade the same picture for as long as both are
    /// signed in.</para>
    /// </summary>
    /// <returns>Whether a picture moved, and in which direction. Only a
    /// download changes anything on this screen.</returns>
    private async Task<(int Moved, bool Pulled)> ReconcilePictureAsync(
        PictureSlot slot, long theirs, CancellationToken ct)
    {
        var minePath = slot.TimestampPath();
        var mine = minePath is { Length: > 0 } && File.Exists(minePath)
            ? new DateTimeOffset(File.GetLastWriteTimeUtc(minePath)).ToUnixTimeMilliseconds()
            : 0;

        try
        {
            // The store's copy is newer, so bring it down into the album's own folder. Every local reader,
            // such as the wall, the turntable and the editor, then sees it without asking the network
            // again.
            if (theirs > 0 && theirs > mine && slot.HasSomewhereToLand())
            {
                if (await _cloud.GetAlbumArtUrlAsync(CloudShelf.Own, slot.StoreKey, ct) is not { Length: > 0 } url)
                    return default;

                var bytes = await Pictures.GetByteArrayAsync(url, ct);
                if (bytes.Length == 0 || slot.Write(bytes) is not { } written)
                    return default;

                Stamp(written, theirs);
                _log.LogInformation("[Cloud] Took down the {What} for {Album}", slot.What, slot.Album);
                return (1, true);
            }

            // Ours is newer, or the store has none at all.
            if (theirs > 0 && mine > 0 && mine <= theirs)
                return default;
            if (slot.Read() is not { } picture)
                return default;

            if (!await _cloud.UploadAlbumArtAsync(slot.StoreKey, picture, ct))
                return default;

            _log.LogInformation("[Cloud] Sent up the {What} for {Album} ({Source})",
                slot.What, slot.Album, picture.Source);
            return (1, false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.LogWarning(ex, "[Cloud] Could not reconcile the {What} for {Album}", slot.What, slot.Album);
            return default;
        }
    }

    /// <summary>The client that pictures are downloaded with. The URLs are presigned, so no header of ours
    /// is sent. The timeout is short, because a sleeve is never worth holding a sync run up for.</summary>
    private static readonly System.Net.Http.HttpClient Pictures =
        RPM.Core.Net.Wire.Outside(RPM.Core.Net.Destination.Unaddressed, TimeSpan.FromSeconds(20));

    /// <summary>Puts the store's own time on a picture that was just downloaded, so this end and that one
    /// read as the same age, and neither sends it back.
    ///
    /// <para>The value is read back rather than assumed. This stamp is the only thing that stops the next
    /// run from fetching the same picture again. If the stamp does not take, the cost is not one extra
    /// round trip. It is one round trip on every run for as long as the file is there. So a failed stamp is
    /// logged.</para>
    /// </summary>
    private void Stamp(string path, long unixMs)
    {
        try
        {
            File.SetLastWriteTimeUtc(path, DateTimeOffset.FromUnixTimeMilliseconds(unixMs).UtcDateTime);

            var kept = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds();
            if (kept != unixMs)
                _log.LogWarning(
                    "[Cloud] {Path} kept the date {Kept} rather than the store's {Store}, so this picture will be fetched again next run",
                    path, kept, unixMs);
        }
        catch (Exception ex)
        {
            _log.LogWarning(
                ex, "[Cloud] Could not date {Path} by the store's clock, so this picture will be fetched again next run", path);
        }
    }

}
