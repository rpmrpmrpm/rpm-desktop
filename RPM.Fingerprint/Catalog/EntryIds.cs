namespace RPM.Fingerprint.Catalog;

/// <summary>
/// The ids of rpm's own records. The API gives them only to an app that sends <c>X-RPM-Entries: rpm</c>.
/// They start with <see cref="RpmPrefix"/> and are not MusicBrainz ids: they never go into a MusicBrainz tag,
/// a MusicBrainz field of a sidecar, or a column named for MusicBrainz. They may be sent back to the rpm API,
/// which knows them.
/// </summary>
public static class EntryIds
{
    public const string RpmPrefix = "rpm-";

    /// <summary>Whether <paramref name="id"/> names one of rpm's own records.</summary>
    public static bool IsRpm(string? id) =>
        id is not null && id.TrimStart().StartsWith(RpmPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="id"/> where it may stand in a MusicBrainz field, else null.</summary>
    public static string? MusicBrainzOnly(string? id) => IsRpm(id) ? null : id;
}
