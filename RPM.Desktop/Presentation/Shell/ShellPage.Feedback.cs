using System;
using System.Collections.Generic;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RPM.Desktop.Presentation.Dialogs;
using RPM.Desktop.Services.Diagnostics;
using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Shell;

/// <summary>
/// The shell's part in feedback a user writes: the Send feedback item in the menu, the window it
/// opens, and the screenshot that goes with it. The window takes a problem, a suggestion or a
/// question, which is what the kind list at the top of it picks. Each one becomes a ticket that staff
/// answer by email; a signed-in user also sees their tickets in the window.
/// </summary>
public sealed partial class ShellPage
{
    /// <summary>
    /// Completed when the hamburger menu has gone from the screen.
    ///
    /// <para>The menu's Click arrives while the menu is still up, so a shot taken there has the menu
    /// over the app. Waiting on this task is order-independent: the menu's Closed handler completes
    /// it, and a task that is already completed returns at once.</para>
    /// </summary>
    private TaskCompletionSource? _menuGone;

    private void Menu_Closed(object sender, object e) => _menuGone?.TrySetResult();

    private async void Feedback_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is not { } root)
            return;

        var png = await ShotWithoutTheMenuAsync();
        await ReportAsync(root, png);
    }

    /// <summary>The app as the user had it, with the menu gone. Null when the frame could not be
    /// read; the window then offers no picture.</summary>
    private async Task<byte[]?> ShotWithoutTheMenuAsync()
    {
        if (_menuGone is { Task: var gone })
            await gone;

        // Closed fires while the menu is still on the last drawn frame. One more layout pass puts the
        // app on screen without it, which is what the shot has to show.
        await Task.Yield();

        return await WindowShot.PngAsync(this);
    }

    /// <summary>
    /// Asks what the user wants to say and sends it.
    ///
    /// <para>The message is the report: a queue of rows that say only "something is broken" cannot be
    /// worked through, so an empty box is refused here and the window can be opened again. Everything
    /// else travels because the user left it on.</para>
    /// </summary>
    private async Task ReportAsync(XamlRoot root, byte[]? png)
    {
        var feedback = App.Services.GetRequiredService<FeedbackService>();

        // Read before the window is built, so the list is often there when it opens. A sign-out while
        // the window is open leaves the list as it was read; the account's tickets are still theirs.
        var signedIn = Auth?.IsLoggedIn == true;
        var tickets = signedIn ? feedback.TicketsAsync(CancellationToken.None) : null;

        var kinds = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedIndex = 0,
        };
        foreach (var (_, key, _) in FeedbackKind.All)
            kinds.Items.Add(Loc.Get(key));

        var areas = new ComboBox
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            SelectedIndex = 0,
        };
        foreach (var (_, key) in FeedbackArea.All)
            areas.Items.Add(Loc.Get(key));

        var message = new TextBox
        {
            PlaceholderText = Loc.Get(FeedbackKind.All[0].PlaceholderKey),
            // This is prose a person reads, so it is spell checked. The implicit style turns spell
            // check off for the name-and-path fields that make up the rest of the app.
            IsSpellCheckEnabled = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            Height = 120,
            MaxLength = 4000,
        };

        // The question in the empty box follows the kind, so "What went wrong?" is never left over
        // the box after the user has said they are suggesting something.
        kinds.SelectionChanged += (_, _) =>
            message.PlaceholderText = Loc.Get(Chosen(kinds, FeedbackKind.All).PlaceholderKey);

        var body = new StackPanel { Spacing = 12 };
        body.Children.Add(BodyCopy(Loc.Get("Feedback_Body")));
        body.Children.Add(Label(Loc.Get("Feedback_KindLabel")));
        body.Children.Add(kinds);
        body.Children.Add(Label(Loc.Get("Feedback_AreaLabel")));
        body.Children.Add(areas);
        body.Children.Add(message);

        // The switch is only offered when there is a picture to offer. A switch over an empty box
        // would ask the user about something that is not there.
        CheckBox? include = null;
        if (png is not null)
        {
            include = new CheckBox { Content = Loc.Get("Feedback_Screenshot"), IsChecked = true };
            body.Children.Add(include);

            if (await PreviewAsync(png) is { } preview)
                body.Children.Add(preview);
        }

        body.Children.Add(BodyCopy(Loc.Get("Feedback_Sends"), dim: true));

        // Signed in, the answer goes to the account's address and the server reads it. Signed out,
        // the user may type one; without it the answer is on the ticket's page only.
        TextBox? address = null;
        if (signedIn)
        {
            if (Auth?.Email is { Length: > 0 } email)
                body.Children.Add(BodyCopy(Loc.Format("Feedback_RepliesTo", email), dim: true));
        }
        else
        {
            address = new TextBox
            {
                PlaceholderText = Loc.Get("Feedback_ReplyEmail"),
                InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.EmailSmtpAddress) } },
                MaxLength = 254,
            };
            body.Children.Add(address);
        }

        if (tickets is not null)
        {
            var list = new StackPanel { Spacing = 2 };
            body.Children.Add(list);
            _ = ShowTicketsAsync(list, tickets);
        }

        var answer = await PromptDialog.ShowAsync(
            root,
            Loc.Get("Feedback_Title"),
            new ScrollViewer
            {
                Content = body,
                // The dialog does not scroll by itself, and the preview and the ticket list can make
                // the window taller than a small screen.
                MaxHeight = Math.Max(320, root.Size.Height - 200),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            },
            primaryText: Loc.Get("Feedback_Send"),
            closeText: Loc.Get("Common_Cancel"),
            defaultButton: ContentDialogButton.Primary);

        if (answer != ContentDialogResult.Primary)
            return;

        var words = message.Text.Trim();
        if (words.Length == 0)
        {
            await Note(root, Loc.Get("Feedback_NeedWords"));
            return;
        }

        var kind = Chosen(kinds, FeedbackKind.All).Value;
        var area = Chosen(areas, FeedbackArea.All).Value;
        var picture = include?.IsChecked == true ? png : null;
        var typed = address?.Text.Trim();
        var replyTo = FeedbackService.IsAddress(typed) ? typed : null;

        var sent = await feedback.SendAsync(kind, area, words, picture, activity: true, replyTo, CancellationToken.None);
        if (sent is null)
        {
            await Note(root, Loc.Get("Feedback_Failed"));
            return;
        }

        // "We'll answer by email" only when there is an address to answer to. Without one the answer
        // is on the ticket's page, which the button opens.
        var mailed = signedIn ? Auth?.Email is { Length: > 0 } : replyTo is not null;
        var open = await PromptDialog.ShowAsync(
            root,
            title: null,
            Loc.Get(mailed ? "Feedback_SentAnswer" : "Feedback_Sent"),
            primaryText: Loc.Get("Feedback_OpenTicket"),
            closeText: Loc.Get("Common_OK"),
            defaultButton: ContentDialogButton.Close);

        if (open == ContentDialogResult.Primary)
            await Windows.System.Launcher.LaunchUriAsync(FeedbackService.TicketPage(sent.TicketId));
    }

    /// <summary>
    /// Your tickets: the account's tickets under the form, each with its status and a link to its
    /// page. Filled when the list arrives, which may be after the window has closed; the panel is then
    /// no longer on screen and nothing is shown. Nothing is shown for an account without tickets. A
    /// list that could not be read says so.
    /// </summary>
    private static async Task ShowTicketsAsync(StackPanel list, Task<IReadOnlyList<RPM.Core.Cloud.TicketSummary>?> reading)
    {
        var tickets = await reading;
        if (tickets is { Count: 0 })
            return;

        list.Children.Add(Label(Loc.Get("Feedback_Tickets")));
        list.Children.Add(new Border { Height = 6 });

        if (tickets is null)
        {
            list.Children.Add(BodyCopy(Loc.Get("Feedback_TicketsFailed"), dim: true));
            return;
        }

        foreach (var ticket in tickets)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var page = FeedbackService.TicketPage(ticket.TicketId);
            var link = new HyperlinkButton
            {
                NavigateUri = page,
                Padding = new Thickness(0, 2, 0, 2),
                FontSize = 13,
                HorizontalAlignment = HorizontalAlignment.Left,
                Content = new TextBlock
                {
                    Text = $"#{ticket.Number} {ticket.Title}",
                    TextTrimming = TextTrimming.CharacterEllipsis,
                },
            };
            ToolTipService.SetToolTip(link, Loc.Get("Feedback_OpenTicket"));
            row.Children.Add(link);

            if (TicketStatusText.KeyOf(ticket.Status) is { } key)
            {
                var status = BodyCopy(Loc.Get(key), dim: true);
                status.TextWrapping = TextWrapping.NoWrap;
                status.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(status, 1);
                row.Children.Add(status);
            }

            list.Children.Add(row);
        }
    }

    /// <summary>The row a list is showing. A ComboBox reports -1 before anything is picked and while
    /// its items are being filled, so the first row is the answer when the index is not a row.</summary>
    private static T Chosen<T>(ComboBox list, T[] rows) =>
        rows[Math.Clamp(list.SelectedIndex, 0, rows.Length - 1)];

    /// <summary>The shot, small, so the user can see what is about to be sent.</summary>
    private static async Task<Image?> PreviewAsync(byte[] png)
    {
        try
        {
            var source = new BitmapImage { DecodePixelWidth = 320 };
            using var stream = new Windows.Storage.Streams.InMemoryRandomAccessStream();
            await stream.WriteAsync(png.AsBuffer());
            stream.Seek(0);
            source.SetSource(stream);

            return new Image
            {
                Source = source,
                Stretch = Stretch.Uniform,
                MaxHeight = 200,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)
        {
            // The report does not need the preview. The picture still travels.
            return null;
        }
    }

    private static TextBlock BodyCopy(string text, bool dim = false) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        FontSize = dim ? 12 : 13,
        Foreground = new SolidColorBrush(dim
            ? Windows.UI.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)
            : Windows.UI.Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)),
    };

    private static TextBlock Label(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
        Margin = new Thickness(0, 2, 0, -6),
    };

    private static Task Note(XamlRoot root, string text) =>
        PromptDialog.ShowAsync(root, title: null, text, closeText: Loc.Get("Common_OK"));
}
