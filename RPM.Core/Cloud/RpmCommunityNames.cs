using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace RPM.Core.Cloud;

/// <summary>
/// The rules for an @username, as the server holds them: 3 to 15 of a-z, 0-9, "_" and ".", starting with
/// a letter or a digit and not ending in ".". A username is unique, chosen once and never changed. It is
/// what other people write after "@" to name somebody in a post. The phones' <c>PersonProfile.isUsername</c>
/// and <c>normalUsername</c> follow the same rules.
/// </summary>
public static partial class RpmUsername
{
    /// <summary>The longest username.</summary>
    public const int Most = 15;

    /// <summary>The shortest username.</summary>
    public const int Least = 3;

    /// <summary>A username as it is stored: trimmed, without a leading "@", lower case.</summary>
    public static string Normal(string? typed) =>
        (typed ?? "").Trim().TrimStart('@').ToLowerInvariant();

    /// <summary>Whether <paramref name="normal"/> (see <see cref="Normal"/>) can be a username.</summary>
    public static bool IsValid(string? normal) => normal is not null && Pattern().IsMatch(normal);

    /// <summary>What a username field keeps of the typed text: lower case, only the characters a username
    /// can have, cut at <see cref="Most"/>. The "@" stands in front of the field, so a typed one is left
    /// out too.</summary>
    public static string Filter(string? typed)
    {
        var kept = new System.Text.StringBuilder(Most);
        foreach (var c in (typed ?? "").ToLowerInvariant())
        {
            if (kept.Length == Most)
                break;
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '_' or '.')
                kept.Append(c);
        }
        return kept.ToString();
    }

    /// <summary>What the field can say before the server is asked: nothing typed, a name that cannot be a
    /// username, or a name to check.</summary>
    public static RpmUsernameCheck Before(string normal) =>
        normal.Length == 0 ? RpmUsernameCheck.Unchecked
        : !IsValid(normal) ? RpmUsernameCheck.Invalid
        : RpmUsernameCheck.Checking;

    /// <summary>What the server's answer means for the field. Null (the server could not be asked, or
    /// has no such route yet) is <see cref="RpmUsernameCheck.Unknown"/>: the save decides.</summary>
    public static RpmUsernameCheck Of(RpmNameAvailability? said) => said switch
    {
        null => RpmUsernameCheck.Unknown,
        { Available: true } => RpmUsernameCheck.Free,
        { Reason: "offensive" } => RpmUsernameCheck.Offensive,
        { Reason: "invalid" } => RpmUsernameCheck.Invalid,
        _ => RpmUsernameCheck.Taken,
    };

    /// <summary>A typed username that can be taken, or that could not be checked: the save tells.</summary>
    public static bool Ready(string normal, RpmUsernameCheck check) =>
        IsValid(normal) && check is RpmUsernameCheck.Free or RpmUsernameCheck.Unknown;

    /// <summary>Whether a page with a username field can be saved. The field is optional: a person who
    /// has a username already, or typed nothing, may save. Something typed must be <see cref="Ready"/>.</summary>
    /// <param name="chosen">The username the person has; empty when they have none yet.</param>
    public static bool MaySave(string? chosen, string normal, RpmUsernameCheck check) =>
        !string.IsNullOrEmpty(chosen) || normal.Length == 0 || Ready(normal, check);

    [GeneratedRegex("^[a-z0-9][a-z0-9_.]{1,13}[a-z0-9_]\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>What a username field says of the name typed in it. See <see cref="RpmUsername.Before"/> and
/// <see cref="RpmUsername.Of"/>.</summary>
public enum RpmUsernameCheck
{
    /// <summary>Nothing typed.</summary>
    Unchecked,

    /// <summary>Not a username by the rules.</summary>
    Invalid,

    /// <summary>The server is being asked.</summary>
    Checking,

    /// <summary>Nobody has it.</summary>
    Free,

    /// <summary>Somebody else has it.</summary>
    Taken,

    /// <summary>The server does not allow it.</summary>
    Offensive,

    /// <summary>The server could not be asked. The save decides.</summary>
    Unknown,
}

/// <summary>
/// The rules for a display name: 2 to 40 characters of any text, shared names allowed, changed at most once
/// every 14 days. The first change, from the name the server invented ("listener-xxxxxx"), is free: the
/// time of the last change is 0 until then.
/// </summary>
public static class RpmDisplayName
{
    public const int Least = 2;

    public const int Most = 40;

    /// <summary>How long a display name stands before it can be changed again, as the server holds it.</summary>
    public static readonly TimeSpan Every = TimeSpan.FromDays(14);

    /// <summary>When a name changed at <paramref name="changedAt"/> (Unix ms) may be changed again; 0 when
    /// it may be changed now because it never was.</summary>
    public static long NextChangeAt(long changedAt) =>
        changedAt > 0 ? changedAt + (long)Every.TotalMilliseconds : 0;

    /// <summary>Whether a name may be changed at <paramref name="nowMillis"/>, given when it was last
    /// changed.</summary>
    public static bool Locked(long changedAt, long nowMillis) => NextChangeAt(changedAt) > nowMillis;

    /// <summary>Whether the trimmed name has a length the server takes.</summary>
    public static bool IsValid(string? trimmed) => trimmed is { Length: >= Least and <= Most };
}

/// <summary>One @mention in a text: where it starts (at the "@"), how long it is with the "@", and the
/// username it names, lower case.</summary>
public readonly record struct RpmMention(int Start, int Length, string Username);

/// <summary>
/// Finds the @mentions in a post or a reply, as the server reads them when it notifies the people named:
/// "@" and a username, not inside a word or an e-mail address. A full stop after a name ends the sentence
/// and is not part of the name, and a name that cannot be a username is left as words. The phones'
/// <c>mentionsIn</c> and the server's <c>Mentions</c> use the same pattern.
/// </summary>
public static partial class RpmMentions
{
    /// <summary>Every mention in <paramref name="text"/>, in order.</summary>
    public static IReadOnlyList<RpmMention> In(string? text)
    {
        if (string.IsNullOrEmpty(text) || !text.Contains('@'))
            return [];
        var found = new List<RpmMention>();
        foreach (Match match in At().Matches(text))
        {
            var name = match.Groups[1].Value.TrimEnd('.');
            var normal = name.ToLowerInvariant();
            if (RpmUsername.IsValid(normal))
                found.Add(new RpmMention(match.Index, 1 + name.Length, normal));
        }
        return found;
    }

    [GeneratedRegex("(?<![A-Za-z0-9_.@])@([A-Za-z0-9][A-Za-z0-9_.]*)", RegexOptions.CultureInvariant)]
    private static partial Regex At();
}

/// <summary>Whether a username can be taken now: <c>GET profile/username-available</c>.</summary>
/// <param name="Reason">"invalid", "taken" or "offensive" when it cannot; null when it can.</param>
public sealed record RpmNameAvailability(
    [property: JsonPropertyName("available")] bool Available,
    [property: JsonPropertyName("reason")] string? Reason = null);

/// <summary>Whose @username this is: <c>GET people/by-username/{username}</c>, for a pressed mention.</summary>
public sealed record RpmPersonByUsername(
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar = false);

/// <summary>
/// The server refused a new username or a new display name. <see cref="MessageKey"/> is the sentence to
/// show, as a key of the head's string table.
/// </summary>
/// <param name="forUsername">The refusal is of a username; false for a display name.</param>
/// <param name="status">400 or 409.</param>
/// <param name="reason">The server's word, when it sent one: "offensive", "taken" or "locked".</param>
/// <param name="nextChangeAt">For a display name changed too soon: when it may be changed again, in Unix
/// ms; 0 when the server did not say.</param>
public sealed class RpmNameRefusedException(bool forUsername, int status, string? reason, long nextChangeAt)
    : Exception($"The server refused the {(forUsername ? "username" : "display name")} ({status}{(reason is null ? "" : ", " + reason)}).")
{
    /// <summary>A username already taken, or the person has one (409).</summary>
    public const string TakenKey = "Profile_NameTaken";

    /// <summary>Not a valid name, or one the server does not allow (400).</summary>
    public const string NotAllowedKey = "Profile_NameNotAllowed";

    /// <summary>A display name changed less than 14 days ago (409).</summary>
    public const string TooSoonKey = "Profile_NameTooSoon";

    public bool ForUsername { get; } = forUsername;

    public int Status { get; } = status;

    public string? Reason { get; } = reason;

    public long NextChangeAt { get; } = nextChangeAt;

    /// <summary>What to tell the person. A 409 means "taken" for a username and "too soon" for a display
    /// name, because display names are not unique.</summary>
    public string MessageKey => KeyFor(ForUsername, Status);

    /// <summary>The sentence for a refused name, by what was refused and the status.</summary>
    public static string KeyFor(bool forUsername, int status) => status switch
    {
        409 => forUsername ? TakenKey : TooSoonKey,
        _ => NotAllowedKey,
    };
}

/// <summary>
/// The server held a post or a reply back because some of its words may offend (422, for a write sent
/// with <c>check</c>). Nothing was posted. The app asks the writer, and "Post anyway" sends it again
/// without the check.
/// </summary>
/// <param name="words">The words the server found, for a log. The app does not show them.</param>
public sealed class RpmMayOffendException(IReadOnlyList<string> words)
    : Exception("The server holds the text back: it may offend.")
{
    /// <summary>The status the server answers a checked post or reply that may offend.</summary>
    public const int Status = 422;

    public IReadOnlyList<string> Words { get; } = words;
}
