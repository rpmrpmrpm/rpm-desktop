using System.Globalization;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using RPM.Core.Cloud.Linked;
using RPM.Core.Diagnostics;
using RPM.Desktop.Presentation.Common;
using RPM.Desktop.Presentation.Settings;
using RPM.Desktop.Services.Cloud;
using RPM.Desktop.Services.Shell;
using RPM.Desktop.Strings;
using Windows.UI;

namespace RPM.Desktop.Presentation.Dialogs;

/// <summary>
/// Chooses the folders rpm reads in a linked Dropbox, OneDrive or Google Drive. The window carries the
/// provider's logo and colours (<see cref="LinkedBrand"/>).
///
/// <para>The left pane holds the folders rpm reads now, then the folders the cloud suggests because they
/// hold music (these can take 10 seconds on OneDrive), then the whole drive as a tree that reads one level
/// each time a folder is opened. The right pane shows what is directly in the chosen folder: its cover, its
/// folders and its audio files. The foot adds up the tracks under the ticked folders.</para>
///
/// <para>One read of a folder gives its folders, for the tree, and its files and cover, for the right
/// pane. The reads, the counts and the decoded covers are kept by folder id. <see cref="Refresh"/> draws the
/// whole window from them, and every row reads its tick, count, cover and highlight from them when it is
/// drawn. So it does not matter in which order the answers arrive: an answer for a folder that is no longer
/// chosen is kept for that folder and changes nothing on screen. The chosen folder is worked out each time
/// (<see cref="LinkedPickerText.Chosen"/>), never set when a read arrives.</para>
///
/// <para>A folder can be on screen three times: in the top list, in the tree and in the right pane. Every
/// box reads the same tick from <see cref="LinkedFolderChoice"/>, by folder id.</para>
///
/// <para>A failed read of the suggestions, of the root or of a folder opened in the tree is said once, at
/// the top, with Try again. The right pane says its own failure, and the foot says a count that failed,
/// each with its own Try again. Save sends the whole list. When the change removes tracks from the library,
/// it asks first, with the number from the cloud.</para>
///
/// <para>What arrives on its own schedule: the suggestions, each folder's read, each count, each cover
/// decode and the save. Each changes only its own entry and then calls <see cref="Refresh"/>. Nothing lands
/// after the window is closed: the reads stop with <see cref="_stop"/>.</para>
/// </summary>
public sealed partial class LinkedFoldersDialog : ContentDialog
{
    private const string ChevronGlyph = "\uf054";
    private const string FolderGlyph = "\uf07b";
    private const string RefreshGlyph = "\uf021";
    private const string Dot = " · ";

    /// <summary>The key of the drive's root in <see cref="_reads"/>. A folder id is never empty.</summary>
    private const string Root = "";

    /// <summary>Rows after this many appear without moving in, so a long folder is not slow.</summary>
    private const int MovingRows = 24;

    private static readonly Color Error = Color.FromArgb(0xFF, 0xFF, 0x6B, 0x6B);
    private static readonly Color Soft = Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF);
    private static readonly Color Dim = Color.FromArgb(0x73, 0xFF, 0xFF, 0xFF);
    private static readonly Color Hover = Color.FromArgb(0x12, 0xFF, 0xFF, 0xFF);
    private static readonly Color Stripe = Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF);
    private static readonly Color Night = Color.FromArgb(0xFF, 0x10, 0x13, 0x1A);

    private readonly LinkedStorageService _service;
    private readonly LinkedSourceEntry _entry;
    private readonly string _name;
    private readonly LinkedBrand _brand;
    private readonly LinkedFolderChoice _choice;

    /// <summary>Cancelled when the dialog is finished, so no read lands after it.</summary>
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Each folder read so far, or being read, by its id. The root is under <see cref="Root"/>.</summary>
    private readonly FolderReads _reads = new();

    /// <summary>A few counts at a time: up to <see cref="LinkedFolderChoice.MaxFolders"/> at once would make
    /// the provider refuse some of them. The others show as counting until their turn.</summary>
    private readonly SemaphoreSlim _counting = new(4);

    /// <summary>The count of each folder that was ticked. A count is kept when the folder is unticked, so
    /// ticking it again does not count again.</summary>
    private readonly Dictionary<string, TallyState> _tallies = [];

    /// <summary>The cover of each folder, decoded once. Null while it is decoded, or when it would not
    /// decode.</summary>
    private readonly Dictionary<string, ImageSource?> _covers = [];

    /// <summary>The folders open in the tree.</summary>
    private readonly HashSet<string> _open = [];

    /// <summary>Folders whose read failed when they were opened in the tree. Try again opens them
    /// again.</summary>
    private readonly HashSet<string> _openFailed = [];

    /// <summary>Every row with a box, in every pane. Each is drawn again by <see cref="Paint"/>.</summary>
    private readonly List<FolderRow> _rows = [];

    /// <summary>The rows of the tree, by folder id. A row is kept when its folder is closed, so opening it
    /// again shows the same row.</summary>
    private readonly Dictionary<string, FolderRow> _treeRows = [];

    private readonly List<FolderRow> _shortlistRows = [];
    private readonly List<FolderRow> _paneRows = [];

    /// <summary>The suggested folders, or null while they load.</summary>
    private IReadOnlyList<DriveFolder>? _suggested;

    private bool _suggestFailed;

    /// <summary>The folder the person chose for the right pane, or null until they choose one.</summary>
    private DriveFolder? _picked;

    /// <summary>The key of the folder the right pane shows, worked out by the last <see cref="Refresh"/>.</summary>
    private string _chosenKey = Root;

    /// <summary>The folder and the read the right pane's rows were made for. They are made again when
    /// either changes.</summary>
    private (string Key, FolderRead? Read)? _paneShown;

    /// <summary>What the foot says in place of the total: the folder limit, or a save that failed.</summary>
    private string? _notice;

    /// <summary>The movement of the bar at the foot and of the empty rows in the right pane. Both run until
    /// they are stopped, so they are held here to be stopped.</summary>
    private Storyboard? _barSweep;
    private Storyboard? _skeletonPulse;

    /// <summary>Set while the boxes are made to follow the choice, so they do not change it again.</summary>
    private bool _following;

    private bool _saved;

    private LinkedFoldersDialog(LinkedStorageService service, LinkedSourceEntry entry)
    {
        _service = service;
        _entry = entry;
        _name = LinkedProviders.Name(entry.Provider);
        _brand = LinkedBrand.Of(entry.Provider);
        _choice = new LinkedFolderChoice(entry.Folders);

        InitializeComponent();
        PaintBrand();
        Shell.Title = _name;
        Shell.AttachResize(this, minWidth: 640, minHeight: 480, maxWidth: 980, defaultHeight: 640, defaultWidth: 900);
        AccountText.Text = entry.AccountName ?? "";
        AccountText.Visibility = Shown(!string.IsNullOrEmpty(entry.AccountName));
        SuggestedHeading.Text = Loc.Get("Linked_Suggested").ToUpper(CultureInfo.CurrentCulture);
        AllFoldersHeading.Text = Loc.Get("Linked_AllFolders").ToUpper(CultureInfo.CurrentCulture);

        RenderShortlist();
        this.WhenFirstLoaded((_, _) =>
        {
            _ = LoadSuggestedAsync();
            _ = ReadRootAsync();
            Refresh();
        });
        this.WhenFinished((_, _) =>
        {
            _stop.Cancel();
            ShowBar(false);
            _skeletonPulse?.Stop();
        });
    }

    /// <summary>Opens the picker for <paramref name="entry"/>. True when the folders were saved.</summary>
    public static async Task<bool> ShowAsync(XamlRoot root, LinkedStorageService service, LinkedSourceEntry entry)
    {
        var dialog = new LinkedFoldersDialog(service, entry) { XamlRoot = root };
        await DialogHost.ShowAsync(dialog);
        return dialog._saved;
    }

    /// <summary>The provider's colours: the tint over the band, its logo, the ticks, and the picture of a
    /// folder without a cover.</summary>
    private void PaintBrand()
    {
        var head = new LinearGradientBrush { StartPoint = new(0, 0.5), EndPoint = new(1, 0.5) };
        foreach (var stop in _brand.Head)
            head.GradientStops.Add(new GradientStop { Color = stop.Colour, Offset = stop.Offset });
        Shell.HeaderTint = head;

        FrameworkElement? logo = _brand.Logo switch
        {
            LinkedLogo.Dropbox => DropboxLogo,
            LinkedLogo.OneDrive => OneDriveLogo,
            LinkedLogo.GoogleDrive => GoogleDriveLogo,
            _ => null,
        };
        if (logo is not null)
        {
            logo.Visibility = Visibility.Visible;
        }
        else
        {
            Shell.HeaderMark = null;
            Shell.TitleGlyph = FolderGlyph;
        }

        // The check boxes read these keys when their template is applied, from the nearest resources. The
        // rows are made after this, so every box takes the provider's colour.
        var tick = new SolidColorBrush(_brand.P1);
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
        {
            Resources["CheckBoxCheckBackgroundFillChecked" + state] = tick;
            Resources["CheckBoxCheckBackgroundStrokeChecked" + state] = tick;
        }

        var none = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
        none.GradientStops.Add(new GradientStop { Color = LinkedBrand.Mix(_brand.P1, Night, 0.55), Offset = 0 });
        none.GradientStops.Add(new GradientStop { Color = LinkedBrand.Mix(_brand.P2, Night, 0.35), Offset = 1 });
        CoverPlaceholder.Background = none;
    }

    // ── reads ─────────────────────────────────────────────────────────

    private async Task LoadSuggestedAsync()
    {
        _suggestFailed = false;
        _suggested = null;
        RenderShortlist();
        try
        {
            _suggested = await _service.SuggestedFoldersAsync(_entry.Provider, _stop.Token);
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Scope.Said("linked", $"the suggested {_entry.Provider} folders could not be read: {ex.Message}");
            _suggestFailed = true;
        }
        if (_stop.IsCancellationRequested)
            return;
        RenderShortlist();
        Refresh();
    }

    private Task ReadRootAsync() => ReadAsync(Root);

    /// <summary>
    /// Reads what is in the folder <paramref name="key"/>, or in the root for <see cref="Root"/>, unless it is
    /// being read or was read (<see cref="FolderReads.Start"/>). The read is marked as running before the first
    /// wait, so a <see cref="Refresh"/> that follows does not start it a second time.
    /// </summary>
    private async Task ReadAsync(string key)
    {
        if (!_reads.Start(key))
            return;
        FolderRead read;
        try
        {
            read = new FolderRead.Done(await _service.ContentsAsync(_entry.Provider, key == Root ? null : key, _stop.Token));
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Scope.Said("linked", $"a {_entry.Provider} folder could not be read: {ex.Message}");
            read = new FolderRead.Failed();
        }

        _reads.Finish(key, read);
        if (read is FolderRead.Done done)
        {
            _openFailed.Remove(key);
            RevealPicked(done.Contents.Folders);
        }
        else if (_open.Remove(key) && key != _chosenKey)
        {
            // A folder opened in the tree. The right pane says the failure of the folder it shows.
            _openFailed.Add(key);
        }
        Refresh();
    }

    private async Task CountAsync(LinkedFolder folder)
    {
        _tallies[folder.Id] = new TallyState.Counting();
        TallyState tally;
        try
        {
            await _counting.WaitAsync(_stop.Token);
            try
            {
                tally = new TallyState.Counted(await _service.TallyAsync(_entry.Provider, folder, _stop.Token));
            }
            finally
            {
                _counting.Release();
            }
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            return;
        }
        catch (Exception ex)
        {
            Scope.Said("linked", $"a {_entry.Provider} folder could not be counted: {ex.Message}");
            tally = new TallyState.Failed();
        }
        _tallies[folder.Id] = tally;
        Refresh();
    }

    /// <summary>The cover of the folder <paramref name="key"/>, once it is decoded. Starts the decode the
    /// first time it is asked for.</summary>
    private ImageSource? CoverOf(string key)
    {
        if (_reads[key] is not FolderRead.Done { Contents.Cover: { } address })
            return null;
        if (_covers.TryGetValue(key, out var cover))
            return cover;
        _covers[key] = null;
        _ = DecodeCoverAsync(key, address);
        return null;
    }

    private async Task DecodeCoverAsync(string key, string address)
    {
        try
        {
            // The server sends the cover as data:image/jpeg;base64,... and the client keeps nothing else.
            var bytes = Convert.FromBase64String(address[(address.IndexOf(',') + 1)..]);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(BitmapBytes.Stream(bytes));
            if (_stop.IsCancellationRequested)
                return;
            _covers[key] = bitmap;
            Refresh();
        }
        catch (Exception ex)
        {
            // The folder keeps the plain picture. A cover is not needed to choose a folder.
            Scope.Said("linked", $"a {_entry.Provider} cover could not be read: {ex.Message}");
        }
    }

    // ── what the person does ──────────────────────────────────────────

    /// <summary>Shows <paramref name="folder"/> in the right pane, and opens it and the folders it is in, so
    /// the tree shows where it is. Its read is the same one, so opening costs nothing more.</summary>
    private void Pick(DriveFolder folder)
    {
        _picked = folder;
        _open.Add(folder.Id);
        _openFailed.Remove(folder.Id);
        foreach (var read in _reads.All)
            if (read is FolderRead.Done done)
                RevealPicked(done.Contents.Folders);
        Refresh();
    }

    /// <summary>Opens each of <paramref name="level"/> that the picked folder is in. Called for every level
    /// that is read, so a folder picked from the top list is revealed as the levels above it arrive.</summary>
    private void RevealPicked(IReadOnlyList<DriveFolder> level)
    {
        if (_picked is null)
            return;
        foreach (var outer in level)
            if (_picked.Path.StartsWith(outer.Path.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
                _open.Add(outer.Id);
    }

    private void Toggle(DriveFolder folder)
    {
        if (_open.Remove(folder.Id))
        {
            Refresh();
            return;
        }
        _openFailed.Remove(folder.Id);
        _open.Add(folder.Id);
        _ = ReadAsync(folder.Id);
        Refresh();
    }

    // The reads run side by side, so a slow read of the suggestions does not hold back the tree. Each read
    // catches its own failures, so this handler does not throw.
    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        if (_suggestFailed)
            _ = LoadSuggestedAsync();
        if (_reads[Root] is FolderRead.Failed)
            _ = ReadRootAsync();
        foreach (var id in _openFailed.ToList())
        {
            _openFailed.Remove(id);
            _open.Add(id);
            _ = ReadAsync(id);
        }
        Refresh();
    }

    private void CountRetry_Click(object sender, RoutedEventArgs e)
    {
        foreach (var (id, tally) in _tallies.ToList())
            if (tally is TallyState.Failed)
                _tallies.Remove(id);
        Refresh();
    }

    /// <summary>The box of a row was clicked. A folder past <see cref="LinkedFolderChoice.MaxFolders"/> is
    /// not ticked, and <see cref="Refresh"/> unticks the box again from the choice.</summary>
    private void Ticked(FolderRow row)
    {
        if (_following)
            return;
        var ticked = row.Box.IsChecked == true;
        _notice = null;
        if (!_choice.Set(row.Folder, ticked))
            _notice = Loc.Format("Linked_FolderLimit", LinkedFolderChoice.MaxFolders);
        else if (ticked)
            Pop(row.Box);
        Refresh();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        _notice = null;
        ShowTotal();
        try
        {
            var ticked = _choice.Ticked.ToList();

            // Nothing ticked asks about the whole account, so no folder needs counting.
            var removed = new List<(LinkedFolder Folder, int Tracks)>();
            if (ticked.Count > 0)
                foreach (var folder in _choice.Removed(_entry.Folders))
                    removed.Add((folder, await _service.CountAsync(_entry.Provider, folder.Path, _stop.Token)));

            if (LinkedFolderChoice.Question(ticked, removed, _entry.TrackCount, _name) is { } question
                && await PromptDialog.ShowAsync(
                    XamlRoot, Loc.Format("Linked_FoldersTitle", _name), question.Text,
                    primaryText: Loc.Get("Linked_Remove"),
                    closeText: Loc.Get("Common_Cancel")) != ContentDialogResult.Primary)
                return;

            await _service.SaveFoldersAsync(_entry.Provider, ticked, _stop.Token);
            _saved = true;
            Hide();
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // A count that could not be read is not zero, so nothing is saved without it.
            Scope.Said("linked", $"the {_entry.Provider} folders could not be saved: {ex.Message}");
            _notice = Loc.Get("Linked_SaveFailed");
            ShowTotal();
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Hide();

    // ── drawing ───────────────────────────────────────────────────────

    /// <summary>
    /// Starts what the window needs and is not running (the chosen folder's read, the reads of open
    /// folders, the count of each ticked folder), then draws the whole window from what is known.
    /// </summary>
    private void Refresh()
    {
        // An answer that was waiting on the dispatcher when the window closed draws nothing and starts
        // nothing, such as the moving bar, which would then run with nobody to stop it.
        if (_stop.IsCancellationRequested)
            return;

        var ticked = _choice.Ticked;
        var chosen = LinkedPickerText.Chosen(_picked, _entry, _suggested);
        _chosenKey = chosen?.Id ?? Root;

        if (_reads[_chosenKey] is null)
            _ = ReadAsync(_chosenKey);
        foreach (var id in _open.ToList())
            if (_reads[id] is null)
                _ = ReadAsync(id);
        foreach (var folder in ticked.ToList())
            if (!_tallies.ContainsKey(folder.Id))
                _ = CountAsync(folder);

        ShowReads();
        SyncTree();
        foreach (var row in _rows)
            Paint(row);
        ShowPane(chosen);
        ShowTotal();
    }

    /// <summary>The line at the top when a read failed, and each section of the left pane that has
    /// something to show.</summary>
    private void ShowReads()
    {
        var rootFailed = _reads[Root] is FolderRead.Failed;
        var failedReads = (_suggestFailed ? 1 : 0) + (rootFailed ? 1 : 0) + _openFailed.Count;
        var view = LinkedFoldersView.For(failedReads, _suggestFailed, rootFailed, _suggested, _shortlistRows.Count);
        ReadFailedPanel.Visibility = Shown(view.Failed);

        var suggested = view.Suggested != SuggestedShown.Hidden;
        SuggestedHeading.Visibility = Shown(suggested);
        ShortlistPanel.Visibility = Shown(suggested);
        ShortlistNote.Text = view.Suggested switch
        {
            SuggestedShown.Looking => Loc.Get("Linked_Looking"),
            SuggestedShown.None => Loc.Get("Linked_NoSuggestions"),
            _ => "",
        };
        ShortlistNote.Visibility = Shown(ShortlistNote.Text.Length > 0);

        AllFoldersHeading.Visibility = Shown(view.Tree);
        TreePanel.Visibility = Shown(view.Tree);
    }

    private void RenderShortlist()
    {
        foreach (var row in _shortlistRows)
            _rows.Remove(row);
        _shortlistRows.Clear();
        ShortlistPanel.Children.Clear();

        var board = new Storyboard();
        foreach (var folder in LinkedFolderChoice.Shortlist(_entry.Folders, _suggested ?? []))
        {
            var row = LeftRow(folder, PathLabel(folder.Path), depth: null);
            _shortlistRows.Add(row);
            ShortlistPanel.Children.Add(row.Element);
            Enter(board, row.Element, _shortlistRows.Count - 1, fromX: -8, fromY: 0);
        }
        Play(board);
        ShowReads();
    }

    /// <summary>
    /// Makes the tree's rows match the levels read so far and the open folders. Rows that stay are not
    /// taken out of the panel, so the one with the keyboard focus keeps it. New rows move in.
    /// </summary>
    private void SyncTree()
    {
        var wanted = new List<UIElement>();
        var seen = new HashSet<string>();
        void Add(string key, int depth)
        {
            if (_reads[key] is not FolderRead.Done { Contents: var contents })
                return;
            foreach (var folder in contents.Folders)
            {
                // A folder that is listed twice, or inside itself, is shown once.
                if (!seen.Add(folder.Id))
                    continue;
                if (!_treeRows.TryGetValue(folder.Id, out var row))
                    _treeRows[folder.Id] = row = LeftRow(folder, folder.Name, depth);
                wanted.Add(row.Element);
                if (_open.Contains(folder.Id))
                    Add(folder.Id, depth + 1);
            }
        }
        Add(Root, 0);

        var children = TreePanel.Children;
        var keep = new HashSet<UIElement>(wanted);
        for (var i = children.Count - 1; i >= 0; i--)
            if (!keep.Contains(children[i]))
                children.RemoveAt(i);

        var board = new Storyboard();
        var arrived = 0;
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < children.Count && ReferenceEquals(children[i], wanted[i]))
                continue;
            // A row further down moves up only if a level came back in another order.
            var at = children.IndexOf(wanted[i]);
            if (at >= 0)
                children.RemoveAt(at);
            children.Insert(i, wanted[i]);
            if (at < 0)
                Enter(board, wanted[i], arrived++, fromX: -8, fromY: 0);
        }
        Play(board);
    }

    /// <summary>Draws one row from what is known about its folder: its tick, its count, its cover, whether
    /// it is open, and whether it is the chosen folder.</summary>
    private void Paint(FolderRow row)
    {
        var id = row.Folder.Id;
        var ticked = _choice.IsTicked(id);
        if (row.Box.IsChecked != ticked)
        {
            _following = true;
            try
            {
                row.Box.IsChecked = ticked;
            }
            finally
            {
                _following = false;
            }
        }

        if (row.Count is { } count)
        {
            var said = ticked ? LinkedPickerText.RowCount(_tallies.GetValueOrDefault(id)) : null;
            count.Text = said?.Text ?? "";
            count.Visibility = Shown(said is not null);
        }

        if (row.Thumb is { } thumb)
        {
            var cover = CoverOf(id);
            if (cover is not null && !ReferenceEquals(thumb.Tag, cover))
            {
                thumb.Tag = cover;
                thumb.Background = new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill };
                thumb.Visibility = Visibility.Visible;
                var board = new Storyboard();
                board.Children.Add(Frames(thumb, "Opacity", 0, 1, TimeSpan.Zero, 300));
                Play(board);
            }
            else if (cover is null)
            {
                thumb.Visibility = Visibility.Collapsed;
            }
        }

        if (row.Opener is { } opener && row.Arrow is { } arrow)
        {
            var read = _reads[id];
            var empty = read is FolderRead.Done { Contents.Folders.Count: 0 };
            var open = _open.Contains(id);
            opener.Opacity = empty ? 0 : 1;
            opener.IsEnabled = !empty && read is not FolderRead.Reading;
            arrow.Angle = open ? 90 : 0;
            var said = Loc.Get(open ? "Playlists_Collapse" : "Playlists_Expand");
            AutomationProperties.SetName(opener, said);
            ToolTipService.SetToolTip(opener, said);
        }

        if (row.Highlights)
        {
            var colour = id == _chosenKey ? Color.FromArgb(0x4D, _brand.P1.R, _brand.P1.G, _brand.P1.B)
                : row.Hover ? Hover
                : Colors.Transparent;
            row.Element.Background = new SolidColorBrush(colour);
        }
    }

    /// <summary>The right pane: the chosen folder's name, cover and facts, then its folders and audio
    /// files. The rows are made again only when the folder or its read changes.</summary>
    private void ShowPane(DriveFolder? chosen)
    {
        var key = _chosenKey;
        var read = _reads[key];
        var contents = (read as FolderRead.Done)?.Contents;
        var parent = ParentName(chosen);

        FolderNameText.Text = chosen?.Name ?? _name;
        IReadOnlyList<object> line = contents is not null ? LinkedPickerText.Summary(contents, parent)
            : parent is not null ? [parent]
            : [];
        FolderFactsText.Text = string.Join(Dot, line.Select(piece => piece is Sentence said ? said.Text : piece.ToString()));
        ShowCover(contents?.Cover is null ? null : CoverOf(key));

        if (_paneShown is { } shown && shown.Key == key && Equals(shown.Read, read))
            return;
        _paneShown = (key, read);

        foreach (var row in _paneRows)
            _rows.Remove(row);
        _paneRows.Clear();
        _skeletonPulse?.Stop();
        _skeletonPulse = null;
        ContentPanel.Children.Clear();

        switch (read)
        {
            case FolderRead.Failed:
                ContentPanel.Children.Add(PaneFailed(key));
                break;

            case FolderRead.Done { Contents: var done } when done.Folders.Count == 0 && done.Files.Count == 0:
                ContentPanel.Children.Add(new TextBlock
                {
                    Text = Loc.Get("Linked_FolderEmpty"),
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
                    Margin = new Thickness(6, 12, 6, 0),
                    TextWrapping = TextWrapping.Wrap,
                });
                break;

            case FolderRead.Done { Contents: var done }:
            {
                var board = new Storyboard();
                var index = 0;
                foreach (var child in done.Folders)
                {
                    var row = PaneFolderRow(child, index);
                    _rows.Add(row);
                    _paneRows.Add(row);
                    Paint(row);
                    ContentPanel.Children.Add(row.Element);
                    Enter(board, row.Element, index++, fromX: 0, fromY: 4);
                }
                foreach (var file in done.Files)
                {
                    var element = TrackRow(file, index);
                    ContentPanel.Children.Add(element);
                    Enter(board, element, index++, fromX: 0, fromY: 4);
                }
                Play(board);
                break;
            }

            default:
                ShowSkeleton();
                break;
        }
    }

    private void ShowCover(ImageSource? cover)
    {
        if (cover is null)
        {
            CoverImage.Visibility = Visibility.Collapsed;
            CoverImage.Tag = null;
            CoverPlaceholder.Visibility = Visibility.Visible;
            return;
        }

        CoverPlaceholder.Visibility = Visibility.Collapsed;
        CoverImage.Visibility = Visibility.Visible;
        if (ReferenceEquals(CoverImage.Tag, cover))
            return;
        CoverImage.Tag = cover;
        CoverImage.Background = new ImageBrush { ImageSource = cover, Stretch = Stretch.UniformToFill };
        var board = new Storyboard();
        board.Children.Add(Frames(CoverImage, "Opacity", 0, 1, TimeSpan.Zero, 260));
        board.Children.Add(Frames(CoverScale, "ScaleX", 0.94, 1, TimeSpan.Zero, 260));
        board.Children.Add(Frames(CoverScale, "ScaleY", 0.94, 1, TimeSpan.Zero, 260));
        Play(board);
    }

    /// <summary>The foot: the total of the ticked folders, with the moving bar while they are counted and
    /// Try again when a count failed. The folder limit or a failed save is said in its place.</summary>
    private void ShowTotal()
    {
        if (_notice is { } notice)
        {
            TotalText.Text = notice;
            TotalText.Foreground = new SolidColorBrush(Error);
            ShowBar(false);
            CountRetryButton.Visibility = Visibility.Collapsed;
            return;
        }

        var total = LinkedPickerText.Total(_choice.Ticked, _tallies);
        TotalText.Text = string.Join(Dot, LinkedPickerText.TotalText(total).Select(said => said.Text));
        TotalText.Foreground = new SolidColorBrush(total is PickerTotal.Failed ? Error : Soft);
        ShowBar(total is PickerTotal.Counting);
        CountRetryButton.Visibility = Shown(total is PickerTotal.Failed);
    }

    /// <summary>Starts or stops the bar that moves while the ticked folders are counted. The moving part is
    /// taken out when it stops: under Uno a storyboard that repeats may keep running after Stop while its
    /// element stays on screen.</summary>
    private void ShowBar(bool moving)
    {
        if (!moving)
        {
            _barSweep?.Stop();
            _barSweep = null;
            CountBar.Child = null;
            CountBar.Visibility = Visibility.Collapsed;
            return;
        }
        if (_barSweep is not null)
            return;

        var fill = new LinearGradientBrush { StartPoint = new(0, 0.5), EndPoint = new(1, 0.5) };
        fill.GradientStops.Add(new GradientStop { Color = _brand.P1, Offset = 0 });
        fill.GradientStops.Add(new GradientStop { Color = _brand.P2, Offset = 1 });
        var move = new TranslateTransform();
        CountBar.Child = new Border
        {
            Width = 48,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            Background = fill,
            RenderTransform = move,
        };
        CountBar.Visibility = Visibility.Visible;

        var sweep = new DoubleAnimation
        {
            From = -48,
            To = 120,
            Duration = new Duration(TimeSpan.FromMilliseconds(1400)),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Storyboard.SetTarget(sweep, move);
        Storyboard.SetTargetProperty(sweep, "X");
        _barSweep = new Storyboard { RepeatBehavior = RepeatBehavior.Forever };
        _barSweep.Children.Add(sweep);
        _barSweep.Begin();
    }

    /// <summary>Six empty rows that pulse while the chosen folder is read. They are taken out when the read
    /// arrives, which ends their movement.</summary>
    private void ShowSkeleton()
    {
        _skeletonPulse = new Storyboard();
        for (var i = 0; i < 6; i++)
        {
            var width = 88 - (i * 13 % 30);
            var bar = new Grid { Margin = new Thickness(6, 7, 6, 7) };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(width, GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100 - width, GridUnitType.Star) });
            var shape = new Border
            {
                Height = 14,
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Color.FromArgb(0x1C, 0xFF, 0xFF, 0xFF)),
            };
            bar.Children.Add(shape);
            ContentPanel.Children.Add(bar);

            // Up and down again in one cycle: Uno does not implement AutoReverse.
            var pulse = new DoubleAnimationUsingKeyFrames
            {
                RepeatBehavior = RepeatBehavior.Forever,
                BeginTime = TimeSpan.FromMilliseconds(i * 90),
            };
            pulse.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = 0.45 });
            pulse.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(650)),
                Value = 1,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
            pulse.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1300)),
                Value = 0.45,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            });
            Storyboard.SetTarget(pulse, shape);
            Storyboard.SetTargetProperty(pulse, "Opacity");
            _skeletonPulse.Children.Add(pulse);
        }
        _skeletonPulse.Begin();
    }

    private StackPanel PaneFailed(string key)
    {
        var retry = new Button
        {
            Style = (Style)Application.Current.Resources["GlassButtonStyle"],
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Children =
                {
                    new FontIcon { Style = (Style)Application.Current.Resources["FaIcon"], Glyph = RefreshGlyph, FontSize = 11 },
                    new TextBlock { Text = Loc.Get("Linked_Retry"), VerticalAlignment = VerticalAlignment.Center },
                },
            },
        };
        // ReadAsync catches its own failures, so this handler does not throw.
        retry.Click += (_, _) =>
        {
            _ = ReadAsync(key);
            Refresh();
        };
        return new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            Margin = new Thickness(6, 12, 6, 0),
            Children =
            {
                new TextBlock
                {
                    Text = Loc.Get("Linked_FolderFailed"),
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Error),
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                },
                retry,
            },
        };
    }

    // ── rows ──────────────────────────────────────────────────────────

    /// <summary>A row of the left pane: the opener (tree rows only, when <paramref name="depth"/> is set),
    /// the box, the name with the folder's cover, which chooses the folder for the right pane, and the
    /// count once the folder is ticked and counted.</summary>
    private FolderRow LeftRow(DriveFolder folder, string label, int? depth)
    {
        var element = new Grid
        {
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(6 + (depth ?? 0) * 18, 0, 8, 0),
            ColumnSpacing = 6,
            Background = new SolidColorBrush(Colors.Transparent),
        };
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Button? opener = null;
        RotateTransform? arrow = null;
        if (depth is not null)
        {
            arrow = new RotateTransform();
            opener = new Button
            {
                Style = (Style)Application.Current.Resources["BareButtonStyle"],
                Width = 18,
                Height = 22,
                VerticalAlignment = VerticalAlignment.Center,
                Content = new FontIcon
                {
                    Style = (Style)Application.Current.Resources["FaIcon"],
                    Glyph = ChevronGlyph,
                    FontSize = 9,
                    Foreground = new SolidColorBrush(Dim),
                    RenderTransformOrigin = new(0.5, 0.5),
                    RenderTransform = arrow,
                },
            };
            opener.Click += (_, _) => Toggle(folder);
            element.Children.Add(opener);
        }

        var box = Box(label);
        Grid.SetColumn(box, 1);
        element.Children.Add(box);

        var thumb = new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        var name = new Grid();
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        name.Children.Add(thumb);
        var text = new TextBlock
        {
            Text = label,
            FontSize = 13,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(text, 1);
        name.Children.Add(text);
        var pick = new Button
        {
            Style = (Style)Application.Current.Resources["BareButtonStyle"],
            Content = name,
            Padding = new Thickness(2, 0, 2, 0),
        };
        pick.Click += (_, _) => Pick(folder);
        Grid.SetColumn(pick, 2);
        element.Children.Add(pick);

        var count = new TextBlock
        {
            FontSize = 11,
            Foreground = new SolidColorBrush(Dim),
            VerticalAlignment = VerticalAlignment.Center,
            Visibility = Visibility.Collapsed,
        };
        Grid.SetColumn(count, 3);
        element.Children.Add(count);

        var row = new FolderRow(folder, element, box)
        {
            Thumb = thumb,
            Count = count,
            Opener = opener,
            Arrow = arrow,
            Highlights = true,
        };
        Hook(row);
        element.PointerEntered += (_, _) =>
        {
            row.Hover = true;
            Paint(row);
        };
        element.PointerExited += (_, _) =>
        {
            row.Hover = false;
            Paint(row);
        };
        _rows.Add(row);
        return row;
    }

    /// <summary>A folder in the right pane: its box, and its name, which opens it in the pane.</summary>
    private FolderRow PaneFolderRow(DriveFolder folder, int index)
    {
        var element = PaneRowFrame(index);
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var box = Box(folder.Name);
        element.Children.Add(box);

        var inside = new Grid { ColumnSpacing = 8 };
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        inside.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        inside.Children.Add(new FontIcon
        {
            Style = (Style)Application.Current.Resources["FaIcon"],
            Glyph = FolderGlyph,
            FontSize = 12,
            Foreground = new SolidColorBrush(_brand.P2),
            VerticalAlignment = VerticalAlignment.Center,
        });
        var name = new TextBlock
        {
            Text = folder.Name,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(name, 1);
        inside.Children.Add(name);
        var go = new FontIcon
        {
            Style = (Style)Application.Current.Resources["FaIcon"],
            Glyph = ChevronGlyph,
            FontSize = 9,
            Foreground = new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(go, 2);
        inside.Children.Add(go);

        var open = new Button { Style = (Style)Application.Current.Resources["BareButtonStyle"], Content = inside };
        open.Click += (_, _) => Pick(folder);
        Grid.SetColumn(open, 1);
        element.Children.Add(open);

        var row = new FolderRow(folder, element, box);
        Hook(row);
        return row;
    }

    /// <summary>An audio file in the right pane: the track number and title read from its name, its format
    /// and its size. The whole name is in the tool tip.</summary>
    private static Grid TrackRow(DriveAudioFile file, int index)
    {
        var element = PaneRowFrame(index);
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        element.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        ToolTipService.SetToolTip(element, file.Name);

        element.Children.Add(new TextBlock
        {
            Text = file.Number?.ToString(CultureInfo.CurrentCulture) ?? "",
            FontSize = 11,
            Foreground = new SolidColorBrush(Dim),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        });
        var title = new TextBlock
        {
            Text = file.Title,
            FontSize = 12.5,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(title, 1);
        element.Children.Add(title);

        if (file.Format.Length > 0)
        {
            var chip = new Border
            {
                Padding = new Thickness(6, 1, 6, 1),
                CornerRadius = new CornerRadius(6),
                Background = new SolidColorBrush(Color.FromArgb(0x1A, 0xFF, 0xFF, 0xFF)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock { Text = file.Format, FontSize = 10, Foreground = new SolidColorBrush(Soft) },
            };
            Grid.SetColumn(chip, 2);
            element.Children.Add(chip);
        }

        var size = new TextBlock
        {
            Text = file.Size > 0 ? LinkedPickerText.Bytes(file.Size).Text : "",
            FontSize = 11,
            MinWidth = 52,
            Foreground = new SolidColorBrush(Dim),
            TextAlignment = TextAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(size, 3);
        element.Children.Add(size);
        return element;
    }

    /// <summary>The frame of a row in the right pane. Every other row has a faint stripe.</summary>
    private static Grid PaneRowFrame(int index) => new()
    {
        Height = 28,
        Padding = new Thickness(6, 0, 6, 0),
        CornerRadius = new CornerRadius(6),
        ColumnSpacing = 10,
        Background = new SolidColorBrush(index % 2 == 0 ? Stripe : Colors.Transparent),
    };

    /// <summary>A box without a label; the name beside it is a separate button. The screen reader reads
    /// <paramref name="label"/>.</summary>
    private static CheckBox Box(string label)
    {
        var box = new CheckBox
        {
            MinWidth = 0,
            MinHeight = 0,
            Width = 20,
            Padding = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new(0.5, 0.5),
            RenderTransform = new ScaleTransform(),
        };
        AutomationProperties.SetName(box, label);
        return box;
    }

    private void Hook(FolderRow row)
    {
        row.Box.Checked += (_, _) => Ticked(row);
        row.Box.Unchecked += (_, _) => Ticked(row);
    }

    // ── movement ──────────────────────────────────────────────────────

    /// <summary>Adds the arrival of <paramref name="element"/> to <paramref name="board"/>: it fades in and
    /// moves from the offset to its place. Rows come in one after another, and the twelfth and later all at
    /// once. Rows after <see cref="MovingRows"/> do not move.</summary>
    private static void Enter(Storyboard board, UIElement element, int index, double fromX, double fromY)
    {
        if (index >= MovingRows)
            return;
        var delay = TimeSpan.FromMilliseconds(Math.Min(index, 12) * 22);
        var move = element.RenderTransform as TranslateTransform ?? new TranslateTransform();
        element.RenderTransform = move;
        board.Children.Add(Frames(element, "Opacity", 0, 1, delay, 220));
        if (fromX != 0)
            board.Children.Add(Frames(move, "X", fromX, 0, delay, 220));
        if (fromY != 0)
            board.Children.Add(Frames(move, "Y", fromY, 0, delay, 220));
    }

    /// <summary>The tick grows and settles back.</summary>
    private static void Pop(CheckBox box)
    {
        if (box.RenderTransform is not ScaleTransform scale)
            return;
        var board = new Storyboard();
        foreach (var axis in new[] { "ScaleX", "ScaleY" })
        {
            var frames = new DoubleAnimationUsingKeyFrames();
            frames.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120)), Value = 1.18 });
            frames.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(250)), Value = 1 });
            Storyboard.SetTarget(frames, scale);
            Storyboard.SetTargetProperty(frames, axis);
            board.Children.Add(frames);
        }
        Play(board);
    }

    /// <summary>
    /// <paramref name="property"/> holds <paramref name="from"/> until <paramref name="delay"/>, then eases to
    /// <paramref name="to"/>. The first frame is at time zero, so a row that waits its turn is already
    /// hidden and does not show and then vanish. The value at rest is <paramref name="to"/>, so if the
    /// animation is ever stopped the element shows as it should.
    /// </summary>
    private static DoubleAnimationUsingKeyFrames Frames(DependencyObject target, string property, double from, double to, TimeSpan delay, double milliseconds)
    {
        var frames = new DoubleAnimationUsingKeyFrames();
        frames.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = from });
        if (delay > TimeSpan.Zero)
            frames.KeyFrames.Add(new DiscreteDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(delay), Value = from });
        frames.KeyFrames.Add(new EasingDoubleKeyFrame
        {
            KeyTime = KeyTime.FromTimeSpan(delay + TimeSpan.FromMilliseconds(milliseconds)),
            Value = to,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
        Storyboard.SetTarget(frames, target);
        Storyboard.SetTargetProperty(frames, property);
        return frames;
    }

    private static void Play(Storyboard board)
    {
        if (board.Children.Count > 0)
            Storyboards.Play(board);
    }

    // ── small helpers ─────────────────────────────────────────────────

    /// <summary>The folder the chosen folder is in: the drive itself for a folder at the top, and nothing
    /// for the root.</summary>
    private string? ParentName(DriveFolder? chosen)
    {
        if (chosen is null)
            return null;
        var path = chosen.Path.TrimEnd('/');
        var parent = path[..Math.Max(0, path.LastIndexOf('/'))];
        return parent.Length > 0 ? LinkedPickerText.NameOf(parent) : _name;
    }

    /// <summary>"Vinyl rips / 2024" for "/Vinyl rips/2024".</summary>
    private static string PathLabel(string path) => string.Join(" / ", path.Trim('/').Split('/'));

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A row with a box for <see cref="Folder"/>, and the parts of it that
    /// <see cref="Paint"/> draws from what is known.</summary>
    private sealed class FolderRow(DriveFolder folder, Grid element, CheckBox box)
    {
        public DriveFolder Folder { get; } = folder;
        public Grid Element { get; } = element;
        public CheckBox Box { get; } = box;
        public Border? Thumb { get; init; }
        public TextBlock? Count { get; init; }
        public Button? Opener { get; init; }
        public RotateTransform? Arrow { get; init; }

        /// <summary>Whether the row shows that it is the chosen folder, or under the pointer.</summary>
        public bool Highlights { get; init; }

        public bool Hover { get; set; }
    }
}
