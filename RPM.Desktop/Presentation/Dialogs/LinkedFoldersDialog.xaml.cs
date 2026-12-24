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
using RPM.Desktop.Presentation.Controls;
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
/// <para>The left pane holds the whole drive as a tree that reads one level each time a folder is opened.
/// While a folder is read, a small record turns in place of its arrow. Below the tree are the selected
/// folders, so a folder deep in the drive can be unselected without opening the tree. They are below it so
/// that selecting a folder never moves the tree. The right pane shows what is directly in the chosen folder:
/// its cover, its folders and its audio files, with a turning record while they are read. The foot adds up
/// the tracks under the selected folders.</para>
///
/// <para>Every wait says what it waits for: the drive or the folder by name, the count on the row of the
/// folder that is counted, and the save at the foot.</para>
///
/// <para>One read of a folder gives its folders, for the tree, and its files and cover, for the right
/// pane. The reads, the counts and the decoded covers are kept by folder id. <see cref="Refresh"/> draws the
/// whole window from them, and every row reads its tick, count, cover and highlight from them when it is
/// drawn. So it does not matter in which order the answers arrive: an answer for a folder that is no longer
/// chosen is kept for that folder and changes nothing on screen. The chosen folder is worked out each time
/// (<see cref="LinkedPickerText.Chosen"/>), never set when a read arrives.</para>
///
/// <para>A folder can be on screen three times: in the tree, in the selected folders and in the right pane.
/// Every box reads the same state from <see cref="LinkedFolderChoice"/>: not selected, partly selected, or
/// selected. A folder inside a selected one is selected with it and can be left out of it, and its box
/// cannot be changed while the selected one is counted.</para>
///
/// <para>A failed read of the root or of a folder opened in the tree is said once, at the top, with Try
/// again. The right pane says its own failure, and the foot says a count that failed,
/// each with its own Try again. Save sends the whole list. When the change removes tracks from the library,
/// it asks first, with the number from the cloud.</para>
///
/// <para>What arrives on its own schedule: each folder's read, each count, each cover decode and the
/// save. Each changes only its own entry and then calls <see cref="Refresh"/>. Nothing lands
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

    /// <summary>The most rows a pane makes before the window is drawn again. A folder can hold hundreds, and
    /// making them all at once holds the window still, so a click would seem to do nothing.</summary>
    private const int RowsPerFrame = 40;

    /// <summary>Long enough for the window to be drawn between two groups of rows.</summary>
    private static readonly TimeSpan Frame = TimeSpan.FromMilliseconds(16);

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

    /// <summary>The same for the questions Save asks about the library. They are apart from
    /// <see cref="_counting"/>, so Save does not wait for a large folder to be counted at the provider.</summary>
    private readonly SemaphoreSlim _asking = new(4);

    /// <summary>The count of each folder that was ticked or left out, with everything in it. A count is kept
    /// when the folder is unticked, so ticking it again does not count again.</summary>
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

    /// <summary>The open folders whose rows in the tree are not all made yet, by key.</summary>
    private readonly HashSet<string> _treeFilling = [];

    /// <summary>Set while <see cref="FillTreeAsync"/> waits to make more rows, so one wait runs.</summary>
    private bool _treeFillWaits;

    /// <summary>The rows of the selected folders, in the order they were selected.</summary>
    private readonly List<FolderRow> _selectedRows = [];

    private readonly List<FolderRow> _paneRows = [];

    /// <summary>The folder the person chose for the right pane, or null until they choose one.</summary>
    private DriveFolder? _picked;

    /// <summary>The key of the folder the right pane shows, worked out by the last <see cref="Refresh"/>.</summary>
    private string _chosenKey = Root;

    /// <summary>The folder and the read the right pane's rows were made for. They are made again when
    /// either changes.</summary>
    private (string Key, FolderRead? Read)? _paneShown;

    /// <summary>Goes up each time the right pane's rows are made again, so a <see cref="FillPaneAsync"/> for
    /// the folder before stops.</summary>
    private int _paneFill;

    /// <summary>Set from the choice of a large folder until its first rows are in the right pane.</summary>
    private bool _paneWaits;

    /// <summary>What the foot says in place of the total: the folder limit, or a save that failed.</summary>
    private string? _notice;

    /// <summary>The movement of the bar at the foot. It runs until it is stopped, so it is held here to be
    /// stopped.</summary>
    private Storyboard? _barSweep;

    /// <summary>Set while the boxes are made to follow the choice, so they do not change it again.</summary>
    private bool _following;

    private bool _saved;

    /// <summary>Set while Save counts the folders it removes and sends the list. The foot says so.</summary>
    private bool _saving;

    /// <summary>Set from a click on Save until that save ends, also while its question waits. Save is off for
    /// that time (<see cref="ShowSave"/>).</summary>
    private bool _saveRunning;

    private LinkedFoldersDialog(LinkedStorageService service, LinkedSourceEntry entry)
    {
        _service = service;
        _entry = entry;
        _name = LinkedProviders.Name(entry.Provider);
        _brand = LinkedBrand.Of(entry.Provider);
        _choice = new LinkedFolderChoice(entry.Folders, entry.Excluded);

        InitializeComponent();
        PaintBrand();
        Shell.Title = _name;
        Shell.AttachResize(this, minWidth: 640, minHeight: 480, maxWidth: 980, defaultHeight: 640, defaultWidth: 900);
        AccountText.Text = entry.AccountName ?? "";
        AccountText.Visibility = Shown(!string.IsNullOrEmpty(entry.AccountName));
        SelectedHeading.Text = Loc.Get("Linked_Selected").ToUpper(CultureInfo.CurrentCulture);
        AllFoldersHeading.Text = Loc.Get("Linked_AllFolders").ToUpper(CultureInfo.CurrentCulture);
        ShowSave();

        this.WhenFirstLoaded((_, _) =>
        {
            _ = ReadRootAsync();
            Refresh();
        });
        this.WhenFinished((_, _) =>
        {
            _stop.Cancel();
            ShowBar(false);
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

        if (_brand.Logo != LinkedLogo.None)
        {
            BrandLogo.Logo = _brand.Logo;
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
            Resources["CheckBoxCheckBackgroundFillIndeterminate" + state] = tick;
            Resources["CheckBoxCheckBackgroundStrokeIndeterminate" + state] = tick;
        }

        // A box that cannot be changed for a moment keeps the colour and a clear tick. The platform's grey
        // for it looks like a folder that is not selected.
        var locked = new SolidColorBrush(LinkedBrand.Mix(_brand.P1, Night, 0.65));
        var lockedTick = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
        foreach (var state in new[] { "Checked", "Indeterminate" })
        {
            Resources["CheckBoxCheckBackgroundFill" + state + "Disabled"] = locked;
            Resources["CheckBoxCheckBackgroundStroke" + state + "Disabled"] = locked;
            Resources["CheckBoxCheckGlyphForeground" + state + "Disabled"] = lockedTick;
        }

        var none = new LinearGradientBrush { StartPoint = new(0, 0), EndPoint = new(1, 1) };
        none.GradientStops.Add(new GradientStop { Color = LinkedBrand.Mix(_brand.P1, Night, 0.55), Offset = 0 });
        none.GradientStops.Add(new GradientStop { Color = LinkedBrand.Mix(_brand.P2, Night, 0.35), Offset = 1 });
        CoverPlaceholder.Background = none;
    }

    // ── reads ─────────────────────────────────────────────────────────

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
    /// the tree shows where it is: a folder chosen from the selected folders can be deep in the drive. Its
    /// read is the same one, so opening costs nothing more.</summary>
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
    /// that is read, so a folder picked from the selected folders is revealed as the levels above it
    /// arrive.</summary>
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

    // Each read catches its own failures, so this handler does not throw.
    private void Retry_Click(object sender, RoutedEventArgs e)
    {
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

    /// <summary>The box of a row was clicked. A selected folder is deselected, and any other folder is
    /// selected, also a partly selected one. A row of the selected folders is always deselected: it is there
    /// to take the folder out of the list. This is read from the choice and not from the box, because a click
    /// turns a partly selected box off. A change the choice refuses is said at the foot, and
    /// <see cref="Refresh"/> sets the box back.</summary>
    private void Ticked(FolderRow row)
    {
        if (_following)
            return;
        // The list is on its way to the cloud, so a change now would be shown and not saved.
        if (_saving)
        {
            Refresh();
            return;
        }
        _notice = null;
        if (_selectedRows.Contains(row) || _choice.Of(row.Folder) == FolderSelection.Full)
        {
            if (!_choice.Deselect(row.Folder))
                _notice = _choice.CanLeaveOut
                    ? Loc.Format("Linked_LeaveOutLimit", LinkedFolderChoice.MaxLeftOut)
                    : Loc.Format("Linked_CannotLeaveOut", LinkedPickerText.NameOf(_choice.Around(row.Folder)!.Path));
        }
        else if (_choice.Select(row.Folder))
        {
            Pop(row.Box);
        }
        else
        {
            _notice = Loc.Format("Linked_FolderLimit", LinkedFolderChoice.MaxFolders);
        }
        Refresh();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (_saveRunning || !LinkedFolderChoice.CanSave(_choice.Ticked, _entry.Folders))
            return;
        _saveRunning = true;
        ShowSave();
        _notice = null;
        Saving(true);
        try
        {
            var ticked = _choice.Ticked.ToList();
            var leftOut = _choice.LeftOut.ToList();

            // Nothing ticked asks about the whole account, so no folder needs counting.
            var removed = new List<(LinkedFolder Folder, int Tracks)>();
            if (ticked.Count > 0)
                foreach (var folder in _choice.Removed(_entry.Folders))
                {
                    // The folders inside it that are still selected keep their tracks.
                    var counts = await Task.WhenAll(
                        _choice.Within(folder).Select(kept => kept.Path).Prepend(folder.Path).Select(LibraryCountAsync));
                    removed.Add((folder, Math.Max(0, counts[0] - counts.Skip(1).Sum())));
                }

            if (LinkedFolderChoice.Question(ticked, removed, _entry.TrackCount, _name) is { } question)
            {
                // Nothing is being saved while the question waits for the person.
                Saving(false);
                if (await PromptDialog.ShowAsync(
                        XamlRoot, Loc.Format("Linked_FoldersTitle", _name), question.Text,
                        primaryText: Loc.Get("Linked_Remove"),
                        closeText: Loc.Get("Common_Cancel")) != ContentDialogResult.Primary)
                    return;
                Saving(true);
            }

            await _service.SaveFoldersAsync(_entry.Provider, ticked, leftOut, _stop.Token);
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
        }
        finally
        {
            _saveRunning = false;
            ShowSave();
            Saving(false);
        }
    }

    /// <summary>How many tracks the library holds from under <paramref name="path"/>.</summary>
    private async Task<int> LibraryCountAsync(string path)
    {
        await _asking.WaitAsync(_stop.Token);
        try
        {
            return await _service.CountAsync(_entry.Provider, path, _stop.Token);
        }
        finally
        {
            _asking.Release();
        }
    }

    private void Saving(bool saving)
    {
        _saving = saving;
        ShowTotal();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Hide();

    /// <summary>Save is off while a save runs, and while nothing is ticked for an account with no folders saved,
    /// because that save would add no music (<see cref="LinkedFolderChoice.CanSave"/>). The foot says why
    /// (Linked_ReadsNone).</summary>
    private void ShowSave() =>
        SaveButton.IsEnabled = !_saveRunning && LinkedFolderChoice.CanSave(_choice.Ticked, _entry.Folders);

    // ── drawing ───────────────────────────────────────────────────────

    /// <summary>
    /// Starts what the window needs and is not running (the chosen folder's read, the reads of open
    /// folders, the count of each ticked or left-out folder), then draws the whole window from what is known.
    /// </summary>
    private void Refresh()
    {
        // An answer that was waiting on the dispatcher when the window closed draws nothing and starts
        // nothing, such as the moving bar, which would then run with nobody to stop it.
        if (_stop.IsCancellationRequested)
            return;

        var chosen = LinkedPickerText.Chosen(_picked, _entry);
        _chosenKey = chosen?.Id ?? Root;

        if (_reads[_chosenKey] is null)
            _ = ReadAsync(_chosenKey);
        foreach (var id in _open.ToList())
            if (_reads[id] is null)
                _ = ReadAsync(id);
        foreach (var folder in _choice.Ticked.Concat(_choice.LeftOut).ToList())
            if (!_tallies.ContainsKey(folder.Id))
                _ = CountAsync(folder);

        ShowReads();
        SyncTree();
        SyncSelected();
        foreach (var row in _rows)
            Paint(row);
        ShowPane(chosen);
        ShowTotal();
        ShowSave();
    }

    /// <summary>The line at the top when a read failed, the tree when its top level could be read, and the
    /// small record by the tree's heading while that top level is read.</summary>
    private void ShowReads()
    {
        var rootFailed = _reads[Root] is FolderRead.Failed;
        var view = LinkedFoldersView.For((rootFailed ? 1 : 0) + _openFailed.Count, rootFailed);
        ReadFailedPanel.Visibility = Shown(view.Failed);

        AllFoldersHeading.Visibility = Shown(view.Tree);
        TreePanel.Visibility = Shown(view.Tree);

        var rootReading = _reads[Root] is null or FolderRead.Reading;
        RootLoader.Spinning = rootReading;
        RootLoading.Visibility = Shown(rootReading);
        RootLoadingText.Text = Loc.Format("Linked_ReadingFolder", _name);
    }

    /// <summary>
    /// Makes the selected folders at the bottom of the left pane match the selection, in the order the
    /// folders were selected. Rows that stay are not taken out, so the one with the keyboard focus keeps it.
    /// A new row moves in. With nothing selected, a line says to select folders in the tree above.
    /// </summary>
    private void SyncSelected()
    {
        var kept = new Dictionary<string, FolderRow>();
        foreach (var row in _selectedRows)
            kept.TryAdd(row.Folder.Id, row);
        _selectedRows.Clear();

        foreach (var folder in _choice.Ticked)
        {
            if (!kept.Remove(folder.Id, out var row))
                row = LeftRow(new DriveFolder(folder.Id, folder.Path, LinkedPickerText.NameOf(folder.Path)),
                    PathLabel(folder.Path), depth: null);
            _selectedRows.Add(row);
        }
        foreach (var gone in kept.Values)
            _rows.Remove(gone);

        var arrived = Place(SelectedPanel.Children, [.. _selectedRows.Select(row => (UIElement)row.Element)]);
        var board = new Storyboard();
        for (var i = 0; i < arrived.Count; i++)
            Enter(board, arrived[i], i, fromX: -8, fromY: 0);
        Play(board);

        SelectedNote.Visibility = Shown(_selectedRows.Count == 0);
    }

    /// <summary>Puts <paramref name="wanted"/> in <paramref name="children"/>, in order. Elements that are
    /// not wanted are taken out, and elements that are already there are moved only when the order
    /// changed.</summary>
    /// <returns>The elements that were not there before.</returns>
    private static List<UIElement> Place(UIElementCollection children, List<UIElement> wanted)
    {
        var keep = new HashSet<UIElement>(wanted);
        for (var i = children.Count - 1; i >= 0; i--)
            if (!keep.Contains(children[i]))
                children.RemoveAt(i);

        var added = new List<UIElement>();
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < children.Count && ReferenceEquals(children[i], wanted[i]))
                continue;
            var at = children.IndexOf(wanted[i]);
            if (at >= 0)
                children.RemoveAt(at);
            else
                added.Add(wanted[i]);
            children.Insert(i, wanted[i]);
        }
        return added;
    }

    /// <summary>
    /// Makes the tree's rows match the levels read so far and the open folders. Rows that stay are not
    /// taken out of the panel, so the one with the keyboard focus keeps it. New rows move in.
    /// </summary>
    private void SyncTree()
    {
        var first = _treeFilling.Count == 0;
        _treeFilling.Clear();
        var made = 0;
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
                {
                    if (made == RowsPerFrame)
                    {
                        _treeFilling.Add(key);
                        continue;
                    }
                    made++;
                    _treeRows[folder.Id] = row = LeftRow(folder, folder.Name, depth);
                }
                wanted.Add(row.Element);
                if (_open.Contains(folder.Id))
                    Add(folder.Id, depth + 1);
            }
        }
        Add(Root, 0);

        // A row further down moves up only if a level came back in another order.
        var arrived = Place(TreePanel.Children, wanted);
        if (first)
        {
            var board = new Storyboard();
            for (var i = 0; i < arrived.Count; i++)
                Enter(board, arrived[i], i, fromX: -8, fromY: 0);
            Play(board);
        }

        if (_treeFilling.Count > 0 && !_treeFillWaits)
            _ = FillTreeAsync();
    }

    /// <summary>Makes the next rows of the tree after the window is drawn.</summary>
    private async Task FillTreeAsync()
    {
        _treeFillWaits = true;
        await Task.Delay(Frame);
        _treeFillWaits = false;
        Refresh();
    }

    /// <summary>Draws one row from what is known about its folder: its tick, its count, its cover, whether
    /// it is open, and whether it is the chosen folder.</summary>
    private void Paint(FolderRow row)
    {
        var id = row.Folder.Id;
        var ticked = _choice.IsTicked(id);
        bool? box = _choice.Of(row.Folder) switch
        {
            FolderSelection.Full => true,
            FolderSelection.Partial => null,
            _ => false,
        };
        if (row.Box.IsChecked != box)
        {
            _following = true;
            try
            {
                row.Box.IsChecked = box;
            }
            finally
            {
                _following = false;
            }
        }

        // The box still shows that the folder is selected with the one around it.
        row.Box.IsEnabled = _choice.Around(row.Folder) is not { } around
            || _tallies.GetValueOrDefault(around.Id) is not TallyState.Counting;

        // One record at a time on a row: the count's waits until the folder itself is read.
        var busy = row.Opener is not null && (_reads[id] is FolderRead.Reading || _treeFilling.Contains(id));
        if (row.Count is { } count)
        {
            var tally = ticked
                ? LinkedPickerText.TallyOf(new LinkedFolder(id, row.Folder.Path), _choice.Ticked, _choice.LeftOut, _tallies)
                : null;
            var said = LinkedPickerText.RowCount(tally);
            count.Text = said?.Text ?? "";
            count.Visibility = Shown(said is not null);
            row.TurnCounting(!busy && tally is TallyState.Counting);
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
            var reading = read is FolderRead.Reading;
            opener.Opacity = empty ? 0 : 1;
            opener.IsEnabled = !empty && !reading;
            arrow.Angle = open ? 90 : 0;
            if (row.Chevron is { } chevron)
                chevron.Visibility = Shown(!busy);
            row.TurnReading(busy);
            if (row.SaidOpen != open)
            {
                row.SaidOpen = open;
                var said = Loc.Get(open ? "Playlists_Collapse" : "Playlists_Expand");
                AutomationProperties.SetName(opener, said);
                ToolTipService.SetToolTip(opener, said);
            }
        }

        if (row.Highlights)
        {
            var colour = id == _chosenKey ? Color.FromArgb(0x4D, _brand.P1.R, _brand.P1.G, _brand.P1.B)
                : row.Hover ? Hover
                : Colors.Transparent;
            if (row.Colour != colour)
            {
                row.Colour = colour;
                row.Element.Background = new SolidColorBrush(colour);
            }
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

        if (_paneShown is not { } shown || shown.Key != key || !Equals(shown.Read, read))
        {
            _paneShown = (key, read);
            MakePane(key, read);
        }
        PaneLoadingText.Text = Loc.Format("Linked_ReadingFolder", chosen?.Name ?? _name);
        ShowPaneLoading();
    }

    /// <summary>The turning record in the right pane, while the chosen folder is read and until the first
    /// rows of a large one are made.</summary>
    private void ShowPaneLoading()
    {
        var loading = _paneWaits || _reads[_chosenKey] is null or FolderRead.Reading;
        PaneLoader.Spinning = loading;
        PaneLoading.Visibility = Shown(loading);
    }

    /// <summary>Makes the right pane's rows again for the folder <paramref name="key"/>.</summary>
    private void MakePane(string key, FolderRead? read)
    {
        var fill = ++_paneFill;
        _paneWaits = false;

        foreach (var row in _paneRows)
            _rows.Remove(row);
        _paneRows.Clear();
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

            case FolderRead.Done { Contents: var done } when done.Folders.Count + done.Files.Count <= RowsPerFrame:
                AddPaneRows(done, 0);
                break;

            case FolderRead.Done { Contents: var done }:
                _paneWaits = true;
                _ = FillPaneAsync(done, fill);
                break;

            // Still being read: PaneLoading shows over the empty list.
        }
    }

    /// <summary>Makes the rows of a large folder, a group at a time. The first wait lets the window show
    /// the folder's name, its highlight and the turning record before any row is made.</summary>
    private async Task FillPaneAsync(DriveContents contents, int fill)
    {
        for (var from = 0; from < contents.Folders.Count + contents.Files.Count; from += RowsPerFrame)
        {
            await Task.Delay(Frame);
            if (fill != _paneFill || _stop.IsCancellationRequested)
                return;
            AddPaneRows(contents, from);
            _paneWaits = false;
            ShowPaneLoading();
        }
    }

    /// <summary>Adds the next <see cref="RowsPerFrame"/> rows of the right pane, from the row
    /// <paramref name="from"/>: the folders, then the audio files.</summary>
    private void AddPaneRows(DriveContents contents, int from)
    {
        var board = new Storyboard();
        var folders = contents.Folders.Count;
        var end = Math.Min(from + RowsPerFrame, folders + contents.Files.Count);
        for (var index = from; index < end; index++)
        {
            Grid element;
            if (index < folders)
            {
                var row = PaneFolderRow(contents.Folders[index], index);
                _rows.Add(row);
                _paneRows.Add(row);
                Paint(row);
                element = row.Element;
            }
            else
            {
                element = TrackRow(contents.Files[index - folders], index);
            }
            ContentPanel.Children.Add(element);
            Enter(board, element, index, fromX: 0, fromY: 4);
        }
        Play(board);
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
    /// Try again when a count failed. A save that runs, the folder limit or a failed save is said in its
    /// place.</summary>
    private void ShowTotal()
    {
        if (_stop.IsCancellationRequested)
            return;

        if (_saving)
        {
            TotalText.Text = Loc.Get("Linked_Saving");
            TotalText.Foreground = new SolidColorBrush(Soft);
            ShowBar(true);
            CountRetryButton.Visibility = Visibility.Collapsed;
            return;
        }

        if (_notice is { } notice)
        {
            TotalText.Text = notice;
            TotalText.Foreground = new SolidColorBrush(Error);
            ShowBar(false);
            CountRetryButton.Visibility = Visibility.Collapsed;
            return;
        }

        var total = LinkedPickerText.Total(_choice.Ticked, _choice.LeftOut, _tallies);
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

        Button? opener = null;
        RotateTransform? arrow = null;
        FontIcon? chevron = null;
        Grid? openCell = null;
        if (depth is not null)
        {
            arrow = new RotateTransform();
            chevron = new FontIcon
            {
                Style = (Style)Application.Current.Resources["FaIcon"],
                Glyph = ChevronGlyph,
                FontSize = 9,
                Foreground = new SolidColorBrush(Dim),
                RenderTransformOrigin = new(0.5, 0.5),
                RenderTransform = arrow,
            };
            openCell = new Grid { Children = { chevron } };
            opener = new Button
            {
                Style = (Style)Application.Current.Resources["BareButtonStyle"],
                Width = 18,
                Height = 22,
                VerticalAlignment = VerticalAlignment.Center,
                Content = openCell,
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
        // The button fills the row from the box to the end, with the count in it, so a click anywhere on
        // the row chooses the folder.
        var name = new Grid { Background = new SolidColorBrush(Colors.Transparent) };
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        name.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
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
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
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
        var countCell = new Grid { Margin = new Thickness(6, 0, 0, 0), Children = { count } };
        Grid.SetColumn(countCell, 2);
        name.Children.Add(countCell);

        var row = new FolderRow(folder, element, box)
        {
            Thumb = thumb,
            Count = count,
            CountCell = countCell,
            Opener = opener,
            Arrow = arrow,
            Chevron = chevron,
            OpenCell = openCell,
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

        var inside = new Grid { ColumnSpacing = 8, Background = new SolidColorBrush(Colors.Transparent) };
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

        var open = new Button
        {
            Style = (Style)Application.Current.Resources["BareButtonStyle"],
            Content = inside,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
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
        public Grid? CountCell { get; init; }
        public Button? Opener { get; init; }
        public RotateTransform? Arrow { get; init; }
        public FontIcon? Chevron { get; init; }
        public Grid? OpenCell { get; init; }

        /// <summary>Whether the row shows that it is the chosen folder, or under the pointer.</summary>
        public bool Highlights { get; init; }

        public bool Hover { get; set; }

        /// <summary>What the row was last drawn with, so an unchanged row is not written to again.</summary>
        public bool? SaidOpen { get; set; }
        public Color? Colour { get; set; }

        private RecordSpinner? _reading;
        private RecordSpinner? _counting;

        /// <summary>The record in place of the arrow while the folder is read.</summary>
        public void TurnReading(bool turning) => Turn(ref _reading, OpenCell, turning);

        /// <summary>The record in place of the count while the folder is counted.</summary>
        public void TurnCounting(bool turning) => Turn(ref _counting, CountCell, turning);

        // Made the first time it turns: most rows never need one, and a record is many elements.
        private static void Turn(ref RecordSpinner? spinner, Grid? cell, bool turning)
        {
            if (spinner is null && turning && cell is not null)
            {
                spinner = new RecordSpinner { Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center };
                cell.Children.Add(spinner);
            }
            if (spinner is not null)
                spinner.Spinning = turning;
        }
    }
}
