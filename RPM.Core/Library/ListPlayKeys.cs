using System.Globalization;

namespace RPM.Core.Library;

/// <summary>
/// How a list is named when its plays travel between the listener's devices (<c>cloud/list-plays</c>).
///
/// <para><b>Not the mirror's own key.</b> The mirror counts a generated list under
/// <see cref="LibraryDatabase.PlaylistKey"/>, which spells the kind as its NUMBER, and a kept list under its
/// <c>pl_node</c> id. Neither means anything on a phone. The phones carry the kind by its name and a kept list
/// by the id the store gave it, so the shared key is spelled that way, identically on every app:</para>
/// <list type="bullet">
/// <item><c>generated:&lt;Kind&gt;|&lt;genre&gt;|&lt;decade&gt;</c>, the kind exactly as
/// <see cref="SmartPlaylistKind"/> spells it, the genre shelf or empty, the decade or 0
/// (<c>generated:Calm||0</c>, <c>generated:Calm|Rock|0</c>, <c>generated:Decade||1980</c>).</item>
/// <item><c>playlist:&lt;cloud id&gt;</c> for a list the listener made that is in the cloud. A list only this
/// computer holds has no such id. It is counted here and never sent.</item>
/// </list>
/// </summary>
public static class ListPlayKeys
{
    /// <summary>The longest key the store takes. Anything longer is not sent.</summary>
    public const int MaxLength = 300;

    public const string GeneratedPrefix = "generated:";
    public const string PlaylistPrefix = "playlist:";

    /// <summary>A generated list's shared key, or null for a kind that has no name (a number that the enum does
    /// not define, which another build could not read back).</summary>
    public static string? Generated(SmartPlaylistId id)
    {
        if (!Enum.IsDefined(id.Kind))
            return null;

        var key = string.Create(
            CultureInfo.InvariantCulture,
            $"{GeneratedPrefix}{id.Kind}|{id.Genre ?? ""}|{id.Decade}");
        return Sendable(key) ? key : null;
    }

    /// <summary>A kept list's shared key, from the id the store holds it under, or null where it has none.</summary>
    public static string? Playlist(string? cloudId)
    {
        if (string.IsNullOrWhiteSpace(cloudId))
            return null;

        var key = PlaylistPrefix + cloudId;
        return Sendable(key) ? key : null;
    }

    /// <summary>Whether the store would take this key: one of the two kinds, with something after the prefix,
    /// and no longer than <see cref="MaxLength"/>.</summary>
    public static bool Sendable(string? key) =>
        key is { Length: > 0 and <= MaxLength }
        && ((key.StartsWith(GeneratedPrefix, StringComparison.Ordinal) && key.Length > GeneratedPrefix.Length)
            || (key.StartsWith(PlaylistPrefix, StringComparison.Ordinal) && key.Length > PlaylistPrefix.Length));

    /// <summary>Reads a generated list back out of its shared key. False for a kept list's key, a kind this
    /// build does not know (a newer phone's), or anything malformed.</summary>
    public static bool TryParseGenerated(string? key, out SmartPlaylistId id)
    {
        id = default;
        if (key is null || !key.StartsWith(GeneratedPrefix, StringComparison.Ordinal))
            return false;

        var body = key[GeneratedPrefix.Length..];

        // The kind is everything before the first bar and the decade everything after the last, so a genre with a
        // bar in its name still reads back whole.
        var first = body.IndexOf('|', StringComparison.Ordinal);
        var last = body.LastIndexOf('|');
        if (first <= 0 || last <= first)
            return false;

        var name = body[..first];

        // By name only: Enum.TryParse would also take "3", which is the mirror's spelling and not the shared one.
        if (!Enum.TryParse<SmartPlaylistKind>(name, ignoreCase: false, out var kind)
            || !Enum.IsDefined(kind)
            || !string.Equals(kind.ToString(), name, StringComparison.Ordinal))
            return false;

        if (!int.TryParse(body[(last + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var decade))
            return false;

        var genre = body[(first + 1)..last];
        id = new SmartPlaylistId(kind, genre.Length == 0 ? null : genre, decade);
        return true;
    }

    /// <summary>The cloud id inside a kept list's shared key, or null for any other key.</summary>
    public static string? PlaylistCloudId(string? key) =>
        key is not null && key.StartsWith(PlaylistPrefix, StringComparison.Ordinal) && key.Length > PlaylistPrefix.Length
            ? key[PlaylistPrefix.Length..]
            : null;

    /// <summary>The mirror's UTC ticks as the store's unix milliseconds. Zero for never played.</summary>
    public static long UnixMs(long utcTicks) =>
        utcTicks <= 0 ? 0 : new DateTimeOffset(utcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds();

    /// <summary>The store's unix milliseconds as the mirror's UTC ticks. Zero for never played.</summary>
    public static long Ticks(long unixMs) =>
        unixMs <= 0 ? 0 : DateTimeOffset.FromUnixTimeMilliseconds(Math.Min(unixMs, 253_402_300_799_999)).UtcTicks;
}
