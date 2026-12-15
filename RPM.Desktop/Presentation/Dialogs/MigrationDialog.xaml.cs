using System.Globalization;
using System.Net;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Shapes;
using RPM.Core.Migration;
using RPM.Desktop.Presentation.Common;
using RPM.Desktop.Presentation.Main.Models;
using RPM.Desktop.Services.Art;
using RPM.Desktop.Services.Migration;
using RPM.Desktop.Services.Shell;
using RPM.Desktop.Strings;
using Windows.Foundation;
using Windows.UI;

namespace RPM.Desktop.Presentation.Dialogs;

/// <summary>
/// Imports a library from another music app: choose the app, connect to it (a library file, playlist
/// files, or a server sign-in), see what was found, choose where it goes, follow the progress, read the
/// report.
///
/// <para>The import itself belongs to <see cref="MigrationService"/>, not to this window. Hide closes the
/// window and the import goes on; opening the window again (Add music, From another app) shows it where
/// it is. Every face that shows an import also says that nothing in the other app is changed or
/// removed.</para>
///
/// <para>Once an app is chosen, the window takes its look (<see cref="MigrationLook"/>): its logo and its
/// accent over the vinyl band, and the accent on the focused field, the chosen place and the current step.
/// Everything shown comes from what the reader and the run already know; nothing is read for it.</para>
/// </summary>
public sealed partial class MigrationDialog : ContentDialog
{
    private enum Face { Apps, Connect, Reading, Summary, Progress, Report }

    /// <summary>The keys the text fields, the drop-down and the focus ring read their accent from. They
    /// all hold <see cref="_accent"/>, whose colour changes with the app.</summary>
    private static readonly string[] AccentKeys =
    [
        "TextControlBorderBrushFocused", "TextControlElevationBorderFocusedBrush",
        "ComboBoxBorderBrushFocused", "ComboBoxBorderBrushPressed",
        "FocusStrokeColorOuterBrush", "SystemControlFocusVisualPrimaryBrush",
    ];

    private static readonly Color Text = Color.FromArgb(0xF0, 0xFF, 0xFF, 0xFF);
    private static readonly Color Soft = Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF);
    private static readonly Color Faint = Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF);
    private static readonly Color Bar = Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF);
    private static readonly Color Done = Color.FromArgb(0xFF, 0x4C, 0xD9, 0x64);
    private static readonly Color NotDone = Color.FromArgb(0xFF, 0xFF, 0x8B, 0x96);
    private static readonly Color Idle = Color.FromArgb(0x0F, 0xFF, 0xFF, 0xFF);

    /// <summary>The most rows of the playlist tree in the summary, and the most tracks of the album in the
    /// Now card. The rest is counted, not listed.</summary>
    private const int PlaylistRowsShown = 8;
    private const int AlbumRowsShown = 7;

    /// <summary>Columns of the cover wall while importing, and of the mosaic in the report.</summary>
    private const int WallColumns = 7;
    private const int MosaicColumns = 16;

    private readonly MigrationService _service;
    private readonly FolderPickerService _picker;
    private readonly DispatcherQueue _dispatcher;
    private readonly SolidColorBrush _accent = new(Colors.Transparent);
    private readonly SolidColorBrush _selected = new(Colors.Transparent);
    private readonly CancellationTokenSource _closing = new();

    private Face _face;
    private SourceKind _kind;
    private MigrationConnection? _connection;
    private SourceLibrary? _library;

    /// <summary>The person is signing in again to continue an import that stopped on an expired sign-in.
    /// The import then continues with its own destination, without the "where to" choice: a cloud-only
    /// import must not turn into one to this computer with one click.</summary>
    private bool _signingInAgain;
    private Estimate? _estimate;
    private LibraryFacts? _facts;
    private bool _toCloud;

    /// <summary>The person chose to keep the files where they are. It applies only while the files panel is
    /// offered (see <see cref="Keeping"/>).</summary>
    private bool _keep;

    /// <summary>Whether rpm writes tags into the files it keeps where they are: the Settings choice, or the
    /// destination of an unfinished import that is continued. This dialog does not ask.</summary>
    private bool _tagKept = true;

    /// <summary>The share of the library's files this computer can open where they are
    /// (<see cref="FilesOnThisComputer"/>). Keeping is offered only when it is above zero.</summary>
    private double _hereShare;
    private CancellationTokenSource? _work;
    private IReadOnlyList<PlexServerChoice> _plexServers = [];

    private MigrationDialog(MigrationService service, FolderPickerService picker)
    {
        _service = service;
        _picker = picker;
        _dispatcher = DispatcherQueue.GetForCurrentThread();

        InitializeComponent();
        // The controls read these keys when their template is applied, which is after this. Each key holds
        // the same brush, so a change of its colour reaches every control at once.
        foreach (var key in AccentKeys)
            Resources[key] = _accent;
        GroupFileKicker.Text = Kicker("Migration_GroupFile");
        GroupServerKicker.Text = Kicker("Migration_GroupServer");
        GroupOnlineKicker.Text = Kicker("Migration_GroupOnline");
        AlongKicker.Text = Kicker("Migration_AlsoImported");
        PlaylistsKicker.Text = Kicker("Migration_StatPlaylists");
        DecadesKicker.Text = Kicker("Migration_ByDecade");
        NowKicker.Text = Kicker("Migration_Now");
        WallKicker.Text = Kicker("Migration_InRpmNow");

        // The default size shows the progress face, the tallest, without scrolling.
        Shell.AttachResize(this, minWidth: 640, minHeight: 480, maxWidth: 980, defaultHeight: 700, defaultWidth: 860);

        _service.Changed += OnServiceChanged;
        Closed += (_, _) =>
        {
            _service.Changed -= OnServiceChanged;
            _work?.Cancel();
            _closing.Cancel();
        };

        // A running or stopped import opens where it is; a finished one shows its report once. After that
        // the window starts at the list of apps, so another import can be started.
        var stopped = _service.LastEnd is not null && _service.LastEnd != RunEnd.Finished;
        var unseenReport = _service.LastEnd == RunEnd.Finished && !_service.ReportSeen;
        if (_service.Current is not null && (_service.IsRunning || stopped || unseenReport))
            ShowRun();
        else
            ShowApps();
    }

    public static async Task ShowAsync(XamlRoot xamlRoot, MigrationService service, FolderPickerService picker)
    {
        var dialog = new MigrationDialog(service, picker) { XamlRoot = xamlRoot };
        await DialogHost.ShowAsync(dialog);
    }

    // ── faces ──

    private void Show(Face face)
    {
        if (face != Face.Connect)
            _finding?.Cancel();
        _face = face;
        AppsFace.Visibility = Vis(face == Face.Apps);
        ConnectFace.Visibility = Vis(face == Face.Connect);
        ReadingFace.Visibility = Vis(face == Face.Reading);
        SummaryFace.Visibility = Vis(face == Face.Summary);
        ProgressFace.Visibility = Vis(face == Face.Progress);
        ReportFace.Visibility = Vis(face == Face.Report);
        ReadingSpinner.Spinning = face == Face.Reading;

        BackButton.Visibility = Vis(face is Face.Connect or Face.Summary);
        HideNote.Visibility = Vis(face == Face.Progress && _service.IsRunning);
        CloseButton.Visibility = Vis(face != Face.Report && (face != Face.Progress || !_service.IsRunning));
        HideButton.Visibility = Vis(face == Face.Progress && _service.IsRunning);
        PauseButton.Visibility = Vis(face == Face.Progress && _service.IsRunning);
        RetryButton.Visibility = Vis(face == Face.Report && _service.LastReport?.NotImported.Count > 0);
        StartOverButton.Visibility = Visibility.Collapsed;
        PrimaryButton.Visibility = Visibility.Collapsed;
    }

    private void Primary(string key, bool enabled = true)
    {
        PrimaryText.Text = Loc.Get(key);
        PrimaryButton.IsEnabled = enabled;
        PrimaryButton.Visibility = Visibility.Visible;
    }

    private static Visibility Vis(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    // ── the app's look ──

    private bool _wearing;
    private SourceKind? _worn;

    /// <summary>Gives the window the look of <paramref name="kind"/>, or rpm's own look for the list of
    /// apps (null). The run redraws often, so a look already worn is not made again.</summary>
    private void Wear(SourceKind? kind)
    {
        if (_wearing && _worn == kind)
            return;
        _wearing = true;
        _worn = kind;

        if (kind is not { } app)
        {
            Shell.HeaderMark = null;
            Shell.HeaderTint = null;
            Shell.TitleGlyph = "\uf0ec";
            Shell.Title = Loc.Get("Migration_Title");
            Shell.Subtitle = Loc.Get("Migration_NothingChanged");
            ShowWho("", "");
            return;
        }

        var look = MigrationLook.Of(app);
        _accent.Color = look.Accent;
        _selected.Color = look.Selected;
        var head = new LinearGradientBrush { StartPoint = new Point(0, 0.5), EndPoint = new Point(1, 0.5) };
        foreach (var stop in look.Head)
            head.GradientStops.Add(new GradientStop { Color = stop.Colour, Offset = stop.Offset });
        Shell.HeaderTint = head;
        Shell.TitleGlyph = "";
        Shell.Subtitle = "";
        Shell.HeaderMark = Mark(app);
        Shell.Title = Loc.Get(SourceKey(app));
    }

    /// <summary>The two lines at the right of the band: the library file or the server, and what it is.
    /// <paramref name="name"/> is the library's own name, "" before it is read.</summary>
    private void Who(SourceKind kind, string name, IReadOnlyList<string> files)
    {
        var (bold, soft) = kind switch
        {
            SourceKind.MusicBee or SourceKind.ITunes =>
                (Loc.Get("Migration_WhoLibraryFile"), files.Count > 0 ? System.IO.Path.GetFileName(files[0]) : ""),
            SourceKind.PlaylistFiles => files.Count == 0
                ? ("", "")
                : (files.Count == 1 ? Loc.Get("Migration_WhoPlaylistFilesOne") : Loc.Format("Migration_WhoPlaylistFiles", Count(files.Count)),
                   string.Join(", ", files.Select(f => System.IO.Path.GetExtension(f).ToLowerInvariant()).Where(e => e.Length > 0).Distinct())),
            SourceKind.IBroadcast => (Loc.Get("Migration_WhoYourLibrary"), Loc.Get("Migration_SourceIBroadcast")),
            _ => name.Length > 0
                ? (name, Loc.Format("Migration_WhoServer", Loc.Get(SourceKey(kind))))
                : (Loc.Format("Migration_WhoServer", Loc.Get(SourceKey(kind))), ""),
        };
        ShowWho(bold, soft);
    }

    private void ShowWho(string bold, string soft)
    {
        WhoText.Text = bold;
        WhoSoftText.Text = soft;
        WhoSoftText.Visibility = Vis(soft.Length > 0);
    }

    /// <summary>The app's logo, made from its template in BrandMarks.xaml; it fills the box it is put in.
    /// Playlist files have no app, so theirs is the list icon on the accent.</summary>
    private FrameworkElement Mark(SourceKind kind)
    {
        if (MigrationLook.Of(kind).Mark is { } key && BrandTemplate(key) is { } template && template.LoadContent() is FrameworkElement logo)
            return logo;
        // The same mark as on the playlist tile in the markup; change both.
        var square = new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(10),
            Child = new FontIcon
            {
                Style = (Style)Application.Current.Resources["FaIcon"],
                Glyph = "\uf15c",
                FontSize = 20,
                Foreground = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xF6, 0xE8)),
            },
        };
        var fill = new LinearGradientBrush { StartPoint = new Point(0.3, 0), EndPoint = new Point(0.7, 1) };
        fill.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0xE6, 0xA2, 0x59), Offset = 0 });
        fill.GradientStops.Add(new GradientStop { Color = Color.FromArgb(0xFF, 0xB8, 0x6A, 0x24), Offset = 1 });
        square.Background = fill;
        return new Viewbox { Child = square };
    }

    /// <summary>A template from the dialog's resources or the dictionaries merged into them.</summary>
    private DataTemplate? BrandTemplate(string key)
    {
        if (Resources.TryGetValue(key, out var found) && found is DataTemplate own)
            return own;
        foreach (var merged in Resources.MergedDictionaries)
            if (merged.TryGetValue(key, out var item) && item is DataTemplate template)
                return template;
        return null;
    }

    // ── the list of apps ──

    private void ShowApps()
    {
        _signingInAgain = false;
        Wear(null);
        ContinuePanel.Children.Clear();
        foreach (var open in _service.Unfinished())
            ContinuePanel.Children.Add(ResumeCard(open));
        ContinuePanel.Visibility = Vis(ContinuePanel.Children.Count > 0);
        Show(Face.Apps);
    }

    /// <summary>An import that did not finish: the app's logo, how far it got, and Forget and Continue.</summary>
    private Border ResumeCard(MigrationSummary open)
    {
        var counts = open.Counts;
        var done = counts.Imported + counts.AlreadyInRpm + counts.NotImported;

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock
        {
            Text = Loc.Format("Migration_ContinueImport", Label(open.Kind, open.Name)),
            FontSize = 13.5,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        text.Children.Add(Line(Loc.Format("Migration_TracksOf", Count(done), Count(counts.Found)), 12, Faint));
        var bar = Meter(counts.Found > 0 ? (double)done / counts.Found : 0, 4);
        bar.Width = 180;
        bar.HorizontalAlignment = HorizontalAlignment.Left;
        bar.Margin = new Thickness(0, 5, 0, 0);
        text.Children.Add(bar);

        var forget = new Button
        {
            Content = Loc.Get("Migration_Forget"),
            Style = (Style)Application.Current.Resources["GlassButtonStyle"],
            Tag = open,
            VerticalAlignment = VerticalAlignment.Center,
        };
        ToolTipService.SetToolTip(forget, Loc.Get("Migration_ForgetHint"));
        forget.Click += Forget_Click;
        var go = new RPM.Desktop.Presentation.Controls.RpmPrimaryButton
        {
            Content = new TextBlock { Text = Loc.Get("Migration_Continue"), VerticalAlignment = VerticalAlignment.Center },
            Tag = open,
            VerticalAlignment = VerticalAlignment.Center,
        };
        go.Click += Continue_Click;

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var logo = Mark(open.Kind);
        logo.Width = logo.Height = 36;
        row.Children.Add(logo);
        Place(row, text, 1);
        Place(row, forget, 2);
        Place(row, go, 3);

        return new Border
        {
            Padding = new Thickness(12, 10, 12, 10),
            CornerRadius = new CornerRadius(10),
            Background = new SolidColorBrush(Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            Child = row,
        };
    }

    private void Forget_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: MigrationSummary open })
            return;
        _service.Forget(open);
        ShowApps();
    }

    private void App_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag } && Enum.TryParse<SourceKind>(tag, out var kind))
            ShowConnect(kind);
    }

    private void ShowConnect(SourceKind kind)
    {
        _kind = kind;
        _connection = null;
        Wear(kind);
        Who(kind, "", []);
        FilePanel.Visibility = Vis(kind is SourceKind.MusicBee or SourceKind.ITunes or SourceKind.PlaylistFiles);
        ServerPanel.Visibility = Vis(kind is SourceKind.Jellyfin or SourceKind.Navidrome);
        PlexPanel.Visibility = Vis(kind == SourceKind.Plex);
        IBroadcastPanel.Visibility = Vis(kind == SourceKind.IBroadcast);
        _ibroadcastCode = null;
        IBroadcastSignInButton.Content = Loc.Get("Migration_IBroadcastSignIn");
        QuickConnectButton.Visibility = Vis(kind == SourceKind.Jellyfin);
        PlexServerLabel.Visibility = PlexServerBox.Visibility = Visibility.Collapsed;
        ConnectNote.Visibility = ConnectError.Visibility = Visibility.Collapsed;
        ChosenText.Text = "";

        FileHow.Text = Loc.Get(kind switch
        {
            SourceKind.MusicBee => "Migration_HowMusicBee",
            SourceKind.ITunes => "Migration_HowITunes",
            _ => "Migration_HowPlaylistFiles",
        });
        ChooseFileButton.Content = Loc.Get(kind == SourceKind.PlaylistFiles ? "Migration_ChoosePlaylists" : "Migration_ChooseFile");

        Show(Face.Connect);
        if (kind is SourceKind.Jellyfin or SourceKind.Navidrome)
        {
            Primary("Migration_SignIn");
            _ = FindServersAsync(kind);
        }
    }

    private CancellationTokenSource? _finding;

    /// <summary>Looks for servers of this kind on the network and shows them in the row above the address
    /// box: the turning record while it looks, then the servers found as buttons, or a line saying none
    /// were found. The row keeps its height, so nothing moves.</summary>
    private async Task FindServersAsync(SourceKind kind)
    {
        _finding?.Cancel();
        var finding = _finding = new CancellationTokenSource();
        FoundPanel.Children.Clear();
        FoundPanel.Visibility = Visibility.Collapsed;
        FoundPanel.Opacity = 0;
        FindingRow.Visibility = Visibility.Visible;
        FindingRow.Opacity = 1;
        FindingSpinner.Visibility = Visibility.Visible;
        FindingSpinner.Spinning = true;
        FoundLabel.Text = Loc.Get("Migration_Searching");

        IReadOnlyList<FoundServer> found;
        try
        {
            found = await _service.FindServersAsync(kind, finding.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        finally
        {
            FindingSpinner.Spinning = false;
        }
        // The person may have gone to another app or face while the answers came in.
        if (finding.IsCancellationRequested || _face != Face.Connect || _kind != kind)
            return;

        FindingSpinner.Visibility = Visibility.Collapsed;
        if (found.Count == 0)
        {
            FoundLabel.Text = Loc.Get("Migration_NoServersFound");
            return;
        }

        FoundPanel.Children.Add(new TextBlock
        {
            Text = Loc.Get("Migration_FoundServers"),
            Style = (Style)Resources["QuietLineStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        });
        foreach (var server in found)
        {
            var button = new Button
            {
                Content = Loc.Format("Migration_FoundServer", server.Name, server.Address.GetLeftPart(UriPartial.Authority)),
                Style = (Style)Application.Current.Resources["GlassButtonStyle"],
                Tag = server,
            };
            button.Click += FoundServer_Click;
            FoundPanel.Children.Add(button);
        }
        // The servers fade in over the searching line, in the same place.
        FindingRow.Visibility = Visibility.Collapsed;
        FoundPanel.Visibility = Visibility.Visible;
        Fade(FoundPanel);
    }

    private static void Fade(UIElement element)
    {
        var fade = new DoubleAnimation
        {
            From = 0,
            To = 1,
            Duration = new Duration(TimeSpan.FromMilliseconds(180)),
        };
        var story = new Storyboard();
        Storyboard.SetTarget(fade, element);
        Storyboard.SetTargetProperty(fade, "Opacity");
        story.Children.Add(fade);
        story.Completed += (_, _) => element.Opacity = 1;
        story.Begin();
    }

    private void FoundServer_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: FoundServer server })
            return;
        AddressBox.Text = server.Address.GetLeftPart(UriPartial.Authority);
        UserBox.Focus(FocusState.Programmatic);
    }

    // ── connect ──

    private async void ChooseFile_Click(object sender, RoutedEventArgs e)
    {
        var playlists = _kind == SourceKind.PlaylistFiles;
        var files = await _picker.PickFilesAsync(playlists ? [".m3u", ".m3u8", ".pls"] : [".xml"], multiple: playlists);
        if (files.Count == 0)
            return;
        ChosenText.Text = files.Count == 1 ? files[0] : string.Join(", ", files.Select(System.IO.Path.GetFileName));
        Who(_kind, "", files);
        await ReadAsync(new MigrationConnection(_kind, files));
    }

    private async void QuickConnect_Click(object sender, RoutedEventArgs e)
    {
        if (ServerAddress() is not { } server)
            return;
        Cancel();
        var ct = _work!.Token;
        try
        {
            using var http = MigrationService.HttpFor(server);
            var (code, secret) = await JellyfinSignIn.StartQuickConnectAsync(http, server, ct);
            Note(Loc.Format("Migration_QuickConnectCode", code));
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), ct);
                if (await JellyfinSignIn.FinishQuickConnectAsync(http, server, secret, ct) is { } session)
                {
                    await ReadAsync(new MigrationConnection(SourceKind.Jellyfin, [], Jellyfin: session));
                    return;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
    }

    private async void PlexSignIn_Click(object sender, RoutedEventArgs e)
    {
        Cancel();
        var ct = _work!.Token;
        try
        {
            using var http = MigrationService.PlexTv();
            var clientId = _service.PlexClientId;
            var pin = await PlexSignIn.StartAsync(http, clientId, ct);
            await Windows.System.Launcher.LaunchUriAsync(pin.AuthPage);
            Note(Loc.Get("Migration_PlexWaiting"));

            string? token = null;
            while (token is null)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
                token = await PlexSignIn.FinishAsync(http, clientId, pin, ct);
            }
            _plexServers = await PlexSignIn.ServersAsync(http, clientId, token, ct);
            if (_plexServers.Count == 0)
            {
                Error(Loc.Get("Migration_PlexNoServer"));
                return;
            }
            ConnectNote.Visibility = Visibility.Collapsed;
            if (_plexServers.Count == 1)
            {
                await ConnectPlexAsync(_plexServers[0], ct);
                return;
            }
            // Names only: a list of records would be bound by reflection, which the published (AOT) build
            // cannot do. The index maps back to the server.
            PlexServerBox.ItemsSource = _plexServers.Select(s => s.Name).ToList();
            PlexServerBox.SelectedIndex = 0;
            PlexServerLabel.Visibility = PlexServerBox.Visibility = Visibility.Visible;
            Primary("Migration_Continue");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Error(ex); }
    }

    private IBroadcastCode? _ibroadcastCode;

    /// <summary>Signs in to iBroadcast with a device code: opens iBroadcast's page with the code filled in,
    /// shows the code, and asks at the server's interval whether it was approved. A code that runs out is
    /// replaced by a new one without opening the browser again; while a code waits, the button opens its
    /// page again.</summary>
    private async void IBroadcastSignIn_Click(object sender, RoutedEventArgs e)
    {
        if (_ibroadcastCode is { } waiting && waiting.ExpiresAt > DateTimeOffset.UtcNow)
        {
            await Windows.System.Launcher.LaunchUriAsync(waiting.Page);
            return;
        }

        Cancel();
        var ct = _work!.Token;
        try
        {
            using var http = MigrationService.IBroadcastHttp();
            var code = await IBroadcastSignIn.StartAsync(http, ct);
            ShowIBroadcastCode(code);
            await Windows.System.Launcher.LaunchUriAsync(code.Page);
            while (true)
            {
                await Task.Delay(code.Interval, ct);
                switch (await IBroadcastSignIn.PollAsync(http, code, ct))
                {
                    case IBroadcastPoll.Pending pending:
                        code = pending.Code;
                        break;
                    case IBroadcastPoll.Expired:
                        code = await IBroadcastSignIn.StartAsync(http, ct);
                        ShowIBroadcastCode(code);
                        break;
                    case IBroadcastPoll.Approved approved:
                        _ibroadcastCode = null;
                        IBroadcastSignInButton.Content = Loc.Get("Migration_IBroadcastSignIn");
                        ConnectNote.Visibility = Visibility.Collapsed;
                        await ReadAsync(await _service.IBroadcastConnectionAsync(approved.Grant, ct));
                        return;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _ibroadcastCode = null;
            IBroadcastSignInButton.Content = Loc.Get("Migration_IBroadcastSignIn");
            Error(ex);
        }
    }

    private void ShowIBroadcastCode(IBroadcastCode code)
    {
        _ibroadcastCode = code;
        Note(Loc.Format("Migration_IBroadcastWaiting", code.UserCode));
        IBroadcastSignInButton.Content = Loc.Get("Migration_IBroadcastOpenAgain");
    }

    private async Task ConnectPlexAsync(PlexServerChoice server, CancellationToken ct)
    {
        using var http = MigrationService.PlexTv();
        if (await PlexSignIn.PickConnectionAsync(http, server, ct) is not { } connection)
        {
            Error(Loc.Get("Migration_PlexNoServer"));
            return;
        }
        await ReadAsync(new MigrationConnection(SourceKind.Plex, [], Plex: server, PlexConnection: connection));
    }

    private async Task SignInAsync()
    {
        if (ServerAddress() is not { } server)
            return;
        Cancel();
        var ct = _work!.Token;
        // The reading face with its turning record from the first moment: a server far away can take a
        // while to answer, and a button that only greys out says nothing.
        ShowReading(_kind, Loc.Get("Migration_SigningIn"), null);
        try
        {
            using var http = MigrationService.HttpFor(server);
            MigrationConnection connection;
            if (_kind == SourceKind.Jellyfin)
            {
                var session = await JellyfinSignIn.WithPasswordAsync(http, server, UserBox.Text.Trim(), PasswordBox.Password, ct);
                connection = new MigrationConnection(SourceKind.Jellyfin, [], Jellyfin: session);
            }
            else
            {
                var login = new SubsonicLogin(server, UserBox.Text.Trim(), PasswordBox.Password);
                await SubsonicCheck.CheckAsync(http, login, ct);
                connection = new MigrationConnection(SourceKind.Navidrome, [], Subsonic: login);
            }
            await ReadAsync(connection);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            // Back to the filled-in form, with the reason; the servers found stay listed.
            Show(Face.Connect);
            Primary("Migration_SignIn");
            Error(ex);
        }
    }

    private Uri? ServerAddress()
    {
        var text = AddressBox.Text.Trim();
        if (text.Length > 0 && !text.Contains("://", StringComparison.Ordinal))
            text = "http://" + text;
        if (Uri.TryCreate(text, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
            return uri;
        Error(Loc.Get("Migration_ServerUnreachable"));
        return null;
    }

    private void Note(string text)
    {
        ConnectNote.Text = text;
        ConnectNote.Visibility = Visibility.Visible;
        ConnectError.Visibility = Visibility.Collapsed;
    }

    private void Error(string text)
    {
        ConnectError.Text = text;
        ConnectError.Visibility = Visibility.Visible;
    }

    private void Error(Exception ex) => Error(Loc.Get(ex switch
    {
        MediaServerSignInFailed or MediaServerSignInExpired => "Migration_SignInFailed",
        FormatException or System.Xml.XmlException => "Migration_FileUnreadable",
        HttpRequestException { StatusCode: HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden } => "Migration_SignInFailed",
        _ when _kind is SourceKind.MusicBee or SourceKind.ITunes or SourceKind.PlaylistFiles => "Migration_FileUnreadable",
        _ => "Migration_ServerUnreachable",
    }));

    // ── read, summary, start ──

    /// <summary>The reading face: the app's logo on a turning record, the tracks found so far (none while
    /// signing in), and what is happening.</summary>
    private void ShowReading(SourceKind kind, string caption, int? found)
    {
        Wear(kind);
        ReadingMark.Content = Mark(kind);
        ReadingCaption.Text = caption;
        FoundCount.Text = found is { } n ? Count(n) : "";
        FoundCount.Visibility = Vis(found is not null);
        Show(Face.Reading);
    }

    private Progress<int> Found() => new(n => FoundCount.Text = Count(n));

    private async Task ReadAsync(MigrationConnection connection)
    {
        Cancel();
        var ct = _work!.Token;
        _connection = connection;
        ShowReading(connection.Kind, Loc.Get("Migration_TracksFound"), 0);
        try
        {
            _library = await _service.ReadAsync(connection, Found(), ct);
            var library = _library;
            if (_signingInAgain && _service.Current is { } stopped && stopped.Kind == library.Kind && stopped.LibraryId == library.LibraryId)
            {
                _signingInAgain = false;
                if (_service.Start(library, connection, _service.LastDestination, _service.CurrentLabel, ImportStart.Continue))
                    ShowRun();
                return;
            }
            (_estimate, _facts, _hereShare) = await Task.Run(
                () => (_service.Estimate(library), LibraryFacts.Of(library), FilesOnThisComputer.Share(library)), ct);
            _keep = _service.KeepsFilesByDefault;
            _tagKept = _service.TagsKeptFilesByDefault;
            await ShowSummaryAsync();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowConnect(connection.Kind);
            Error(ex);
        }
    }

    private async Task ShowSummaryAsync()
    {
        if (_library is not { } library || _estimate is not { } estimate || _facts is not { } facts)
            return;

        Wear(library.Kind);
        Who(library.Kind, library.Name, _connection?.Files ?? []);
        RenderHero(facts);
        RenderAlong(facts);
        RenderArtists(facts);
        RenderPlaylists(facts, library);
        RenderDecades(facts);

        SummaryAlready.Text = Loc.Format("Migration_SummaryAlready", Count(estimate.AboutAlreadyInRpm));
        SummaryAlready.Visibility = Vis(estimate.AboutAlreadyInRpm > 0);
        SummarySkipped.Text = Loc.Format(library.Kind == SourceKind.IBroadcast ? "Migration_SummarySkippedIBroadcast" : "Migration_SummarySkipped",
            Count(library.Skipped.Count));
        SummarySkipped.Visibility = Vis(library.Skipped.Count > 0);
        // Each library counts its plays on its own, so plays two libraries share are counted twice.
        var others = _service.OtherImportsFor(library);
        SummaryOthers.Text = Loc.Format("Migration_SummaryOtherImports", string.Join(", ", others));
        SummaryOthers.Visibility = Vis(others.Count > 0);
        SummaryIBroadcastFree.Visibility = Vis(_connection?.IBroadcast is { Premium: false });
        SummaryIBroadcastNotCarried.Visibility = Vis(library.Kind == SourceKind.IBroadcast);

        WherePanel.Visibility = Vis(IsServer(library.Kind));
        ToCloud.IsEnabled = _service.CloudReady;

        // An earlier import of this library that did not finish: the person chooses to continue it, with
        // its own destination, or to start over.
        var unfinished = _service.UnfinishedFor(library);
        if (unfinished is not null)
        {
            var counts = unfinished.Counts();
            UnfinishedText.Text = Loc.Format("Migration_UnfinishedNote",
                Count(counts.Imported + counts.AlreadyInRpm + counts.NotImported), Count(counts.Found));
            _toCloud = unfinished.Destination == MigrationDestination.CloudOnly;
            _keep = unfinished.Destination is MigrationDestination.KeepWhereTheyAre or MigrationDestination.KeepWhereTheyAreUntagged;
            if (_keep)
                _tagKept = unfinished.Destination == MigrationDestination.KeepWhereTheyAre;
        }
        UnfinishedText.Visibility = Vis(unfinished is not null);
        if (!_service.CloudReady)
            _toCloud = false;
        PaintWhere();

        Show(Face.Summary);
        await RenderSpaceAsync();
    }

    /// <summary>The size of the library in big numbers. A number that would be zero is left out.</summary>
    private void RenderHero(LibraryFacts facts)
    {
        var cells = new List<(string Value, string Caption)>();
        if (facts.Tracks > 0)
            cells.Add((Count(facts.Tracks), Loc.Get("Migration_StatTracks")));
        if (facts.Albums > 0)
            cells.Add((Count(facts.Albums), Loc.Get("Migration_StatAlbums")));
        if (facts.Artists > 0)
            cells.Add((Count(facts.Artists), Loc.Get("Migration_StatArtists")));
        if (facts.Seconds >= 3600)
            cells.Add((Count((long)Math.Round(facts.Seconds / 3600)), Loc.Get("Migration_StatHours")));
        else if (facts.Seconds >= 60)
            cells.Add((Count((long)Math.Round(facts.Seconds / 60)), Loc.Get("Migration_StatMinutes")));
        if (facts.Bytes > 0)
            cells.Add((Size(facts.Bytes), string.Join(", ", facts.Formats)));

        HeroGrid.Children.Clear();
        HeroGrid.ColumnDefinitions.Clear();
        for (var i = 0; i < cells.Count; i++)
        {
            HeroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cell = new StackPanel { Padding = new Thickness(14, 0, 14, 0) };
            cell.Children.Add(new TextBlock
            {
                Text = cells[i].Value,
                FontSize = 28,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(i == 0 ? Colors.White : Text),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            cell.Children.Add(Line(cells[i].Caption, 11.5, Faint));
            var frame = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
                BorderThickness = new Thickness(i == 0 ? 0 : 1, 0, 0, 0),
                Child = cell,
            };
            Place(HeroGrid, frame, i);
        }
        HeroCard.Visibility = Vis(cells.Count > 0);
    }

    /// <summary>What comes along with the tracks, two to a row, with an icon each. Only what the library
    /// holds is listed.</summary>
    private void RenderAlong(LibraryFacts facts)
    {
        var items = new List<(string Glyph, string Value, string Label)>();
        if (facts.Rated > 0)
            items.Add(("\uf005", Count(facts.Rated), Loc.Get("Migration_StatRatings")));
        if (facts.Favourites > 0)
            items.Add(("\uf004", Count(facts.Favourites), Loc.Get("Migration_StatFavourites")));
        if (facts.Plays > 0)
            items.Add(("\uf04b", Count(facts.Plays), Loc.Get("Migration_StatPlays")));
        if (facts.LastPlayed > 0)
            items.Add(("\uf017", Count(facts.LastPlayed), Loc.Get("Migration_StatLastPlayed")));
        if (facts.Playlists > 0)
            items.Add(("\uf03a", Count(facts.Playlists), Loc.Get("Migration_StatPlaylists")));
        if (facts.Added > 0)
            items.Add(("\uf067", Count(facts.Added), Loc.Get("Migration_StatAdded")));

        AlongGrid.Children.Clear();
        AlongGrid.RowDefinitions.Clear();
        for (var i = 0; i < items.Count; i++)
        {
            if (i % 2 == 0)
                AlongGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var item = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            item.Children.Add(new FontIcon
            {
                Style = (Style)Application.Current.Resources["FaIcon"],
                Glyph = items[i].Glyph,
                FontSize = 11,
                Width = 16,
                Foreground = new SolidColorBrush(Faint),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var words = new TextBlock { FontSize = 12.5, Foreground = new SolidColorBrush(Soft), TextTrimming = TextTrimming.CharacterEllipsis };
            words.Inlines.Add(new Run { Text = items[i].Value, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Text) });
            words.Inlines.Add(new Run { Text = "  " + items[i].Label });
            item.Children.Add(words);
            Grid.SetRow(item, i / 2);
            Place(AlongGrid, item, i % 2);
        }
        AlongCard.Visibility = Vis(items.Count > 0);
    }

    /// <summary>The artists played most, or with the most tracks when the library has no plays, with a
    /// bar each against the first.</summary>
    private void RenderArtists(LibraryFacts facts)
    {
        ArtistsPanel.Children.Clear();
        ArtistsKicker.Text = Kicker(facts.TopByPlays ? "Migration_MostPlayed" : "Migration_MostTracks");
        var top = facts.TopArtists;
        ArtistsCard.Visibility = Vis(top.Count > 0);
        if (top.Count == 0)
            return;

        double ValueOf(ArtistTally a) => facts.TopByPlays ? a.Plays : a.Tracks;
        var most = Math.Max(1, top.Max(ValueOf));
        for (var i = 0; i < top.Count; i++)
        {
            var row = new Grid { Height = 30, ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
            var name = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            name.Children.Add(new TextBlock { Text = top[i].Name, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
            var bar = Meter(ValueOf(top[i]) / most, 3, track: false);
            bar.Margin = new Thickness(0, 3, 0, 0);
            name.Children.Add(bar);
            Grow(bar, vertical: false, delayMs: i * 80);
            row.Children.Add(name);
            var number = Line(Count((long)ValueOf(top[i])), 11, Faint);
            number.TextAlignment = TextAlignment.Right;
            number.VerticalAlignment = VerticalAlignment.Center;
            Place(row, number, 1);
            ArtistsPanel.Children.Add(row);
        }
    }

    /// <summary>The playlists in their folders, folders open, up to <see cref="PlaylistRowsShown"/> rows;
    /// the playlists past that are counted.</summary>
    private void RenderPlaylists(LibraryFacts facts, SourceLibrary library)
    {
        PlaylistsPanel.Children.Clear();
        PlaylistsCard.Visibility = Vis(facts.Playlists > 0);
        if (facts.Playlists == 0)
            return;

        var listed = 0;
        void Walk(PlaylistFolder folder, int depth)
        {
            foreach (var inner in folder.Folders)
            {
                if (PlaylistsPanel.Children.Count >= PlaylistRowsShown)
                    return;
                var count = inner.Count == 1 ? Loc.Get("Migration_SummaryPlaylistsOne") : Loc.Format("Migration_SummaryPlaylists", Count(inner.Count));
                PlaylistsPanel.Children.Add(PlaylistRow("\uf07c", inner.Name, bold: true, smart: false, count, depth));
                Walk(inner, depth + 1);
            }
            foreach (var playlist in folder.Playlists)
            {
                if (PlaylistsPanel.Children.Count >= PlaylistRowsShown)
                    return;
                PlaylistsPanel.Children.Add(PlaylistRow(playlist.Smart ? "\uf0d0" : "\uf03a", playlist.Name, bold: false, playlist.Smart,
                    Count(playlist.TrackIds.Count), depth));
                listed++;
            }
        }
        Walk(facts.PlaylistFolders, 0);

        var more = facts.Playlists - listed;
        PlaylistsMore.Text = Loc.Format("Migration_ReportMore", Count(more));
        PlaylistsMore.Visibility = Vis(more > 0);
        SmartNote.Visibility = Vis(library.Playlists.Any(p => p.Smart));
    }

    private Grid PlaylistRow(string glyph, string name, bool bold, bool smart, string count, int depth)
    {
        var row = new Grid
        {
            Height = 26,
            ColumnSpacing = 8,
            Padding = new Thickness(6 + depth * 20, 0, 6, 0),
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(PlaylistsPanel.Children.Count % 2 == 0 ? Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF) : Colors.Transparent),
        };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(Glyph(glyph, 11, Faint));
        var label = new TextBlock
        {
            Text = name,
            FontSize = 12.5,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Place(row, label, 1);
        if (smart)
            Place(row, Chip(Loc.Get("Migration_Smart")), 2);
        var number = Line(count, 11, Faint);
        number.VerticalAlignment = VerticalAlignment.Center;
        Place(row, number, 3);
        return row;
    }

    /// <summary>A column for each decade from the first to the last with music, as tall as its share of
    /// the busiest one.</summary>
    private void RenderDecades(LibraryFacts facts)
    {
        DecadesGrid.Children.Clear();
        DecadesGrid.ColumnDefinitions.Clear();
        var decades = facts.Decades;
        DecadesCard.Visibility = Vis(decades.Count > 0);
        if (decades.Count == 0)
            return;

        const double tallest = 62;
        var most = Math.Max(1, decades.Max(d => d.Tracks));
        for (var i = 0; i < decades.Count; i++)
        {
            DecadesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var cell = new Grid { RowSpacing = 4 };
            cell.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            cell.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var bar = new Border
            {
                Height = tallest * decades[i].Tracks / most,
                VerticalAlignment = VerticalAlignment.Bottom,
                CornerRadius = new CornerRadius(3, 3, 0, 0),
                Background = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
            };
            cell.Children.Add(bar);
            Grow(bar, vertical: true, delayMs: i * 50);
            var label = Line(Loc.Format("Migration_Decade", (decades[i].Decade % 100).ToString("00", CultureInfo.InvariantCulture)), 10.5, Faint);
            label.HorizontalAlignment = HorizontalAlignment.Center;
            Grid.SetRow(label, 1);
            cell.Children.Add(label);
            Place(DecadesGrid, cell, i);
        }
    }

    private async void Where_Click(object sender, RoutedEventArgs e)
    {
        _toCloud = ReferenceEquals(sender, ToCloud) && ToCloud.IsEnabled;
        PaintWhere();
        if (_face == Face.Summary)
            await RenderSpaceAsync();
    }

    private async void Files_Click(object sender, RoutedEventArgs e)
    {
        _keep = ReferenceEquals(sender, KeepFiles);
        PaintWhere();
        if (_face == Face.Summary)
            await RenderSpaceAsync();
    }

    /// <summary>The chosen place to import to, and the chosen way to file, have the app's accent behind
    /// them; the hints say what they mean.</summary>
    private void PaintWhere()
    {
        var none = new SolidColorBrush(Colors.Transparent);
        ToComputer.Background = _toCloud ? none : _selected;
        ToComputer.Foreground = new SolidColorBrush(_toCloud ? Soft : Colors.White);
        ToCloud.Background = _toCloud ? _selected : none;
        ToCloud.Foreground = new SolidColorBrush(_toCloud ? Colors.White : Soft);
        // To this computer, the files row says where the files go, so the hint here is left out.
        var filesOffered = _hereShare > 0 && !ToCloudOnly;
        WhereHint.Text = !_service.CloudReady ? Loc.Get("Migration_CloudSignInNeeded")
            : _toCloud ? Loc.Get("Migration_ToCloudHint")
            : filesOffered ? ""
            : Loc.Get("Migration_ToThisComputerHint");

        FilesPanel.Visibility = Vis(filesOffered);
        CopyFiles.Background = Keeping ? none : _selected;
        CopyFiles.Foreground = new SolidColorBrush(Keeping ? Soft : Colors.White);
        KeepFiles.Background = Keeping ? _selected : none;
        KeepFiles.Foreground = new SolidColorBrush(Keeping ? Colors.White : Soft);
        FilesHint.Text = Loc.Get(!Keeping ? "Migration_FilesCopyHint"
            : _library is { } library && IsServer(library.Kind) ? "Migration_FilesKeepServerHint"
            : "Migration_FilesKeepHint");
        if (_library is { } shown)
            SummaryKeeps.Text = Keeps(shown, Destination);
    }

    private bool ToCloudOnly => _toCloud && ToCloud.IsEnabled;

    /// <summary>The files are kept where they are: chosen, offered, and not a cloud-only import.</summary>
    private bool Keeping => _keep && _hereShare > 0 && !ToCloudOnly;

    private MigrationDestination Destination =>
        ToCloudOnly ? MigrationDestination.CloudOnly
        : !Keeping ? MigrationDestination.ThisComputer
        : _tagKept ? MigrationDestination.KeepWhereTheyAre
        : MigrationDestination.KeepWhereTheyAreUntagged;

    /// <summary>About how many bytes the import writes to this computer's disk. A kept file takes none. A
    /// media server's file that this computer cannot open where it is is still downloaded, so for a server
    /// the share that is not here counts.</summary>
    private long BytesOnDisk(Estimate estimate) =>
        !Keeping ? estimate.AboutBytesNeeded
        : _library is { } library && IsServer(library.Kind) ? (long)(estimate.AboutBytesNeeded * (1 - _hereShare))
        : 0;

    private async Task RenderSpaceAsync()
    {
        if (_estimate is not { } estimate)
            return;
        var needed = estimate.AboutBytesNeeded;
        var startable = true;
        SpaceText.Style = (Style)Resources["QuietLineStyle"];

        if (!ToCloudOnly)
        {
            var onDisk = BytesOnDisk(estimate);
            if (onDisk > 0 && _service.FreeDiskBytes() is { } free)
            {
                startable = free >= onDisk;
                SpaceText.Text = Loc.Format(startable ? "Migration_SpaceDisk" : "Migration_SpaceDiskShort",
                    Size(onDisk), Size(free));
                if (!startable)
                    SpaceText.Style = (Style)Resources["WarnLineStyle"];
            }
            else
            {
                SpaceText.Text = "";
            }
        }
        else
        {
            SpaceText.Text = "";
            if (await _service.CloudSpaceAsync(CancellationToken.None) is { Unlimited: false } space)
            {
                var free = Math.Max(0, space.Quota - space.Used);
                SpaceText.Text = Loc.Format(free >= needed ? "Migration_SpaceCloud" : "Migration_SpaceCloudShort",
                    Size(needed), Size(free));
            }
        }
        SpaceText.TextAlignment = SummaryAlready.Visibility == Visibility.Visible ? TextAlignment.Right : TextAlignment.Left;
        SpaceCard.Visibility = Vis(SummaryAlready.Visibility == Visibility.Visible || SpaceText.Text.Length > 0
            || WherePanel.Visibility == Visibility.Visible || FilesPanel.Visibility == Visibility.Visible);
        var unfinished = _library is { } shown && _service.UnfinishedFor(shown) is not null;
        Primary(unfinished ? "Migration_ContinueStopped" : "Migration_Start", startable);
        StartOverButton.Visibility = Vis(unfinished);
        StartOverButton.IsEnabled = startable;
    }

    private void Start(ImportStart how)
    {
        if (_library is not { } library || _connection is not { } connection)
            return;
        if (_service.Start(library, connection, Destination, Label(library.Kind, library.Name), how))
            ShowRun();
    }

    private void StartOver_Click(object sender, RoutedEventArgs e) => Start(ImportStart.StartOver);

    private async void Continue_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: MigrationSummary open })
            return;
        if (_service.SavedConnection(open) is not { } connection)
        {
            ShowConnect(open.Kind);
            return;
        }

        Cancel();
        var ct = _work!.Token;
        _kind = open.Kind;
        ShowReading(open.Kind, Loc.Get("Migration_TracksFound"), 0);
        try
        {
            var library = await _service.ReadAsync(connection, Found(), ct);
            if (_service.Start(library, connection, open.Destination, Label(library.Kind, library.Name), ImportStart.Continue))
                ShowRun();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowConnect(open.Kind);
            Error(ex);
        }
    }

    // ── the run ──

    // At most one redraw waits on the UI thread. A fast import reports after every track; the redraw reads
    // the service's latest state when it runs, so the reports in between are not needed.
    private int _redrawQueued;

    private void OnServiceChanged(object? sender, EventArgs e)
    {
        if (Interlocked.Exchange(ref _redrawQueued, 1) == 1)
            return;
        if (!_dispatcher.TryEnqueue(Redraw))
            Interlocked.Exchange(ref _redrawQueued, 0);
    }

    private void Redraw()
    {
        Interlocked.Exchange(ref _redrawQueued, 0);
        if (_face is Face.Progress or Face.Report)
            ShowRun();
    }

    private void ShowRun()
    {
        if (_service.LastEnd == RunEnd.Finished && _service.LastReport is { } report)
        {
            ShowReport(report);
            return;
        }

        Show(Face.Progress);
        var p = _service.Progress;
        var library = _service.Current;
        if (library is not null)
        {
            Wear(library.Kind);
            Who(library.Kind, library.Name, _service.LastConnection?.Files ?? []);
        }
        Steps(p?.Stage);
        RenderNow(p);
        FillWall();

        if (p is not null)
        {
            var done = p.Counts.Imported + p.Counts.AlreadyInRpm + p.Counts.NotImported;
            var part = p.BytesTotal > 0 ? (double)p.BytesDone / p.BytesTotal : p.Total > 0 ? (double)done / p.Total : 0;
            part = Math.Clamp(part, 0, 1);
            RunBarDone.Width = new GridLength(part, GridUnitType.Star);
            RunBarLeft.Width = new GridLength(1 - part, GridUnitType.Star);
            ProgressTracks.Text = Loc.Format("Migration_TracksOf", Count(done), Count(p.Total));
            ProgressSize.Text = Loc.Format("Migration_SizeOf", Size(p.BytesDone), Size(p.BytesTotal));
            ProgressSize.Visibility = Vis(p.BytesTotal > 0);
            // An estimate only means something while the import runs.
            ProgressTimeLeft.Text = !_service.IsRunning ? "" : p.TimeLeft switch
            {
                null => "",
                { TotalMinutes: < 1 } => Loc.Get("Migration_ProgressUnderAMinute"),
                { } left => Loc.Format("Migration_ProgressTimeLeft", PaneStats.Duration(left.TotalSeconds)),
            };
            CountPills.Children.Clear();
            if (p.Counts.Imported > 0)
                CountPills.Children.Add(Pill(Loc.Format("Migration_CountImported", Count(p.Counts.Imported)), Done));
            if (p.Counts.AlreadyInRpm > 0)
                CountPills.Children.Add(Pill(Loc.Format("Migration_CountAlready", Count(p.Counts.AlreadyInRpm)), Color.FromArgb(0x80, 0xFF, 0xFF, 0xFF)));
            if (p.Counts.NotImported > 0)
                CountPills.Children.Add(Pill(Loc.Format("Migration_CountNotImported", Count(p.Counts.NotImported)), NotDone));
        }
        ProgressKeeps.Text = library is null ? "" : Keeps(library, _service.LastDestination);

        var stopped = _service.LastEnd;
        ProgressStopped.Visibility = Vis(stopped is not null && stopped != RunEnd.Finished);
        ProgressStopped.Text = Loc.Get(stopped switch
        {
            RunEnd.SignInExpired => "Migration_StoppedSignIn",
            RunEnd.DiskFull => "Migration_StoppedDiskFull",
            RunEnd.CloudFull => "Migration_StoppedCloudFull",
            RunEnd.CloudOff => "Migration_StoppedCloudOff",
            RunEnd.Failed => "Migration_StoppedError",
            _ => "Migration_Paused",
        });
        if (!_service.IsRunning && stopped is not null)
            Primary("Migration_Continue");
    }

    /// <summary>The three steps of an import, the current one in the app's accent. Reading the library
    /// and waiting for the connection come before the tracks, and are said beside the steps.</summary>
    private void Steps(MigrationStage? stage)
    {
        void Step(Border step, bool on)
        {
            step.Background = on ? _selected : new SolidColorBrush(Idle);
            ((TextBlock)step.Child).Foreground = new SolidColorBrush(on ? Text : Faint);
        }
        Step(StepTracks, stage is not (MigrationStage.Playlists or MigrationStage.Finishing));
        Step(StepPlaylists, stage == MigrationStage.Playlists);
        Step(StepFinishing, stage == MigrationStage.Finishing);
        StageNote.Text = stage switch
        {
            MigrationStage.Reading => Loc.Get("Migration_StageReading"),
            MigrationStage.Waiting => Loc.Get("Migration_StageWaiting"),
            _ => "",
        };
    }

    /// <summary>The album being imported: its cover once it is in rpm, its name, and its tracks around the
    /// one being worked on, each with where it is. Between albums (the playlists, the finish) the card
    /// says the step.</summary>
    private void RenderNow(MigrationProgress? p)
    {
        if (p?.Album is not { } album || album.Tracks.Count == 0)
        {
            NowContent.Visibility = Visibility.Collapsed;
            NowStage.Visibility = Visibility.Visible;
            NowStage.Text = Loc.Get(p?.Stage switch
            {
                MigrationStage.Playlists => "Migration_StagePlaylists",
                MigrationStage.Finishing => "Migration_StageFinishing",
                MigrationStage.Waiting => "Migration_StageWaiting",
                _ => "Migration_StageReading",
            });
            return;
        }
        NowContent.Visibility = Visibility.Visible;
        NowStage.Visibility = Visibility.Collapsed;

        NowTitle.Text = album.Title;
        NowArtist.Text = (album.Artist.Length > 0, album.Year > 0) switch
        {
            (true, true) => Loc.Format("Migration_ArtistAndYear", album.Artist, album.Year.ToString(CultureInfo.InvariantCulture)),
            (true, false) => album.Artist,
            (false, true) => album.Year.ToString(CultureInfo.InvariantCulture),
            _ => "",
        };
        var handled = album.Tracks.Count(t => t.State is AlbumTrackState.Done or AlbumTrackState.AlreadyInRpm or AlbumTrackState.NotImported);
        NowTracks.Text = Loc.Format("Migration_TracksOf", Count(handled), Count(album.Tracks.Count));
        NowTracks.Visibility = Vis(album.Tracks.Count > 1);
        // The album has its cover once its first track is in rpm, because the cover is read from there.
        var landed = p.Landed.FirstOrDefault(l => l.Title == album.Title && l.Artist == album.Artist);
        ShowCover(NowCover, landed?.Folder, 96);

        // The rows around the one being worked on, so it stays in view in a long album.
        var working = Math.Max(0, IndexOf(album.Tracks, t => t.State == AlbumTrackState.Working));
        var first = Math.Clamp(working - 3, 0, Math.Max(0, album.Tracks.Count - AlbumRowsShown));
        NowTrackRows.Children.Clear();
        foreach (var track in album.Tracks.Skip(first).Take(AlbumRowsShown))
            NowTrackRows.Children.Add(TrackRow(track));
    }

    private Grid TrackRow(AlbumTrackNow track)
    {
        var (glyph, size, colour) = track.State switch
        {
            AlbumTrackState.Done => ("\uf00c", 10.0, Done),
            AlbumTrackState.AlreadyInRpm => ("\uf00c", 10.0, Soft),
            AlbumTrackState.NotImported => ("\uf00d", 11.0, NotDone),
            AlbumTrackState.Working => ("\uf062", 10.0, Colors.White),
            _ => ("\uf111", 4.0, Faint),
        };
        var row = new Grid { Height = 22, ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        row.Children.Add(Glyph(glyph, size, colour));

        var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock
        {
            Text = track.Title,
            FontSize = 12,
            Foreground = new SolidColorBrush(track.State == AlbumTrackState.Waiting ? Faint : Text),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = 170,
        });
        if (track.State == AlbumTrackState.AlreadyInRpm)
            title.Children.Add(Chip(Loc.Get("Migration_TrackAlready")));
        else if (track.State == AlbumTrackState.NotImported)
            title.Children.Add(Chip(Loc.Get("Migration_ReportNotImported")));
        if (track.State == AlbumTrackState.Working)
        {
            var cell = new Grid { VerticalAlignment = VerticalAlignment.Center };
            cell.Children.Add(title);
            var moving = new ProgressBar
            {
                IsIndeterminate = true,
                Height = 3,
                MinHeight = 3,
                Foreground = new SolidColorBrush(Bar),
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(0, 0, 0, -6),
            };
            cell.Children.Add(moving);
            Place(row, cell, 1);
        }
        else
        {
            Place(row, title, 1);
        }

        var bytes = Line(track.State == AlbumTrackState.AlreadyInRpm || track.Bytes <= 0 ? "" : TrackFieldText.Size(track.Bytes), 11, Faint);
        bytes.TextAlignment = TextAlignment.Right;
        bytes.VerticalAlignment = VerticalAlignment.Center;
        Place(row, bytes, 2);
        return row;
    }

    // ── covers ──

    private readonly List<Border> _wallCells = [];
    private string? _wallFirst;

    private void Wall_SizeChanged(object sender, SizeChangedEventArgs e) => LayWall();

    /// <summary>Lays the wall out as squares, <see cref="WallColumns"/> to a row, as many rows as fit in the
    /// card; then fills them from the run's albums.</summary>
    private void LayWall()
    {
        const double gap = 7;
        var width = WallHost.ActualWidth;
        var height = WallHost.ActualHeight;
        if (width <= 0 || height <= 0)
            return;
        var edge = Math.Floor((width - gap * (WallColumns - 1)) / WallColumns);
        if (edge <= 0)
            return;
        var rows = Math.Max(1, (int)Math.Floor((height + gap) / (edge + gap)));
        var cells = Math.Min(rows * WallColumns, MigrationRun.LandedShown);

        if (_wallCells.Count != cells || WallGrid.ColumnDefinitions.Count == 0 || WallGrid.ColumnDefinitions[0].Width.Value != edge)
        {
            WallGrid.Children.Clear();
            WallGrid.ColumnDefinitions.Clear();
            WallGrid.RowDefinitions.Clear();
            for (var c = 0; c < WallColumns; c++)
                WallGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(edge) });
            for (var r = 0; r < (cells + WallColumns - 1) / WallColumns; r++)
                WallGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(edge) });
            _wallCells.Clear();
            for (var i = 0; i < cells; i++)
            {
                var cell = CoverCell(4);
                Grid.SetRow(cell, i / WallColumns);
                Grid.SetColumn(cell, i % WallColumns);
                WallGrid.Children.Add(cell);
                _wallCells.Add(cell);
            }
            _wallFirst = null;
        }
        FillWall();
    }

    /// <summary>The albums that are in rpm, newest first, with their covers. The newest has a ring, and lands
    /// with a short animation when it is new.</summary>
    private void FillWall()
    {
        if (_face != Face.Progress || _wallCells.Count == 0)
            return;
        var landed = _service.Progress?.Landed ?? [];
        var edge = WallGrid.ColumnDefinitions.Count > 0 ? WallGrid.ColumnDefinitions[0].Width.Value : 64;
        for (var i = 0; i < _wallCells.Count; i++)
        {
            var cell = _wallCells[i];
            cell.Visibility = Vis(i < landed.Count);
            ShowCover(cell, i < landed.Count ? landed[i].Folder : null, edge);
        }
        var first = landed.Count > 0 ? landed[0].Folder : null;
        if (_wallCells.Count > 0)
        {
            _wallCells[0].BorderThickness = new Thickness(first is null ? 0 : 2);
            _wallCells[0].BorderBrush = new SolidColorBrush(Bar);
            if (first is not null && _wallFirst is not null && first != _wallFirst)
                Land(_wallCells[0]);
        }
        _wallFirst = first;
    }

    private void Mosaic_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_face == Face.Report && _service.LastReport is { } report)
            LayMosaic(report.Arrived);
    }

    /// <summary>The albums that arrived, <see cref="MosaicColumns"/> to a row. The last columns fade out, so
    /// the row reads as a part of a longer one.</summary>
    private void LayMosaic(IReadOnlyList<LandedAlbum> arrived)
    {
        const double gap = 4;
        var width = MosaicHost.ActualWidth;
        if (width <= 0)
            return;
        var edge = Math.Floor((width - gap * (MosaicColumns - 1)) / MosaicColumns);
        if (edge <= 0)
            return;

        MosaicGrid.Children.Clear();
        MosaicGrid.ColumnDefinitions.Clear();
        MosaicGrid.RowDefinitions.Clear();
        for (var c = 0; c < MosaicColumns; c++)
            MosaicGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(edge) });
        for (var r = 0; r < (arrived.Count + MosaicColumns - 1) / MosaicColumns; r++)
            MosaicGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(edge) });
        for (var i = 0; i < arrived.Count; i++)
        {
            var column = i % MosaicColumns;
            var cell = CoverCell(3);
            cell.Opacity = column < 11 ? 1 : 1 - (column - 10) / 6.0;
            Grid.SetRow(cell, i / MosaicColumns);
            Grid.SetColumn(cell, column);
            MosaicGrid.Children.Add(cell);
            ShowCover(cell, arrived[i].Folder, edge);
        }
    }

    private static Border CoverCell(double corner) => new()
    {
        CornerRadius = new CornerRadius(corner),
        Background = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF)),
        Child = new Image { Stretch = Stretch.UniformToFill },
    };

    // Covers by edge and album folder. A read that was not answered is not kept, so it is asked again the
    // next time the album is shown; an album without a cover is kept as one.
    private readonly Dictionary<string, Task<(ImageSource? Source, bool Answered)>> _covers = new(StringComparer.Ordinal);

    /// <summary>Shows the cover of <paramref name="folder"/> in <paramref name="cell"/>, or the empty square
    /// for null. The cell keeps the folder it is showing in its Tag: a cover that arrives after the cell
    /// moved on to another album is not shown.</summary>
    private async void ShowCover(Border cell, string? folder, double points)
    {
        if (cell.Child is not Image image || Equals(cell.Tag, folder))
            return;
        cell.Tag = folder;
        image.Source = null;
        if (folder is null)
            return;

        var raster = XamlRoot?.RasterizationScale is > 0 and var s ? s : 1;
        var edge = Math.Clamp((int)Math.Ceiling(points * raster), ArtScaler.TinyEdge, ArtScaler.TileEdge);
        var key = edge.ToString(CultureInfo.InvariantCulture) + "|" + folder;
        if (!_covers.TryGetValue(key, out var load))
            _covers[key] = load = LoadCoverAsync(folder, edge);

        (ImageSource? Source, bool Answered) cover;
        try
        {
            cover = await load;
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception)
        {
            // A picture that could not be read or decoded is not "no cover": it is asked again.
            cover = (null, false);
        }
        // Only this read is forgotten: a newer one for the same album may have started meanwhile.
        if (!cover.Answered && _covers.TryGetValue(key, out var held) && ReferenceEquals(held, load))
            _covers.Remove(key);
        if (!Equals(cell.Tag, folder))
            return;
        if (cover.Answered)
            image.Source = cover.Source;
        else
            cell.Tag = null;
    }

    private async Task<(ImageSource? Source, bool Answered)> LoadCoverAsync(string folder, int edge)
    {
        var asked = await AlbumCovers.LoadForSquareAsync(folder, _closing.Token, edge, ownCollection: true);
        if (!asked.Answers(out var bytes, out _))
            return (null, false);
        if (bytes is not { Length: > 0 })
            return (null, true);
        return (await RemoteImage.DecodeArtAsync(bytes, edge), true);
    }

    // ── the report ──

    private void ShowReport(MigrationReport report)
    {
        Show(Face.Report);
        Primary("Migration_Close");
        _service.MarkReportSeen();
        if (_service.Current is { } library)
        {
            Wear(library.Kind);
            Who(library.Kind, library.Name, _service.LastConnection?.Files ?? []);
            ReportMark.Content = Mark(library.Kind);
        }

        var counts = report.Counts;
        var inRpm = counts.Imported + counts.AlreadyInRpm;
        ReportTitle.Text = inRpm == 1 ? Loc.Get("Migration_ReportInRpmOne") : Loc.Format("Migration_ReportInRpm", Count(inRpm));
        var parts = new List<string>();
        if (counts.Imported > 0)
            parts.Add(Loc.Format("Migration_CountImported", Count(counts.Imported)));
        if (counts.AlreadyInRpm > 0)
            parts.Add(Loc.Format("Migration_CountAlready", Count(counts.AlreadyInRpm)));
        if (counts.NotImported > 0)
            parts.Add(Loc.Format("Migration_CountNotImported", Count(counts.NotImported)));
        ReportCounts.Text = string.Join(" · ", parts);

        RenderCame(report);
        MosaicPanel.Visibility = Vis(report.Arrived.Count > 0);
        LayMosaic(report.Arrived);
        var more = report.CameAlong.Albums - report.Arrived.Count;
        MoreAlbums.Text = more == 1 ? Loc.Get("Migration_MoreAlbumsOne") : Loc.Format("Migration_MoreAlbums", Count(more));
        MoreAlbums.Visibility = Vis(more > 0);

        NotImportedPanel.Visibility = Vis(report.NotImported.Count > 0);
        Section(NotImportedHead, NotImportedList, "Migration_ReportNotImported", Tracks(report.NotImported.Count), open: true);
        NotImportedList.ItemsSource = report.NotImported
            .Select(n => $"{n.What}: {Loc.Get(n.ReasonKey)}{(n.Detail is { Length: > 0 } d ? $" ({d})" : "")}")
            .ToList();

        LowerQualityPanel.Visibility = Vis(report.LowerQualityInRpm.Count > 0);
        Section(LowerQualityHead, LowerQualityBody, "Migration_ReportLowerQuality", Tracks(report.LowerQualityInRpm.Count), open: false);
        LowerQualityList.ItemsSource = report.LowerQualityInRpm.ToList();

        var notes = report.Playlists.Where(p => p.Unmatched > 0 || p.WasSmart)
            .Select(playlist => playlist.WasSmart && playlist.Unmatched == 0
                ? Loc.Format("Migration_ReportSmart", playlist.Name)
                : playlist.Unmatched == 1
                    ? Loc.Format("Migration_ReportPlaylistUnmatchedOne", playlist.Name)
                    : Loc.Format("Migration_ReportPlaylistUnmatched", playlist.Name, Count(playlist.Unmatched)))
            .ToList();
        PlaylistNotesPanel.Visibility = Vis(notes.Count > 0);
        Section(PlaylistNotesHead, PlaylistNotesList, "Migration_PlaylistNotes",
            notes.Count == 1 ? Loc.Get("Migration_SummaryPlaylistsOne") : Loc.Format("Migration_SummaryPlaylists", Count(notes.Count)), open: false);
        PlaylistNotesList.ItemsSource = notes;

        SkippedPanel.Visibility = Vis(report.Skipped.Count > 0);
        Section(SkippedHead, SkippedList, "Migration_ReportSkipped",
            report.Skipped.Count == 1 ? Loc.Get("Migration_ItemCountOne") : Loc.Format("Migration_ItemCount", Count(report.Skipped.Count)), open: false);
        SkippedList.ItemsSource = report.Skipped.Select(s => $"{s.What}: {Loc.Get(s.ReasonKey)}").ToList();
    }

    /// <summary>What came along with the tracks that are in rpm now, in boxes. Only what is there is
    /// shown.</summary>
    private void RenderCame(MigrationReport report)
    {
        var boxes = new List<(string Value, string Label)>();
        if (report.CameAlong.Rated > 0)
            boxes.Add((Count(report.CameAlong.Rated), Loc.Get("Migration_StatRatings")));
        if (report.CameAlong.Favourites > 0)
            boxes.Add((Count(report.CameAlong.Favourites), Loc.Get("Migration_StatFavourites")));
        if (report.CameAlong.Plays > 0)
            boxes.Add((Count(report.CameAlong.Plays), Loc.Get("Migration_StatPlays")));
        if (report.Playlists.Count > 0)
            boxes.Add((Count(report.Playlists.Count), Loc.Get("Migration_StatPlaylistsAdded")));

        CameGrid.Children.Clear();
        CameGrid.ColumnDefinitions.Clear();
        for (var i = 0; i < boxes.Count; i++)
        {
            CameGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var box = new StackPanel();
            box.Children.Add(new TextBlock { Text = boxes[i].Value, FontSize = 20, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Text) });
            box.Children.Add(Line(boxes[i].Label, 11.5, Faint));
            Place(CameGrid, new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(0x38, 0x00, 0x00, 0x00)),
                Padding = new Thickness(12, 10, 12, 10),
                Child = box,
            }, i);
        }
        CameGrid.Visibility = Vis(boxes.Count > 0);
    }

    /// <summary>Fills the head of a section that opens and closes: the arrow, the name and the count, and
    /// opens or closes its body.</summary>
    private static void Section(Button head, UIElement body, string key, string count, bool open)
    {
        var row = new Grid { ColumnSpacing = 10, Padding = new Thickness(2, 0, 2, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(Glyph(open ? "\uf078" : "\uf054", 9, Faint));
        var name = new TextBlock { Text = Loc.Get(key), FontSize = 13, VerticalAlignment = VerticalAlignment.Center };
        Place(row, name, 1);
        var number = Line(count, 12, Faint);
        number.VerticalAlignment = VerticalAlignment.Center;
        Place(row, number, 2);
        head.Content = row;
        body.Visibility = Vis(open);
    }

    private void Section_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string name, Content: Grid row } || FindName(name) is not UIElement body)
            return;
        var open = body.Visibility != Visibility.Visible;
        body.Visibility = Vis(open);
        if (row.Children[0] is FontIcon arrow)
            arrow.Glyph = open ? "\uf078" : "\uf054";
    }

    // ── buttons ──

    private async void Primary_Click(object sender, RoutedEventArgs e)
    {
        switch (_face)
        {
            case Face.Connect when _kind is SourceKind.Jellyfin or SourceKind.Navidrome:
                await SignInAsync();
                break;
            case Face.Connect when _kind == SourceKind.Plex && PlexServerBox.SelectedIndex >= 0 && PlexServerBox.SelectedIndex < _plexServers.Count:
                Cancel();
                try { await ConnectPlexAsync(_plexServers[PlexServerBox.SelectedIndex], _work!.Token); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Error(ex); }
                break;
            case Face.Summary:
                Start(ImportStart.Continue);
                break;
            case Face.Progress when !_service.IsRunning:
                await ContinueRunAsync();
                break;
            case Face.Report:
                Hide();
                break;
        }
    }

    /// <summary>Continue after a pause or a stop: a sign-in that expired asks for the sign-in again;
    /// anything else starts the same import again, which picks up where it stopped.</summary>
    private async Task ContinueRunAsync()
    {
        if (_service.Current is not { } library || _service.LastConnection is not { } connection)
            return;
        if (_service.LastEnd == RunEnd.SignInExpired)
        {
            _signingInAgain = true;
            ShowConnect(library.Kind);
            return;
        }
        Cancel();
        try
        {
            var fresh = IsServer(connection.Kind)
                ? await _service.ReadAsync(connection, new Progress<int>(), _work!.Token)
                : library;
            _service.Start(fresh, connection, _service.LastDestination, _service.CurrentLabel, ImportStart.Continue);
            ShowRun();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ShowConnect(library.Kind);
            Error(ex);
        }
    }

    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_service.Current is not { } library || _service.LastConnection is not { } connection || _service.LastReport is not { } report)
            return;
        _service.Retry(library, _service.LastDestination, report.NotImported.Select(n => n.SourceId));
        if (_service.Start(library, connection, _service.LastDestination, _service.CurrentLabel, ImportStart.Continue))
            ShowRun();
    }

    private void Pause_Click(object sender, RoutedEventArgs e) => _service.Pause();

    private void Hide_Click(object sender, RoutedEventArgs e) => Hide();

    private void Close_Click(object sender, RoutedEventArgs e) => Hide();

    private void Back_Click(object sender, RoutedEventArgs e)
    {
        Cancel();
        if (_face == Face.Summary)
            ShowConnect(_kind);
        else
            ShowApps();
    }

    private void Cancel()
    {
        _work?.Cancel();
        _work = new CancellationTokenSource();
    }

    // ── small parts ──

    private static TextBlock Line(string text, double size, Color colour) => new()
    {
        Text = text,
        FontSize = size,
        Foreground = new SolidColorBrush(colour),
        TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private static FontIcon Glyph(string glyph, double size, Color colour) => new()
    {
        Style = (Style)Application.Current.Resources["FaIcon"],
        Glyph = glyph,
        FontSize = size,
        Foreground = new SolidColorBrush(colour),
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>A small grey label after a name, such as "Smart" or "Already in rpm".</summary>
    private static Border Chip(string text) => new()
    {
        CornerRadius = new CornerRadius(6),
        Padding = new Thickness(6, 1, 6, 1),
        Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
        VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = text, FontSize = 10, Foreground = new SolidColorBrush(Soft) },
    };

    /// <summary>A count with a coloured dot, beside the progress numbers.</summary>
    private static Border Pill(string text, Color dot)
    {
        var inside = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        inside.Children.Add(new Ellipse { Width = 7, Height = 7, Fill = new SolidColorBrush(dot), VerticalAlignment = VerticalAlignment.Center });
        inside.Children.Add(new TextBlock { Text = text, FontSize = 11.5, Foreground = new SolidColorBrush(Soft) });
        return new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 3, 10, 3),
            Background = new SolidColorBrush(Idle),
            Child = inside,
        };
    }

    /// <summary>A white bar <paramref name="part"/> of the way along, on a faint track unless
    /// <paramref name="track"/> is false.</summary>
    private static Grid Meter(double part, double height, bool track = true)
    {
        part = Math.Clamp(part, 0, 1);
        var meter = new Grid
        {
            Height = height,
            CornerRadius = new CornerRadius(height / 2),
            Background = track ? new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)) : null,
        };
        meter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(part, GridUnitType.Star) });
        meter.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1 - part, GridUnitType.Star) });
        meter.Children.Add(new Border { CornerRadius = new CornerRadius(height / 2), Background = new SolidColorBrush(Bar) });
        return meter;
    }

    private static void Place(Grid grid, FrameworkElement child, int column)
    {
        Grid.SetColumn(child, column);
        grid.Children.Add(child);
    }

    private static int IndexOf<T>(IReadOnlyList<T> items, Func<T, bool> match)
    {
        for (var i = 0; i < items.Count; i++)
            if (match(items[i]))
                return i;
        return -1;
    }

    /// <summary>Grows a bar from nothing to its size: from the left, or up from the bottom.</summary>
    private static void Grow(FrameworkElement element, bool vertical, int delayMs)
    {
        var scale = new ScaleTransform { ScaleX = vertical ? 1 : 0, ScaleY = vertical ? 0 : 1 };
        element.RenderTransform = scale;
        element.RenderTransformOrigin = vertical ? new Point(0.5, 1) : new Point(0, 0.5);
        var grow = new DoubleAnimation
        {
            From = 0,
            To = 1,
            BeginTime = TimeSpan.FromMilliseconds(delayMs),
            Duration = new Duration(TimeSpan.FromMilliseconds(600)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Storyboard.SetTarget(grow, scale);
        Storyboard.SetTargetProperty(grow, vertical ? "ScaleY" : "ScaleX");
        var story = new Storyboard();
        story.Children.Add(grow);
        story.Completed += (_, _) => scale.ScaleX = scale.ScaleY = 1;
        story.Begin();
    }

    /// <summary>A cover that has just landed in rpm comes in from a little smaller and fades in.</summary>
    private static void Land(FrameworkElement element)
    {
        var scale = new ScaleTransform { ScaleX = 0.6, ScaleY = 0.6 };
        element.RenderTransform = scale;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        element.Opacity = 0;
        var story = new Storyboard();
        foreach (var (target, property, from) in new (DependencyObject, string, double)[] { (scale, "ScaleX", 0.6), (scale, "ScaleY", 0.6), (element, "Opacity", 0) })
        {
            var step = new DoubleAnimation
            {
                From = from,
                To = 1,
                Duration = new Duration(TimeSpan.FromMilliseconds(450)),
                EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 },
            };
            Storyboard.SetTarget(step, target);
            Storyboard.SetTargetProperty(step, property);
            story.Children.Add(step);
        }
        story.Completed += (_, _) =>
        {
            scale.ScaleX = scale.ScaleY = 1;
            element.Opacity = 1;
        };
        story.Begin();
    }

    // ── words ──

    /// <summary>A section name above a card, in capitals as the other windows write them.</summary>
    private static string Kicker(string key) => Loc.Get(key).ToUpper(CultureInfo.CurrentCulture);

    /// <summary>A count as people read it, with the separators of the system's number format ("24,993").</summary>
    private static string Count(long n) => n.ToString("N0", CultureInfo.CurrentCulture);

    private static string Tracks(int n) => n == 1 ? Loc.Get("Migration_TrackCountOne") : Loc.Format("Migration_TrackCount", Count(n));

    /// <summary>A size as the rest of the app writes it, and "0 KB" for nothing yet (the shared helper
    /// writes nothing for zero, which reads as a gap in a progress line).</summary>
    private static string Size(long bytes) => bytes > 0 ? TrackFieldText.Size(bytes) : Loc.Format("Unit_KB", 0);

    private static string SourceKey(SourceKind kind) => kind switch
    {
        SourceKind.MusicBee => "Migration_SourceMusicBee",
        SourceKind.ITunes => "Migration_SourceITunes",
        SourceKind.Jellyfin => "Migration_SourceJellyfin",
        SourceKind.Plex => "Migration_SourcePlex",
        SourceKind.Navidrome => "Migration_SourceNavidrome",
        SourceKind.IBroadcast => "Migration_SourceIBroadcast",
        _ => "Migration_SourcePlaylistFiles",
    };

    /// <summary>A source whose files are downloaded, so the import can go to the cloud only.</summary>
    private static bool IsServer(SourceKind kind) =>
        kind is SourceKind.Jellyfin or SourceKind.Plex or SourceKind.Navidrome or SourceKind.IBroadcast;

    /// <summary>The source as the windows name it: the library's own name (a server's name), else the
    /// app's name; playlist files have no name of their own.</summary>
    private static string Label(SourceKind kind, string name) =>
        kind != SourceKind.PlaylistFiles && name.Length > 0 ? name : Loc.Get(SourceKey(kind));

    /// <summary>What the import does to the other app's files. A file kept where it is gets tags written
    /// into it only with <see cref="MigrationDestination.KeepWhereTheyAre"/>.</summary>
    private static string Keeps(SourceLibrary library, MigrationDestination destination) => (library.Kind, destination) switch
    {
        (_, MigrationDestination.KeepWhereTheyAre) => Loc.Get("Migration_KeepsOriginalsInPlace"),
        (_, MigrationDestination.KeepWhereTheyAreUntagged) => Loc.Get("Migration_KeepsOriginalsInPlaceUntagged"),
        (SourceKind.PlaylistFiles, _) => Loc.Get("Migration_KeepsOriginalsPlaylists"),
        (SourceKind.IBroadcast, _) => Loc.Get("Migration_KeepsOriginalsIBroadcast"),
        (SourceKind.MusicBee or SourceKind.ITunes, _) => Loc.Format("Migration_KeepsOriginalsFile", Label(library.Kind, library.Name)),
        _ => Loc.Format("Migration_KeepsOriginalsServer", Label(library.Kind, library.Name)),
    };
}
