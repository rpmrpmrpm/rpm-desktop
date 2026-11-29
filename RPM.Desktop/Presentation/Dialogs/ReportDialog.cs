using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Cloud;
using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Dialogs;

/// <summary>What the reader answered in the report dialog.</summary>
/// <param name="Reason">One of <see cref="RpmReportReason.All"/>.</param>
/// <param name="Note">What they added in their own words, trimmed; null when they wrote nothing.</param>
public sealed record ReportAnswer(string Reason, string? Note);

/// <summary>
/// The one question asked before anything is reported: why. Every report the app sends goes through it: a
/// post or a reply in the Feed, a person (Report user), a review or a comment on the album page, and a line
/// on an artist's wall. The report of an album entry itself (wrong title, wrong tracks) is about facts, not
/// about a person's words, and keeps the album page's own note.
///
/// <para>The title asks why this is reported, or why this person is. Under it, a line says the report stays
/// private, then one choice for each reason (<see cref="RpmReportReason.All"/>, in that order), then a box
/// for a note of up to 2000 characters. Send report stays off until a reason is picked. Cancel, Escape and
/// the backdrop close it, and nothing is sent. The phones ask the same question.</para>
///
/// <para>It only asks. The caller sends the report with the answer and says thank you in its own way, as it
/// did before the reasons were asked.</para>
/// </summary>
public static class ReportDialog
{
    /// <summary>Each reason with its words, in the order they are listed.</summary>
    private static readonly (string Reason, string TextKey)[] Choices =
    [
        (RpmReportReason.Spam, "Report_ReasonSpam"),
        (RpmReportReason.Harassment, "Report_ReasonHarassment"),
        (RpmReportReason.Hate, "Report_ReasonHate"),
        (RpmReportReason.Sexual, "Report_ReasonSexual"),
        (RpmReportReason.Violence, "Report_ReasonViolence"),
        (RpmReportReason.Impersonation, "Report_ReasonImpersonation"),
        (RpmReportReason.SelfHarm, "Report_ReasonSelfHarm"),
        (RpmReportReason.Other, "Report_ReasonOther"),
    ];

    /// <summary>Asks why, and waits for the answer.</summary>
    /// <param name="root">The tree to show over. Null asks nothing and answers null.</param>
    /// <param name="person">The display name of the person reported, for Report user. Null for something
    /// they wrote: a post, a reply, a review, a comment or a wall line.</param>
    /// <returns>The reason and the note; null when the reader cancelled.</returns>
    public static async Task<ReportAnswer?> AskAsync(XamlRoot? root, string? person = null)
    {
        if (root is null)
            return null;

        string? picked = null;
        Action<bool>? allowSend = null;

        // The choices share one panel, so they are one group: picking one clears the others.
        var reasons = new StackPanel();
        foreach (var (reason, textKey) in Choices)
        {
            var choice = new RadioButton { Content = Loc.Get(textKey), FontSize = 13, MinHeight = 30 };
            choice.Checked += (_, _) =>
            {
                picked = reason;
                allowSend?.Invoke(true);
            };
            reasons.Children.Add(choice);
        }

        var note = new TextBox
        {
            PlaceholderText = Loc.Get("Report_NotePrompt"),
            // Prose that a moderator reads, so spell checking is on. The implicit style turns it off for
            // the name and path fields that make up the rest of the app.
            IsSpellCheckEnabled = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 90,
            MaxLength = RpmReportReason.LongestNote,
        };

        var body = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                new TextBlock
                {
                    Text = Loc.Get("Report_WhyBody"),
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13,
                    Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
                },
                reasons,
                note,
            },
        };

        var title = person is { Length: > 0 } name ? Loc.Format("Report_WhyPerson", name) : Loc.Get("Report_WhyPost");
        var answer = await PromptDialog.ShowGatedAsync(
            root, title, body, Loc.Get("Report_Send"), Loc.Get("Common_Cancel"), allow => allowSend = allow);

        return answer == ContentDialogResult.Primary && picked is { } why
            ? new ReportAnswer(why, RpmReportReason.Note(note.Text))
            : null;
    }
}
