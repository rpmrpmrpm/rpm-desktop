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

/// <summary>Where a <see cref="LinkedStorageCard"/> is shown. It sets the frame's look, and whether the
/// card shows before the server says who may link.</summary>
public enum LinkedCardPlace
{
    /// <summary>The cloud settings. The card stays hidden until the server's answer says to show it,
    /// unless this account had the card last time.</summary>
    Settings,

    /// <summary>The cloud step of the setup. The step is about linking, so the card shows at once, with a
    /// turning record until the list arrives.</summary>
    Setup,
}

/// <summary>
/// The linked storage card: one row per provider, with Link, Sign in, Refresh, Folders and Unlink.
///
/// <para>The host calls <see cref="Start"/> when the card comes on screen and <see cref="Stop"/> when it
/// goes. The card reads nothing between them.</para>
///
/// <para>The card is drawn from the last list the cloud gave (<see cref="_state"/>), and every action
/// ends with a new read. While a scan runs, the list is read again every 5 seconds, so the count and
/// "(scanning)" follow the scan.</para>
///
/// <para>Reads can overlap: the start, the account changing, the 5 second timer and the end of an action
/// each start one. Each read takes a number, and only the answer of the last read started is drawn. An
/// earlier read that answers later is older, so it is dropped. All of this runs on the UI thread.</para>
///
/// <para>Refresh keeps the row's buttons off until the list after the scan is read. That list shows the
/// account as scanning, because the cloud records the ask before it answers, and a row that is scanning has
/// no Refresh. So one click asks for one scan.</para>
///
/// <para>An action is not stopped by <see cref="Stop"/>. A link may be waiting for the browser, and the
/// person can switch pages meanwhile. Only the reads stop.</para>
/// </summary>
public sealed partial class LinkedStorageCard : UserControl
{
    public static readonly DependencyProperty PlaceProperty = DependencyProperty.Register(
        nameof(Place), typeof(LinkedCardPlace), typeof(LinkedStorageCard),
        new PropertyMetadata(LinkedCardPlace.Settings, (d, _) => ((LinkedStorageCard)d).DressFrame()));

    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(5);
    private static readonly Windows.UI.Color MarkLinked = Windows.UI.Color.FromArgb(0xFF, 0x4C, 0xD9, 0x64);
    private static readonly Windows.UI.Color Amber = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xD4, 0x66);
    private static readonly Windows.UI.Color Red = Windows.UI.Color.FromArgb(0xFF, 0xFF, 0x6B, 0x6B);
    private static readonly Windows.UI.Color Dim = Windows.UI.Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF);

    private readonly AuthService _auth = App.Services.GetRequiredService<AuthService>();
    private readonly SettingsService _settings = App.Services.GetRequiredService<SettingsService>();
    private readonly LinkedStorageService _service = App.Services.GetRequiredService<LinkedStorageService>();

    /// <summary>Says how many linked tracks are already on this computer (the line under the count).</summary>
    private readonly CloudMirrorService _mirror = App.Services.GetRequiredService<CloudMirrorService>();

    /// <summary>The last list the cloud gave, or null before the first answer.</summary>
    private LinkedCardState? _state;

    /// <summary>The access the card is drawn with, or null while it is hidden (see
    /// <see cref="LinkedCardText.ShownWith"/>), and the account it was read for. The card can start again on
    /// the same instance, so another account starts from null and is never shown a card because the
    /// account before it was.</summary>
    private (string? Account, LinkAccess? Access) _shown;

    /// <summary>The number of the last read started. See the class summary.</summary>
    private int _reads;

    /// <summary>Cancelled by <see cref="Stop"/>. Reads only; see the class summary.</summary>
    private CancellationTokenSource _stop = new();

    private UiTimer? _poll;

    /// <summary>Providers with an action running. Their buttons are off until it ends.</summary>
    private readonly HashSet<string> _busy = [];

    /// <summary>Links waiting for the person on the provider's page. Their row shows Cancel, and they end
    /// at <see cref="Stop"/>.</summary>
    private readonly LinkWaits _waits = new();

    /// <summary>Why the last link or unlink of a provider did not finish. Cleared when the next one
    /// starts.</summary>
    private readonly Dictionary<string, Sentence> _failures = [];

    public LinkedStorageCard()
    {
        InitializeComponent();
        DressFrame();
    }

    /// <summary>Where the card is shown. See <see cref="LinkedCardPlace"/>.</summary>
    public LinkedCardPlace Place
    {
        get => (LinkedCardPlace)GetValue(PlaceProperty);
        set => SetValue(PlaceProperty, value);
    }

    private void DressFrame()
    {
        if (Place == LinkedCardPlace.Setup)
        {
            // As the other cards of the setup steps.
            Frame.ClearValue(Border.StyleProperty);
            Frame.CornerRadius = new CornerRadius(12);
            Frame.Padding = new Thickness(18, 16, 18, 18);
            Frame.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x13, 0xFF, 0xFF, 0xFF));
            Frame.BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0x2B, 0xFF, 0xFF, 0xFF));
            Frame.BorderThickness = new Thickness(1);
            return;
        }

        Frame.Style = (Style)Application.Current.Resources["ContentBorderStyle"];
        Frame.Padding = new Thickness(18);
    }

    /// <summary>The card is on screen: it is drawn from the last known list, and the list is read
    /// again.</summary>
    public void Start()
    {
        _stop = new CancellationTokenSource();
        _mirror.LinkedHeldChanged += OnLinkedHeldChanged;
        _auth.Changed += OnAuthChanged;
        if (_poll is null)
        {
            _poll = UiTimer.On(DispatcherQueue);
            _poll.Interval = PollEvery;
            _poll.IsRepeating = false;
            _poll.Tick += (_, _) => _ = RefreshAsync();
        }

        // Without a list, an account that had the card last time gets it at once with a turning record, so
        // it does not push the page down when the answer arrives. Its access is not known yet, so a first
        // read that fails still shows the card, with Try again.
        if (_auth.IsLoggedIn && _auth.UserId is { } account && _shown.Account != account)
        {
            _state = null;
            if (_service.LastShown is { } last && last.Account == account)
            {
                _state = last.State;
                _shown = (account, last.Access);
            }
            else
            {
                // The library can hold tracks of a linked account before the card was ever opened.
                var had = Place == LinkedCardPlace.Setup
                    || _settings.LinkedCardAccount == account
                    || _mirror.LinkedHeld.Count > 0;
                _shown = (account, had ? LinkAccess.Unknown : null);
            }
        }
        Render();
        _ = RefreshAsync();
    }

    /// <summary>The card is off screen: the reads stop. An action that is running goes on.</summary>
    public void Stop()
    {
        _mirror.LinkedHeldChanged -= OnLinkedHeldChanged;
        _auth.Changed -= OnAuthChanged;
        _poll?.Stop();
        _stop.Cancel();
    }

    private void OnRetry(object sender, RoutedEventArgs e) => _ = RefreshAsync();

    /// <summary>May arrive on any thread.</summary>
    private void OnAuthChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_stop.IsCancellationRequested)
            _ = RefreshAsync();
    });

    /// <summary>A library pass counted the linked tracks on this computer again. It runs on the pass's
    /// thread.</summary>
    private void OnLinkedHeldChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (!_stop.IsCancellationRequested)
            Render();
    });

    private async Task RefreshAsync()
    {
        var ticket = ++_reads;
        var stop = _stop.Token;
        var account = _auth.UserId;
        try
        {
            var state = await _service.ReadAsync(stop);
            if (ticket != _reads || stop.IsCancellationRequested)
                return;
            var before = _shown.Account == account ? _shown.Access : null;
            _shown = (account, LinkedCardText.ShownWith(state, before));
            if (LinkedCardText.ScanEnded(_state, state))
                RPM.Desktop.Services.Shell.Background.Run(() => _mirror.RefreshAsync(force: true));
            _state = state;
            if (state is LinkedCardState.Ready ready && account is not null)
            {
                _settings.LinkedCardAccount = _shown.Access is null ? null : account;
                _service.LastShown = _shown.Access is { } access ? (account, access, ready) : null;
            }
            Render();
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Scope.Said("linked", $"the linked storage card could not be drawn: {ex.Message}");
        }
    }

    private void Render()
    {
        Rows.Children.Clear();
        Note.Visibility = Visibility.Collapsed;
        RetryButton.Visibility = Visibility.Collapsed;

        Visibility = _shown.Access is null ? Visibility.Collapsed : Visibility.Visible;
        var waiting = _state is null && _shown.Access is not null;
        LoadingPanel.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        Loader.Spinning = waiting;

        switch (_state)
        {
            case LinkedCardState.Failed:
                Note.Text = Loc.Get("Linked_LoadFailed");
                Note.Visibility = Visibility.Visible;
                RetryButton.Visibility = Visibility.Visible;
                break;

            case LinkedCardState.Ready ready when _shown.Access is { } access:
                foreach (var (provider, row) in LinkedCardText.Rows(ready.Sources, access, _mirror.LinkedHeld))
                    Rows.Children.Add(Row(provider, row));
                break;
        }

        // Read again while a scan runs. Start restarts a running timer, so there is one wait at a time.
        if (_state is LinkedCardState.Ready { Sources: var sources }
            && sources.Any(s => s.Scanning)
            && !_stop.IsCancellationRequested)
            _poll?.Start();
        else
            _poll?.Stop();
    }

    private UIElement Row(string provider, LinkedRowText row)
    {
        var busy = _busy.Contains(provider);

        var grid = new Grid { ColumnSpacing = 14 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(Tile(provider, row.Mark));

        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);

        // The status goes under the name, not beside it, so an account name has the whole width of the text
        // column. Beside the name and the buttons, an email address breaks in the middle.
        text.Children.Add(new TextBlock
        {
            Text = row.Name,
            FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
        });
        text.Children.Add(Line(row.Status.Text, Windows.UI.Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)));

        if (row.Count is { } count)
            text.Children.Add(Line(count.Text, Dim));
        if (row.Held is { } held)
            text.Children.Add(Line(held.Text, Dim));
        if (row.Warning is { } warning)
            text.Children.Add(Line(warning.Text, Amber));
        if (_failures.TryGetValue(provider, out var failure))
            text.Children.Add(Line(failure.Text, Red));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(buttons, 2);
        grid.Children.Add(buttons);

        // While the provider's page is open, the only thing to do on the row is to stop waiting for it.
        if (_waits.IsWaiting(provider))
        {
            text.Children.Add(Line(Loc.Format("Linked_Waiting", row.Name), Dim));
            buttons.Children.Add(ActionButton(GlassButton(), "Common_Cancel", "\uf00d", busy: false, () =>
            {
                _waits.Cancel(provider);
                return Task.CompletedTask;
            }));
            return grid;
        }

        if (row.CanLink)
            buttons.Children.Add(ActionButton(new RpmPrimaryButton(), "Linked_Link", "\uf0c1", busy, () => LinkFlowAsync(provider)));
        if (row.CanSignIn)
            buttons.Children.Add(ActionButton(new RpmPrimaryButton(), "Linked_SignIn", "\uf2f6", busy, () => LinkFlowAsync(provider)));
        if (row.CanRefresh)
            buttons.Children.Add(ActionButton(GlassButton(), "Linked_Refresh", "\uf021", busy, () => RefreshFlowAsync(provider)));
        if (row.CanChooseFolders)
            buttons.Children.Add(ActionButton(GlassButton(), "Linked_Folders", "\uf07b", busy, () => ChooseFoldersAsync(provider)));
        if (row.CanUnlink)
            buttons.Children.Add(ActionButton(GlassButton(), "Linked_Unlink", "\uf127", busy, () => UnlinkFlowAsync(provider)));
        if (row.CanRetry)
            buttons.Children.Add(ActionButton(GlassButton(), "Linked_Retry", "\uf021", busy, RefreshAsync));

        return grid;
    }

    /// <summary>The provider's logo on a white tile, with a dot on its corner: green when linked, amber when
    /// something needs the person, none otherwise. A provider that cannot be linked yet is dimmed.</summary>
    private static FrameworkElement Tile(string provider, LinkedMark mark)
    {
        var tile = new Grid
        {
            Width = 38,
            Height = 38,
            VerticalAlignment = VerticalAlignment.Top,
            Opacity = LinkedCardText.CanBeLinked(provider) ? 1 : 0.45,
        };
        tile.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(9),
            Background = new SolidColorBrush(Microsoft.UI.Colors.White),
            // The logo shapes carry their own margin inside their box, so the padding is small.
            Padding = new Thickness(5),
            Child = new ProviderLogo { Logo = LinkedBrand.Of(provider).Logo },
        });

        if (mark != LinkedMark.Off)
        {
            tile.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 12,
                Height = 12,
                Fill = new SolidColorBrush(mark == LinkedMark.Linked ? MarkLinked : Amber),
                Stroke = new SolidColorBrush(Windows.UI.Color.FromArgb(0xFF, 0x14, 0x18, 0x1E)),
                StrokeThickness = 2,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, -4, -4),
            });
        }
        return tile;
    }

    private static TextBlock Line(string text, Windows.UI.Color colour) => new()
    {
        Text = text,
        FontSize = 12,
        Foreground = new SolidColorBrush(colour),
        TextWrapping = TextWrapping.Wrap,
    };

    private static Button GlassButton() => new() { Style = (Style)Application.Current.Resources["GlassButtonStyle"] };

    private static Button ActionButton(Button button, string key, string glyph, bool busy, Func<Task> act)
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
    private LinkedSourceEntry? Entry(string provider) =>
        _state is LinkedCardState.Ready ready ? LinkedCardText.EntryFor(ready.Sources, provider) : null;

    /// <summary>Link, or Sign in for an account that needs it. The same account signs in again without a
    /// question. Another account of the provider is replaced only after the person agrees.</summary>
    private async Task LinkFlowAsync(string provider)
    {
        if (!_busy.Add(provider))
            return;
        _failures.Remove(provider);
        var wait = _waits.Start(provider, _stop.Token);
        Render();

        LinkOutcome outcome;
        try
        {
            outcome = await _service.LinkAsync(provider, replace: false, wait);
            if (outcome is LinkOutcome.OtherAccount other)
                outcome = !await AskReplaceAsync(provider, other.LinkedAccount)
                    ? new LinkOutcome.Cancelled()
                    // A second "other account" after the person agreed to replace is not a question
                    // to ask again.
                    : await _service.LinkAsync(provider, replace: true, wait) is var again
                        and not LinkOutcome.OtherAccount ? again : new LinkOutcome.Failed();
        }
        finally
        {
            _waits.End(provider);
            _busy.Remove(provider);
        }

        if (LinkedCardText.LinkFailure(outcome, provider) is { } failure)
            _failures[provider] = failure;
        Render();
        await RefreshAsync();

        // A new account has no folders yet, so the picker opens. An account signed in again keeps its
        // folders, and nothing opens.
        if (outcome is LinkOutcome.Linked && Entry(provider) is { State: "linked", Folders.Count: 0 })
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
        if (XamlRoot is not { } root || Entry(provider) is not { State: "linked" } entry)
            return;
        if (!_busy.Add(provider))
            return;
        Render();
        try
        {
            await LinkedFoldersDialog.ShowAsync(root, _service, entry);
        }
        finally
        {
            _busy.Remove(provider);
            Render();
        }
        await RefreshAsync();
    }

    /// <summary>Scans the folders of <paramref name="provider"/> now. The list is read again in both cases:
    /// after a scan was asked for it shows "(scanning)", and after a refusal it may show why, such as an
    /// account that may no longer link.</summary>
    private async Task RefreshFlowAsync(string provider)
    {
        if (!_busy.Add(provider))
            return;
        _failures.Remove(provider);
        Render();
        try
        {
            try
            {
                await _service.ScanAsync(provider, CancellationToken.None);
            }
            catch (Exception ex)
            {
                Scope.Said("linked", $"{provider} could not be refreshed: {ex.Message}");
                _failures[provider] = Sentence.Of("Linked_RefreshFailed", LinkedProviders.Name(provider));
            }
            await RefreshAsync();
        }
        finally
        {
            _busy.Remove(provider);
            Render();
        }
    }

    private async Task UnlinkFlowAsync(string provider)
    {
        if (Entry(provider) is not { } entry)
            return;
        var (title, body) = LinkedCardText.UnlinkPrompt(entry);
        var answer = await PromptDialog.ShowAsync(
            XamlRoot, title.Text, body.Text,
            primaryText: Loc.Get("Linked_Unlink"),
            closeText: Loc.Get("Common_Cancel"));
        if (answer != ContentDialogResult.Primary || !_busy.Add(provider))
            return;

        _failures.Remove(provider);
        Render();
        try
        {
            await _service.UnlinkAsync(provider, CancellationToken.None);
        }
        catch (Exception ex)
        {
            Scope.Said("linked", $"{provider} could not be unlinked: {ex.Message}");
            _failures[provider] = Sentence.Of("Linked_UnlinkFailed", LinkedProviders.Name(provider));
        }
        finally
        {
            _busy.Remove(provider);
            Render();
        }
        await RefreshAsync();
    }
}
