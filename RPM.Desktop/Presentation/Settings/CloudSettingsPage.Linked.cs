using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Cloud.Linked;
using RPM.Core.Diagnostics;
using RPM.Desktop.Presentation.Controls;
using RPM.Desktop.Presentation.Dialogs;
using RPM.Desktop.Services.Cloud;
using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Settings;

/// <summary>
/// The linked storage card: one row per provider, with Link, Sign in, Refresh, Folders and Unlink.
///
/// <para>The card is drawn from the last list the cloud gave (<see cref="_linkedState"/>), and every
/// action ends with a new read. While a scan runs, the list is read again every 5 seconds, so the count
/// and "(scanning)" follow the scan.</para>
///
/// <para>Reads can overlap: the page opening, the account changing, the 5 second timer and the end of
/// an action each start one. Each read takes a number, and only the answer of the last read started is
/// drawn. An earlier read that answers later is older, so it is dropped. All of this runs on the UI
/// thread.</para>
///
/// <para>Refresh keeps the row's buttons off until the list after the scan is read. That list shows the
/// account as scanning, because the cloud records the ask before it answers, and a row that is scanning has
/// no Refresh. So one click asks for one scan.</para>
///
/// <para>An action is not stopped when the page closes. A link may be waiting for the browser, and the
/// person can switch pages meanwhile. Only the reads stop.</para>
/// </summary>
public sealed partial class CloudSettingsPage
{
    private static readonly TimeSpan LinkedPollEvery = TimeSpan.FromSeconds(5);
    private static readonly Windows.UI.Color MarkOff = Windows.UI.Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF);
    private static readonly Windows.UI.Color MarkLinked = Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xD9, 0x64);
    private static readonly Windows.UI.Color LinkedAmber = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xD4, 0x66);
    private static readonly Windows.UI.Color LinkedRed = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x6B, 0x6B);

    private readonly LinkedStorageService _linkedService;

    /// <summary>Says how many linked tracks are already on this computer (the line under the count).</summary>
    private readonly CloudMirrorService _mirror;

    /// <summary>The last list the cloud gave, or null before the first answer.</summary>
    private LinkedCardState? _linkedState;

    /// <summary>The access the card is drawn with, or null while it is hidden (see
    /// <see cref="LinkedCardText.ShownWith"/>), and the account it was read for. The page can open again on
    /// the same instance, so another account starts from null and is never shown a card because the
    /// account before it was.</summary>
    private (string? Account, LinkAccess? Access) _linkedShown;

    /// <summary>The number of the last read started. See the class summary.</summary>
    private int _linkedReads;

    /// <summary>Cancelled when the page closes. Reads only; see the class summary.</summary>
    private CancellationTokenSource _linkedStop = new();

    private UiTimer? _linkedPoll;

    /// <summary>Providers with an action running. Their buttons are off until it ends.</summary>
    private readonly HashSet<string> _linkedBusy = [];

    /// <summary>Links waiting for the person on the provider's page. Their row shows Cancel, and they end
    /// when the page closes.</summary>
    private readonly LinkWaits _linkWaits = new();

    /// <summary>Why the last link or unlink of a provider did not finish. Cleared when the next one
    /// starts.</summary>
    private readonly Dictionary<string, Sentence> _linkedFailures = [];

    private void StartLinked()
    {
        _linkedStop = new CancellationTokenSource();
        _mirror.LinkedHeldChanged += OnLinkedHeldChanged;
        if (_linkedPoll is null)
        {
            _linkedPoll = UiTimer.On(DispatcherQueue);
            _linkedPoll.Interval = LinkedPollEvery;
            _linkedPoll.IsRepeating = false;
            _linkedPoll.Tick += (_, _) => _ = RefreshLinkedAsync();
        }

        // Drawn from the last known list first, then asked again, as the rest of the page is. Without a list,
        // an account that had the card last time gets it at once with a turning record, so it does not push
        // the page down when the answer arrives. Its access is not known yet, so a first read that fails
        // still shows the card, with Try again.
        if (_auth.IsLoggedIn && _auth.UserId is { } account && _linkedShown.Account != account)
        {
            _linkedState = null;
            if (_linkedService.LastShown is { } last && last.Account == account)
            {
                _linkedState = last.State;
                _linkedShown = (account, last.Access);
            }
            else
            {
                // The library can hold tracks of a linked account before the card was ever opened.
                var had = _settings.LinkedCardAccount == account || _mirror.LinkedHeld.Count > 0;
                _linkedShown = (account, had ? LinkAccess.Unknown : null);
            }
        }
        RenderLinked();
        _ = RefreshLinkedAsync();
    }

    private void StopLinked()
    {
        _mirror.LinkedHeldChanged -= OnLinkedHeldChanged;
        _linkedPoll?.Stop();
        _linkedStop.Cancel();
    }

    private void OnLinkedRetry(object sender, RoutedEventArgs e) => _ = RefreshLinkedAsync();

    /// <summary>A library pass counted the linked tracks on this computer again. It runs on the pass's
    /// thread.</summary>
    private void OnLinkedHeldChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_linkedStop.IsCancellationRequested)
            RenderLinked();
    });

    private async Task RefreshLinkedAsync()
    {
        var ticket = ++_linkedReads;
        var stop = _linkedStop.Token;
        var account = _auth.UserId;
        try
        {
            var state = await _linkedService.ReadAsync(stop);
            if (ticket != _linkedReads || stop.IsCancellationRequested)
                return;
            var before = _linkedShown.Account == account ? _linkedShown.Access : null;
            _linkedShown = (account, LinkedCardText.ShownWith(state, before));
            if (LinkedCardText.ScanEnded(_linkedState, state))
                RPM.Desktop.Services.Shell.Background.Run(() => _mirror.RefreshAsync(force: true));
            _linkedState = state;
            if (state is LinkedCardState.Ready ready && account is not null)
            {
                _settings.LinkedCardAccount = _linkedShown.Access is null ? null : account;
                _linkedService.LastShown = _linkedShown.Access is { } access ? (account, access, ready) : null;
            }
            RenderLinked();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Scope.Said("linked", $"the linked storage card could not be drawn: {ex.Message}");
        }
    }

    private void RenderLinked()
    {
        LinkedRows.Children.Clear();
        LinkedNote.Visibility = Visibility.Collapsed;
        LinkedRetryButton.Visibility = Visibility.Collapsed;

        LinkedCard.Visibility = _linkedShown.Access is null ? Visibility.Collapsed : Visibility.Visible;
        var waiting = _linkedState is null && _linkedShown.Access is not null;
        LinkedLoading.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        LinkedLoader.Spinning = waiting;

        switch (_linkedState)
        {
            case LinkedCardState.Failed:
                LinkedNote.Text = Loc.Get("Linked_LoadFailed");
                LinkedNote.Visibility = Visibility.Visible;
                LinkedRetryButton.Visibility = Visibility.Visible;
                break;

            case LinkedCardState.Ready ready when _linkedShown.Access is { } access:
                foreach (var (provider, row) in LinkedCardText.Rows(ready.Sources, access, _mirror.LinkedHeld))
                    LinkedRows.Children.Add(LinkedRow(provider, row));
                break;
        }

        // Read again while a scan runs. Start restarts a running timer, so there is one wait at a time.
        if (_linkedState is LinkedCardState.Ready { Sources: var sources }
            && sources.Any(s => s.Scanning)
            && !_linkedStop.IsCancellationRequested)
            _linkedPoll?.Start();
        else
            _linkedPoll?.Stop();
    }

    private UIElement LinkedRow(string provider, LinkedRowText row)
    {
        var busy = _linkedBusy.Contains(provider);

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new FontIcon
        {
            Style = (Style)Application.Current.Resources["FaIcon"],
            Glyph = "\uf111",
            FontSize = 12,
            Foreground = new SolidColorBrush(row.Mark switch
            {
                LinkedMark.Linked => MarkLinked,
                LinkedMark.Warning => LinkedAmber,
                _ => MarkOff,
            }),
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 4, 0, 0),
        });

        var text = new StackPanel { Spacing = 2 };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        // A grid, not a horizontal stack, so a long account name wraps instead of running off the card.
        var head = new Grid { ColumnSpacing = 10 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.Children.Add(new TextBlock
        {
            Text = row.Name,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var status = LinkedLine(row.Status.Text, Windows.UI.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF));
        status.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(status, 1);
        head.Children.Add(status);
        text.Children.Add(head);

        if (row.Count is { } count)
            text.Children.Add(LinkedLine(count.Text, Windows.UI.Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)));
        if (row.Held is { } held)
            text.Children.Add(LinkedLine(held.Text, Windows.UI.Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)));
        if (row.Warning is { } warning)
            text.Children.Add(LinkedLine(warning.Text, LinkedAmber));
        if (_linkedFailures.TryGetValue(provider, out var failure))
            text.Children.Add(LinkedLine(failure.Text, LinkedRed));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);

        // While the provider's page is open, the only thing to do on the row is to stop waiting for it.
        if (_linkWaits.IsWaiting(provider))
        {
            text.Children.Add(LinkedLine(Loc.Format("Linked_Waiting", row.Name), Windows.UI.Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF)));
            buttons.Children.Add(LinkedButton(GlassButton(), "Common_Cancel", "\uf00d", busy: false, () =>
            {
                _linkWaits.Cancel(provider);
                return Task.CompletedTask;
            }));
            return grid;
        }

        if (row.CanLink)
            buttons.Children.Add(LinkedButton(new RpmPrimaryButton(), "Linked_Link", "\uf0c1", busy, () => LinkFlowAsync(provider)));
        if (row.CanSignIn)
            buttons.Children.Add(LinkedButton(new RpmPrimaryButton(), "Linked_SignIn", "\uf2f6", busy, () => LinkFlowAsync(provider)));
        if (row.CanRefresh)
            buttons.Children.Add(LinkedButton(GlassButton(), "Linked_Refresh", "\uf021", busy, () => RefreshFlowAsync(provider)));
        if (row.CanChooseFolders)
            buttons.Children.Add(LinkedButton(GlassButton(), "Linked_Folders", "\uf07b", busy, () => ChooseFoldersAsync(provider)));
        if (row.CanUnlink)
            buttons.Children.Add(LinkedButton(GlassButton(), "Linked_Unlink", "\uf127", busy, () => UnlinkFlowAsync(provider)));
        if (row.CanRetry)
            buttons.Children.Add(LinkedButton(GlassButton(), "Linked_Retry", "\uf021", busy, RefreshLinkedAsync));

        return grid;
    }

    private static TextBlock LinkedLine(string text, Windows.UI.Color colour) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = new SolidColorBrush(colour),
        TextWrapping = TextWrapping.Wrap,
    };

    private static Button GlassButton() => new() { Style = (Style)Application.Current.Resources["GlassButtonStyle"] };

    private static Button LinkedButton(Button button, string key, string glyph, bool busy, Func<Task> act)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon
        {
            Style = (Style)Application.Current.Resources["FaIcon"],
            Glyph = glyph,
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        });
        content.Children.Add(new TextBlock { Text = Loc.Get(key), VerticalAlignment = VerticalAlignment.Center });
        button.Content = content;
        button.IsEnabled = !busy;

        // A click handler must not throw: on WinUI an exception there ends the app.
        button.Click += async (_, _) =>
        {
            try { await act(); }
            catch (Exception ex) { Scope.Said("linked", $"a linked storage action failed: {ex.Message}"); }
        };
        return button;
    }

    /// <summary>The entry the row for <paramref name="provider"/> shows now, or null.</summary>
    private LinkedSourceEntry? LinkedEntry(string provider) =>
        _linkedState is LinkedCardState.Ready ready ? LinkedCardText.EntryFor(ready.Sources, provider) : null;

    /// <summary>Link, or Sign in for an account that needs it. The same account signs in again without a
    /// question. Another account of the provider is replaced only after the person agrees.</summary>
    private async Task LinkFlowAsync(string provider)
    {
        if (!_linkedBusy.Add(provider))
            return;
        _linkedFailures.Remove(provider);
        var wait = _linkWaits.Start(provider, _linkedStop.Token);
        RenderLinked();

        LinkOutcome outcome;
        try
        {
            outcome = await _linkedService.LinkAsync(provider, replace: false, wait);
            if (outcome is LinkOutcome.OtherAccount other)
                outcome = !await AskReplaceAsync(provider, other.LinkedAccount)
                    ? new LinkOutcome.Cancelled()
                    // A second "other account" after the person agreed to replace is not a question
                    // to ask again.
                    : await _linkedService.LinkAsync(provider, replace: true, wait) is var again
                        and not LinkOutcome.OtherAccount ? again : new LinkOutcome.Failed();
        }
        finally
        {
            _linkWaits.End(provider);
            _linkedBusy.Remove(provider);
        }

        if (LinkedCardText.LinkFailure(outcome, provider) is { } failure)
            _linkedFailures[provider] = failure;
        RenderLinked();
        await RefreshLinkedAsync();

        // A new account has no folders yet, so the picker opens. An account signed in again keeps its
        // folders, and nothing opens.
        if (outcome is LinkOutcome.Linked && LinkedEntry(provider) is { State: "linked", Folders.Count: 0 })
            await ChooseFoldersAsync(provider);
    }

    private async Task<bool> AskReplaceAsync(string provider, string account) =>
        await PromptDialog.ShowAsync(
            XamlRoot,
            Loc.Format("Linked_ReplaceTitle", account),
            Loc.Format("Linked_ReplaceBody", LinkedProviders.Name(provider)),
            primaryText: Loc.Get("Linked_Replace"),
            closeText: Loc.Get("Common_Cancel")) == ContentDialogResult.Primary;

    private async Task ChooseFoldersAsync(string provider)
    {
        if (XamlRoot is not { } root || LinkedEntry(provider) is not { State: "linked" } entry)
            return;
        if (!_linkedBusy.Add(provider))
            return;
        RenderLinked();
        try
        {
            await LinkedFoldersDialog.ShowAsync(root, _linkedService, entry);
        }
        finally
        {
            _linkedBusy.Remove(provider);
            RenderLinked();
        }
        await RefreshLinkedAsync();
    }

    /// <summary>Scans the folders of <paramref name="provider"/> now. The list is read again in both cases:
    /// after a scan was asked for it shows "(scanning)", and after a refusal it may show why, such as an
    /// account that may no longer link.</summary>
    private async Task RefreshFlowAsync(string provider)
    {
        if (!_linkedBusy.Add(provider))
            return;
        _linkedFailures.Remove(provider);
        RenderLinked();
        try
        {
            try
            {
                await _linkedService.ScanAsync(provider, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Scope.Said("linked", $"{provider} could not be refreshed: {ex.Message}");
                _linkedFailures[provider] = Sentence.Of("Linked_RefreshFailed", LinkedProviders.Name(provider));
            }
            await RefreshLinkedAsync();
        }
        finally
        {
            _linkedBusy.Remove(provider);
            RenderLinked();
        }
    }

    private async Task UnlinkFlowAsync(string provider)
    {
        if (LinkedEntry(provider) is not { } entry)
            return;
        var (title, body) = LinkedCardText.UnlinkPrompt(entry);
        var answer = await PromptDialog.ShowAsync(
            XamlRoot, title.Text, body.Text,
            primaryText: Loc.Get("Linked_Unlink"),
            closeText: Loc.Get("Common_Cancel"));
        if (answer != ContentDialogResult.Primary || !_linkedBusy.Add(provider))
            return;

        _linkedFailures.Remove(provider);
        RenderLinked();
        try
        {
            await _linkedService.UnlinkAsync(provider, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Scope.Said("linked", $"{provider} could not be unlinked: {ex.Message}");
            _linkedFailures[provider] = Sentence.Of("Linked_UnlinkFailed", LinkedProviders.Name(provider));
        }
        finally
        {
            _linkedBusy.Remove(provider);
            RenderLinked();
        }
        await RefreshLinkedAsync();
    }
}
