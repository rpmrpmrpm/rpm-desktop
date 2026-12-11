using RPM.Core.Library;

namespace RPM.Core.Cloud;

/// <summary>
/// One copy of a recording that the account stores, with what adoption needs to know about it.
/// </summary>
/// <param name="RpmId">The id the copy is stored under.</param>
/// <param name="Release">The album the copy is filed on, as a <see cref="CloudAdoption.ReleaseOf"/> key.
/// Null when the catalogue names no album.</param>
/// <param name="TrackNumber">The copy's place on that album. Zero when the catalogue does not say.</param>
/// <param name="DiscNumber">The copy's disc. Zero when the catalogue does not say.</param>
public sealed record StoredCopy(string RpmId, string? Release, int TrackNumber, int DiscNumber)
{
    /// <summary>The copy a catalogue row describes.</summary>
    public static StoredCopy Of(CloudTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);

        return new StoredCopy(
            track.RpmId,
            CloudAdoption.ReleaseOf(track.Tags?.AlbumArtist, track.Artist, track.Album),
            track.Tags?.TrackNumber ?? 0,
            track.Tags?.DiscNumber ?? 0);
    }
}

/// <summary>
/// Whether a track about to be uploaded should take over an identity that the account already
/// stores the same audio under, instead of sending a second copy.
///
/// <para>
/// The saving is real. Two installs that rip the same CD produce the same canonical audio, and
/// storing it twice means a second catalogue row, a second charge against the same quota, and an
/// album that shows every song twice. But the decision rests on a hash index built from a catalogue
/// listing that can be ten minutes old, and adopting marks the track as being in the cloud without
/// sending a byte. A stale answer would therefore write a row that says "backed up" for music the
/// store does not have.
/// </para>
///
/// <para>
/// <b>The same audio is not always the same track.</b> A label puts one master on the album and again
/// on a compilation, a soundtrack or a box set, and the canonical hash of the two files is the same.
/// The id is also the catalogue row, and the catalogue row carries the album, the album artist and the
/// track number. Two files under one id therefore share one set of tags, and the next sync writes the
/// other record's tags into this file: the album's opener becomes track 23 of the compilation. So an
/// identity is taken over only from a copy of the same release (<see cref="CopyOfSameRelease"/>). Any
/// other match is uploaded as itself. The store keeps the bytes once either way; the account is charged
/// for the second id.
/// </para>
///
/// <para>
/// Nothing ever corrects such a row. The catalogue pass skips ids that the listing does not contain
/// ("not in the cloud: not this job"), so the library keeps showing the album as safe. The only
/// symptom is the rendition pass encoding the same files and getting a 404 on every run. So the
/// store is asked, now, about the exact id being adopted.
/// </para>
/// </summary>
public static class CloudAdoption
{
    /// <summary>
    /// Whether the identity may be taken over.
    /// </summary>
    /// <param name="knownId">What the hash index says the account already stores this audio under, or
    /// null when it says nothing.</param>
    /// <param name="currentId">The id this track already carries. The same id is not an adoption: it
    /// is this machine's own earlier upload of this very file, so there is nothing to take over.</param>
    /// <param name="storeVouches">Whether the store, asked about <paramref name="knownId"/> just now,
    /// says it can give that track back. "No" means the listing was stale, and the audio is uploaded
    /// as itself.</param>
    public static bool MayAdopt(string? knownId, string? currentId, bool storeVouches)
        => knownId is { Length: > 0 }
           && !string.Equals(knownId, currentId, StringComparison.Ordinal)
           && storeVouches;

    /// <summary>Whether it is worth asking the store at all. The question costs a request, so it is not
    /// asked when the index has nothing to say.</summary>
    public static bool WorthVerifying(string? knownId, string? currentId)
        => knownId is { Length: > 0 } && !string.Equals(knownId, currentId, StringComparison.Ordinal);

    /// <summary>
    /// The album a track is filed on, as a key to compare: the album artist (the artist when there is
    /// none) and the album name without its disc decoration, as <see cref="CloudAlbumGrouping"/> groups
    /// rows by their tags. The path is not used, because two machines may file one album differently.
    /// Null when there is no album name, because then nothing shows that two files are on one record.
    /// </summary>
    public static string? ReleaseOf(string? albumArtist, string? artist, string? album)
        => string.IsNullOrWhiteSpace(album)
            ? null
            : CloudAlbumGrouping.KeyFor(relativePath: null, albumArtist, artist, album);

    /// <summary>
    /// Whether two copies of the same audio are one track: the same album key (<see cref="ReleaseOf"/>),
    /// and the same track and disc number where both sides state one. A number of zero is not known, so
    /// it is not a difference. A side with no album key is never the same release, because then
    /// nothing shows that the two files are on one record.
    /// </summary>
    public static bool SameRelease(string? releaseA, int trackA, int discA, string? releaseB, int trackB, int discB)
        => releaseA is not null
           && releaseB is not null
           && string.Equals(releaseA, releaseB, StringComparison.Ordinal)
           && Agrees(trackA, trackB)
           && Agrees(discA, discB);

    private static bool Agrees(int a, int b) => a <= 0 || b <= 0 || a == b;

    /// <summary>
    /// The id to adopt for <paramref name="track"/>: a stored copy of the same audio on the same release,
    /// or null when there is none.
    ///
    /// <para>The same release means the same album key, and the same track and disc number where both
    /// sides state one. A number that one side does not know is not a difference. When the track's own
    /// id is one of the copies, that id is returned, because this machine already uploaded the file and
    /// there is nothing to take over.</para>
    /// </summary>
    /// <param name="copies">Every copy the hash index holds for the track's audio. Null or empty when the
    /// account holds none.</param>
    /// <param name="track">The track about to be uploaded, with its tags as the library read them.</param>
    public static string? CopyOfSameRelease(IReadOnlyList<StoredCopy>? copies, LibraryTrack track)
    {
        ArgumentNullException.ThrowIfNull(track);
        if (copies is not { Count: > 0 }) return null;

        foreach (var copy in copies)
        {
            if (string.Equals(copy.RpmId, track.RpmId, StringComparison.Ordinal))
                return copy.RpmId;
        }

        var release = ReleaseOf(track.AlbumArtist, track.Artist, track.Album);

        foreach (var copy in copies)
        {
            if (SameRelease(copy.Release, copy.TrackNumber, copy.DiscNumber,
                    release, (int)track.TrackNumber, (int)track.DiscNumber))
                return copy.RpmId;
        }

        return null;
    }
}
