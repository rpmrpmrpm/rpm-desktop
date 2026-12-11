using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Cloud.Linked;
using RPM.Core.Diagnostics;
using RPM.Desktop.Presentation.Settings;
using RPM.Desktop.Services.Cloud;
using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Dialogs;

/// <summary>
/// Chooses the folders rpm reads in a linked Dropbox or OneDrive.
///
/// <para>The top list holds the folders rpm reads now, then the folders the cloud suggests because they
/// hold music. The suggestions can take 10 seconds on OneDrive, so they arrive after the dialog opens.
/// Below is the whole drive as a tree that loads one level each time a folder is opened.</para>
///
/// <para>A folder can be on screen twice, in the top list and in the tree. Both boxes show the same tick:
/// the tick is kept in <see cref="LinkedFolderChoice"/> by folder id, and every box of that id follows a
/// change.</para>
///
/// <para>Save sends the whole list. When the change removes tracks from the library, it asks first, with
/// the number from the cloud.</para>
///
/// <para>A read that fails is said once, at the top, with Try again, which runs every failed read again.
/// A section whose read failed and that has nothing to show is left out (see
/// <see cref="LinkedFoldersView"/>). The line under the list says only what Save and the folder limit
/// report.</para>
/// </summary>
public sealed partial class LinkedFoldersDialog : ContentDialog
{
    private const string ArrowClosed = "\uf054";
    private const string ArrowOpen = "\uf078";

    private readonly LinkedStorageService _service;
    private readonly LinkedSourceEntry _entry;
    private readonly string _name;
    private readonly LinkedFolderChoice _choice;

    /// <summary>Cancelled when the dialog is finished, so no load lands after it.</summary>
    private readonly CancellationTokenSource _stop = new();

    /// <summary>Every box on screen, by folder id. A folder can have two.</summary>
    private readonly Dictionary<string, List<CheckBox>> _boxes = [];

    /// <summary>The boxes of the top list, which is drawn again when the suggestions arrive.</summary>
    private readonly List<(string Id, CheckBox Box)> _shortlistBoxes = [];

    /// <summary>The loads that failed. Try again runs them again.</summary>
    private readonly List<Func<Task>> _failed = [];

    /// <summary>The suggested folders, or null while they load.</summary>
    private IReadOnlyList<DriveFolder>? _suggested;

    private bool _suggestFailed;

    private bool _rootFailed;

    /// <summary>Set while the boxes of one folder are made to follow a change, so they do not change the
    /// choice again.</summary>
    private bool _following;

    private bool _saved;

    private LinkedFoldersDialog(LinkedStorageService service, LinkedSourceEntry entry)
    {
        _service = service;
        _entry = entry;
        _name = LinkedProviders.Name(entry.Provider);
        _choice = new LinkedFolderChoice(entry.Folders);

        InitializeComponent();
        Shell.Title = Loc.Format("Linked_FoldersTitle", _name);
        Shell.AttachResize(this, minWidth: 480, minHeight: 420, maxWidth: 820, defaultHeight: 600);

        RenderShortlist();
        this.WhenFirstLoaded((_, _) =>
        {
            _ = LoadSuggestedAsync();
            _ = LoadRootAsync();
        });
        this.WhenFinished((_, _) => _stop.Cancel());
    }

    /// <summary>Opens the picker for <paramref name="entry"/>. True when the folders were saved.</summary>
    public static async Task<bool> ShowAsync(XamlRoot root, LinkedStorageService service, LinkedSourceEntry entry)
    {
        var dialog = new LinkedFoldersDialog(service, entry) { XamlRoot = root };
        await DialogHost.ShowAsync(dialog);
        return dialog._saved;
    }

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
            Failed(LoadSuggestedAsync);
        }
        RenderShortlist();
    }

    private void RenderShortlist()
    {
        foreach (var (id, box) in _shortlistBoxes)
            _boxes[id].Remove(box);
        _shortlistBoxes.Clear();
        ShortlistPanel.Children.Clear();

        foreach (var folder in LinkedFolderChoice.Shortlist(_entry.Folders, _suggested ?? []))
        {
            var box = Box(folder, folder.Path);
            _shortlistBoxes.Add((folder.Id, box));
            ShortlistPanel.Children.Add(box);
        }

        ShowReads();
    }

    /// <summary>Shows what the reads so far allow: the line at the top when one failed, and each section
    /// that has something to show.</summary>
    private void ShowReads()
    {
        var view = LinkedFoldersView.For(_failed.Count, _suggestFailed, _rootFailed, _suggested, _shortlistBoxes.Count);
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

        static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadRootAsync()
    {
        _rootFailed = false;
        ShowReads();
        try
        {
            var folders = (await _service.ContentsAsync(_entry.Provider, null, _stop.Token)).Folders;
            TreePanel.Children.Clear();
            foreach (var folder in folders)
                TreePanel.Children.Add(Node(folder));
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Scope.Said("linked", $"the {_entry.Provider} folders could not be read: {ex.Message}");
            _rootFailed = true;
            Failed(LoadRootAsync);
        }
    }

    /// <summary>A folder in the tree: an arrow that opens it, its box, and its folders under it once
    /// opened.</summary>
    private UIElement Node(DriveFolder folder)
    {
        var node = new StackPanel();
        var children = new StackPanel { Margin = new Thickness(22, 0, 0, 0), Spacing = 2, Visibility = Visibility.Collapsed };

        var arrow = new FontIcon
        {
            Style = (Style)Application.Current.Resources["FaIcon"],
            Glyph = ArrowClosed,
            FontSize = 10,
            Foreground = Brush(0x99, 0xFF, 0xFF, 0xFF),
        };
        var opener = new Button
        {
            Style = (Style)Application.Current.Resources["BareButtonStyle"],
            Content = arrow,
            Width = 22,
            Height = 22,
            VerticalAlignment = VerticalAlignment.Center,
        };

        var loaded = false;
        async Task OpenAsync()
        {
            children.Visibility = Visibility.Visible;
            arrow.Glyph = ArrowOpen;
            if (loaded)
                return;

            // Set before the read, so a second click does not read the level twice.
            loaded = true;
            opener.IsEnabled = false;
            try
            {
                var folders = (await _service.ContentsAsync(_entry.Provider, folder.Id, _stop.Token)).Folders;
                foreach (var child in folders)
                    children.Children.Add(Node(child));
                // A folder with no folders in it has nothing to open.
                if (folders.Count == 0)
                    opener.Opacity = 0;
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                Scope.Said("linked", $"a {_entry.Provider} folder could not be read: {ex.Message}");
                loaded = false;
                children.Visibility = Visibility.Collapsed;
                arrow.Glyph = ArrowClosed;
                Failed(OpenAsync);
            }
            finally
            {
                opener.IsEnabled = true;
            }
        }

        // A click handler must not throw: on WinUI an exception there ends the app. OpenAsync catches
        // its own failures.
        opener.Click += async (_, _) =>
        {
            if (children.Visibility == Visibility.Visible)
            {
                children.Visibility = Visibility.Collapsed;
                arrow.Glyph = ArrowClosed;
                return;
            }
            await OpenAsync();
        };

        var row = new Grid { ColumnSpacing = 4 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(opener);
        var box = Box(folder, folder.Name);
        Grid.SetColumn(box, 1);
        row.Children.Add(box);

        node.Children.Add(row);
        node.Children.Add(children);
        return node;
    }

    /// <summary>A box for <paramref name="folder"/>. Its tick is read from the choice when it is made,
    /// and kept the same as every other box of the folder.</summary>
    private CheckBox Box(DriveFolder folder, string text)
    {
        var box = new CheckBox
        {
            Content = new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 },
            IsChecked = _choice.IsTicked(folder.Id),
            MinHeight = 0,
            Padding = new Thickness(6, 0, 0, 0),
        };
        if (!_boxes.TryGetValue(folder.Id, out var same))
            _boxes[folder.Id] = same = [];
        same.Add(box);

        void Changed(object sender, RoutedEventArgs e)
        {
            if (_following)
                return;
            var ticked = box.IsChecked == true;
            if (!_choice.Set(folder, ticked))
            {
                // The box was ticked by the click, so it is unticked again below with the others.
                ticked = false;
                ShowNotice(Loc.Format("Linked_FolderLimit", LinkedFolderChoice.MaxFolders));
            }
            _following = true;
            try
            {
                foreach (var other in _boxes[folder.Id])
                    other.IsChecked = ticked;
            }
            finally
            {
                _following = false;
            }
        }
        box.Checked += Changed;
        box.Unchecked += Changed;
        return box;
    }

    private void Failed(Func<Task> load)
    {
        _failed.Add(load);
        ShowReads();
    }

    private void ShowNotice(string text)
    {
        NoticeText.Text = text;
        NoticeText.Visibility = Visibility.Visible;
    }

    // The loads run side by side, so a slow read of the suggestions does not hold back the tree. Each load
    // catches its own failures, so this handler does not throw.
    private void Retry_Click(object sender, RoutedEventArgs e)
    {
        var again = _failed.ToList();
        _failed.Clear();
        ShowReads();
        foreach (var load in again)
            _ = load();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        SaveButton.IsEnabled = false;
        NoticeText.Visibility = Visibility.Collapsed;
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
            ShowNotice(Loc.Get("Linked_SaveFailed"));
        }
        finally
        {
            SaveButton.IsEnabled = true;
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => Hide();

    private static SolidColorBrush Brush(byte a, byte r, byte g, byte b) =>
        new(Windows.UI.Color.FromArgb(a, r, g, b));
}
