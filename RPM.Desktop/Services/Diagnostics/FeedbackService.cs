using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using RPM.Core.Cloud;
using RPM.Core.Crashes;
using RPM.Core.Diagnostics;
using RPM.Desktop.Services.Shell;

namespace RPM.Desktop.Services.Diagnostics;

/// <summary>
/// Packages what a user wrote in the feedback window and sends it, and reads the account's tickets.
///
/// <para>This follows the split <see cref="CrashReportService"/> uses: the window decides what the
/// user is asked (ShellPage.Feedback.cs) and this puts the report together. Nothing here is sent
/// on its own schedule. One press of Send is one call to <see cref="SendAsync"/>.</para>
///
/// <para>Every report is full (<see cref="FeedbackReport.Full"/>): the person asks for an answer, so
/// the report keeps the account, the address, the log and the picture, whoever sends it. The window
/// says what is sent.</para>
///
/// <para>The activity log is read here rather than in the window, because reading the ring is file
/// work and the window is on the UI thread.</para>
/// </summary>
public sealed partial class FeedbackService(SettingsService settings, RpmCloudClient cloud)
{
    /// <summary>The page of a ticket on the website. The ticket id is the secret part of the address,
    /// so the page opens without signing in.</summary>
    public static Uri TicketPage(string ticketId) => new($"https://rpmrpmrpm.com/tickets/{Uri.EscapeDataString(ticketId)}");

    /// <summary>
    /// Sends one report and returns the ticket the server filed.
    /// </summary>
    /// <param name="kind">A problem, a suggestion or a question. <see cref="FeedbackKind"/> holds the
    /// values.</param>
    /// <param name="area">Which part of the app the user picked. <see cref="FeedbackArea"/> holds
    /// the values.</param>
    /// <param name="message">What the user wrote. The caller has already checked it says
    /// something.</param>
    /// <param name="screenshotPng">The window as it was, PNG, or null when the user turned the
    /// screenshot off. A shot over what the server accepts is dropped rather than sent, so the
    /// report still arrives.</param>
    /// <param name="activity">Whether to read this run's diagnostic ring and send it.</param>
    /// <param name="replyTo">The address the user typed for an answer when signed out, or null. A
    /// signed-in user is answered at the account's address, which the server reads itself.</param>
    /// <returns>The ticket, or null when the report did not arrive.</returns>
    public async Task<SentTicket?> SendAsync(
        string kind, string area, string message, byte[]? screenshotPng, bool activity, string? replyTo,
        CancellationToken ct)
    {
        var recent = activity
            ? await Task.Run(() => RingTail.ActivityForThisRun(Scope.Dir, Environment.ProcessId), ct)
            : null;

        var picture = screenshotPng is { Length: > 0 } png && png.Length <= RpmCloudClient.MaxScreenshotBytes
            ? Convert.ToBase64String(png)
            : null;

        var report = FeedbackReport.Full(
            kind,
            area,
            message,
            App.HeadName,
            App.VersionText,
            System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant(),
            settings.EnsureCrashInstallId(),
            recent,
            picture,
            DateTime.UtcNow.Ticks,
            replyTo is { Length: > 0 } typed ? typed.Trim() : null);

        var sent = await cloud.SendFeedbackAsync(report, ct);
        if (sent is null)
            Scope.Said("feedback", "the report was not accepted");

        return sent;
    }

    /// <summary>The signed-in account's tickets, newest first. Null when they could not be read, which
    /// the window shows as such and never as "no tickets".</summary>
    public Task<IReadOnlyList<TicketSummary>?> TicketsAsync(CancellationToken ct) => cloud.GetTicketsAsync(ct);

    /// <summary>True when the text is a mail address the server keeps for an answer: the same rule as
    /// the server's, which checks it again and drops anything else.</summary>
    public static bool IsAddress(string? typed) =>
        typed?.Trim() is { Length: > 0 and <= 254 } text
        && AddressShape().IsMatch(text)
        && System.Net.Mail.MailAddress.TryCreate(text, out var parsed)
        && parsed.Address == text;

    // An address SES accepts as a destination: something, @, a domain with a dot and a two-letter or
    // longer end. MailAddress checks the rest.
    [System.Text.RegularExpressions.GeneratedRegex(@"^[^\s@]+@[^\s@]+\.[^\s@]{2,}$")]
    private static partial System.Text.RegularExpressions.Regex AddressShape();
}

/// <summary>The string key for the status of a ticket in Your tickets, or null for a status this
/// build does not know.</summary>
public static class TicketStatusText
{
    public static string? KeyOf(string status) => status switch
    {
        "new" => "Feedback_TicketNew",
        "answered" => "Feedback_TicketAnswered",
        "closed" => "Feedback_TicketClosed",
        _ => null,
    };
}

/// <summary>
/// Whether the user is reporting something broken, asking for something better or asking a question,
/// and the string keys for each one's label and placeholder. The API's ticket kinds.
/// </summary>
public static class FeedbackKind
{
    /// <summary>The choices, in the order the window lists them. A problem is first: it is the one
    /// that can be costing somebody their afternoon.</summary>
    public static readonly (string Value, string StringKey, string PlaceholderKey)[] All =
    [
        ("problem", "Feedback_KindProblem", "Feedback_PlaceholderProblem"),
        ("idea", "Feedback_KindIdea", "Feedback_PlaceholderIdea"),
        ("question", "Feedback_KindQuestion", "Feedback_PlaceholderQuestion"),
    ];
}

/// <summary>
/// The values the feedback window puts in a report's area field, and the string key for each one's
/// label. The server does not check the value, and the admin site shows it as it arrives, so this
/// list is the only place the two sides agree on.
/// </summary>
public static class FeedbackArea
{
    /// <summary>The choices, in the order the window lists them. "Other" is first, because a user
    /// who does not know which part something belongs to must not have to guess.</summary>
    public static readonly (string Value, string StringKey)[] All =
    [
        ("other", "Feedback_AreaOther"),
        ("playback", "Feedback_AreaPlayback"),
        ("library", "Feedback_AreaLibrary"),
        ("artwork", "Feedback_AreaArtwork"),
        ("cloud", "Feedback_AreaCloud"),
        ("radio", "Feedback_AreaRadio"),
        ("sharing", "Feedback_AreaSharing"),
        ("interface", "Feedback_AreaInterface"),
    ];
}
