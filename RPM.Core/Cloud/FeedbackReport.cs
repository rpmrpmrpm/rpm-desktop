namespace RPM.Core.Cloud;

/// <summary>
/// One thing a user decided was worth saying, as sent to <c>POST /errors/feedback</c>: something
/// that went wrong, something that could be better, or a question. The server files it as a ticket,
/// which staff answer by email.
///
/// <para>Nothing in the app failed first. <see cref="Message"/> is what the user typed and is the
/// whole report; the rest is the context needed to act on it. It is sent only when the Send button
/// in the feedback window is pressed. <see cref="ErrorReport"/> is the other way a failure is
/// reported by hand, from the button beside a cloud failure, and <see cref="CrashReport"/> is the
/// one path the app takes on its own, which needs the user's consent.</para>
/// </summary>
/// <param name="Kind">"problem", "idea" or "question". The server stores anything else as "problem".</param>
/// <param name="Area">Which part of the app the user picked: "playback", "library", "artwork",
/// "cloud", "radio", "sharing", "interface" or "other". The server does not check the value.</param>
/// <param name="Message">What the user wrote. A report with nothing here is refused.</param>
/// <param name="Head">"mac" or "windows".</param>
/// <param name="AppVersion">Which build.</param>
/// <param name="Platform">Which OS.</param>
/// <param name="Architecture">"arm64" or "x64".</param>
/// <param name="InstallId">A random id for this installation, used only to tell machines apart. It
/// is the same id the crash reports use.</param>
/// <param name="Recent">The last lines of this run's diagnostic ring, or null.</param>
/// <param name="ScreenshotPng">The window as it was when the report was opened, PNG, base64, or
/// null when the user turned the screenshot off.</param>
/// <param name="AtUtcTicks">When the report was written, by this machine's clock.</param>
/// <param name="ReplyTo">The address the user typed for an answer, when they were not signed in.</param>
/// <param name="Scope">Always "full": a person who writes feedback asks for an answer, so the report
/// keeps the account, the address, the log and the picture from every build. The server reads the
/// field for crash reports only; an older server reads it for feedback too. <see cref="Full"/> is the
/// only way to make one of these.</param>
public sealed record FeedbackReport
{
    internal FeedbackReport(
        string Kind,
        string Area,
        string Message,
        string Head,
        string AppVersion,
        string Platform,
        string Architecture,
        string InstallId,
        string? Recent,
        string? ScreenshotPng,
        long AtUtcTicks,
        string? ReplyTo,
        string? Scope)
    {
        this.Kind = Kind;
        this.Area = Area;
        this.Message = Message;
        this.Head = Head;
        this.AppVersion = AppVersion;
        this.Platform = Platform;
        this.Architecture = Architecture;
        this.InstallId = InstallId;
        this.Recent = Recent;
        this.ScreenshotPng = ScreenshotPng;
        this.AtUtcTicks = AtUtcTicks;
        this.ReplyTo = ReplyTo;
        this.Scope = Scope;
    }

    public string Kind { get; internal init; }
    public string Area { get; internal init; }
    public string Message { get; internal init; }
    public string Head { get; internal init; }
    public string AppVersion { get; internal init; }
    public string Platform { get; internal init; }
    public string Architecture { get; internal init; }
    public string InstallId { get; internal init; }
    public string? Recent { get; internal init; }
    public string? ScreenshotPng { get; internal init; }
    public long AtUtcTicks { get; internal init; }
    public string? ReplyTo { get; internal init; }
    public string? Scope { get; internal init; }

    /// <summary>A report with everything the user left on.</summary>
    public static FeedbackReport Full(
        string kind, string area, string message, string head, string appVersion, string platform,
        string architecture, string installId, string? recent, string? screenshotPng, long atUtcTicks,
        string? replyTo) => new(
        kind, area, message, head, appVersion, platform, architecture, installId, recent, screenshotPng,
        atUtcTicks, replyTo, "full");
}

/// <summary>The ticket a report was filed as. <see cref="TicketId"/> is also the secret part of the
/// ticket's page on the website.</summary>
public sealed record SentTicket(string TicketId, int Number);

/// <summary>One of the signed-in account's tickets, as <c>GET /tickets</c> lists them, newest
/// first.</summary>
/// <param name="Status">"new" while rpm has not answered, "answered", or "closed".</param>
public sealed record TicketSummary(string TicketId, int Number, string Title, string Status, DateTimeOffset UpdatedAt);

/// <summary>What <c>POST /errors/feedback</c> answers. The server sends <c>errorId</c> for older builds;
/// it is the same id as <c>ticketId</c>.</summary>
internal sealed record FeedbackAnswer(string? ErrorId, string? TicketId, int? Number);
