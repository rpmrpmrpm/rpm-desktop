namespace RPM.Core.Cloud;

/// <summary>
/// Why a reader reports something: the words sent in <c>reason</c> on <c>POST reports</c>. The app asks for
/// one of these before every report of a post, a reply, a review, a comment, a line on an artist's wall or a
/// person, and the admin site reads them back. The server keeps any short word (older apps sent the kind of
/// thing reported, such as "post" or "user"), so this list is what the apps and the admin agree on, not a
/// rule the server checks. The phones and the server's <c>ReportReasons</c> hold the same list.
/// </summary>
public static class RpmReportReason
{
    public const string Spam = "spam";
    public const string Harassment = "harassment";
    public const string Hate = "hate";
    public const string Sexual = "sexual";
    public const string Violence = "violence";
    public const string Impersonation = "impersonation";
    public const string SelfHarm = "selfharm";
    public const string Other = "other";

    /// <summary>Every reason, in the order the report dialog lists them.</summary>
    public static readonly IReadOnlyList<string> All =
        [Spam, Harassment, Hate, Sexual, Violence, Impersonation, SelfHarm, Other];

    /// <summary>The longest note the server takes with a report, in characters.</summary>
    public const int LongestNote = 2000;

    /// <summary>The note as it is sent: trimmed, cut at <see cref="LongestNote"/>, and null when nothing is
    /// left, so the request leaves <c>note</c> out.</summary>
    public static string? Note(string? typed)
    {
        var note = (typed ?? "").Trim();
        if (note.Length == 0)
            return null;
        return note.Length > LongestNote ? note[..LongestNote].TrimEnd() : note;
    }
}
