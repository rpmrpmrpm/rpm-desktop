using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RPM.Desktop.Presentation.Dialogs;
using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Settings;

/// <summary>
/// A library whose files are kept as they are: the line that says so, the button that lets rpm organise
/// them instead, and the actions on this page that would change the files, turned off.
/// </summary>
public sealed partial class LibrarySettingsPage
{
    private void ShowKept()
    {
        var kept = _library.IsOpen && _library.KeepsFiles;
        KeptPanel.Visibility = kept ? Visibility.Visible : Visibility.Collapsed;
        BackfillButton.IsEnabled = !kept;
        ToolTipService.SetToolTip(BackfillButton, kept ? Loc.Get("Kept_Unavailable") : null);
        _ = ShowKeptOfflineAsync();
    }

    /// <summary>
    /// The line in the import card for tracks kept in their current location that are hidden because
    /// their drive is not connected, with a button that removes them from the
    /// collection. Shown only when there are some. The count is read off the UI thread.
    /// </summary>
    private async Task ShowKeptOfflineAsync()
    {
        var hidden = await HiddenKeptAsync();
        if (hidden is not { Ids.Count: > 0 } found)
        {
            KeptOfflineRow.Visibility = Visibility.Collapsed;
            return;
        }
        KeptOfflineText.Text = found.Ids.Count == 1
            ? Loc.Get("Settings_KeptOfflineOne")
            : Loc.Format("Settings_KeptOffline", found.Ids.Count);
        KeptOfflineRow.Visibility = Visibility.Visible;
    }

    /// <summary>The hidden kept rows of the library open now, with that library's database. Null when no
    /// library of this computer is open, or it closed while they were read.</summary>
    private async Task<(RPM.Core.Library.LibraryDatabase Db, IReadOnlyList<long> Ids)?> HiddenKeptAsync()
    {
        if (!_library.IsOpen || _library.IsPeerView)
            return null;
        var db = _library.Db;
        try
        {
            var ids = await Task.Run(db.HiddenOutsideIds);
            return StillOpen(db) ? (db, ids) : null;
        }
        catch (ObjectDisposedException)
        {
            return null;   // Another library was opened while the rows were read.
        }
    }

    /// <summary>Whether <paramref name="db"/> is still the library open now.</summary>
    private bool StillOpen(RPM.Core.Library.LibraryDatabase db) =>
        _library.IsOpen && !_library.IsPeerView && ReferenceEquals(db, _library.Db);

    /// <summary>Removes the tracks the line counts, after asking. Only the rows counted, and only those
    /// still hidden when they are removed: a drive connected while the dialog was open keeps its rows.</summary>
    private async void OnRemoveKeptOffline(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null || await HiddenKeptAsync() is not { Ids.Count: > 0 } hidden)
        {
            await ShowKeptOfflineAsync();
            return;
        }

        var action = Loc.Get("Delete_RemoveKept");
        var answer = await PromptDialog.ShowAsync(
            XamlRoot,
            action,
            hidden.Ids.Count == 1
                ? Loc.Get("Settings_KeptOfflineRemoveOne")
                : Loc.Format("Settings_KeptOfflineRemove", hidden.Ids.Count),
            primaryText: action,
            closeText: Loc.Get("Common_Cancel"),
            defaultButton: ContentDialogButton.Close);
        if (answer != ContentDialogResult.Primary)
            return;

        RemoveKeptOfflineButton.IsEnabled = false;
        try
        {
            if (StillOpen(hidden.Db) && await Task.Run(() => hidden.Db.RemoveHiddenOutside(hidden.Ids)) > 0)
                _library.NotifyChanged();
        }
        catch (ObjectDisposedException)
        {
            // Another library was opened while the dialog was up. Nothing of this one is removed.
        }
        finally
        {
            RemoveKeptOfflineButton.IsEnabled = true;
            await ShowKeptOfflineAsync();
        }
    }

    /// <summary>The line under the music folder: amber for a problem, the page's quiet white otherwise.</summary>
    private void SayFolder(string text, bool problem)
    {
        FolderStatus.Text = text;
        FolderStatus.Foreground = new Microsoft.UI.Xaml.Media.SolidColorBrush(problem
            ? Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xD4, 0x66)
            : Windows.UI.Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF));
    }

    private async void OnOrganiseKept(object sender, RoutedEventArgs e)
    {
        var answer = await PromptDialog.ShowAsync(
            XamlRoot,
            Loc.Get("ExistingMusic_Organise"),
            Loc.Get("Settings_OrganiseKeptConfirm"),
            primaryText: Loc.Get("Settings_OrganiseKeptConfirmButton"),
            closeText: Loc.Get("Common_Cancel"));
        if (answer != ContentDialogResult.Primary)
            return;

        OrganiseKeptButton.IsEnabled = false;
        try
        {
            await _library.ReleaseKeptAsync();
            var progress = new Progress<RPM.Core.Library.RefileProgress>(p =>
                SayFolder(Loc.Format("Library_Organising", p.Done, p.Total), problem: false));
            if (await _library.OrganiseIfOwedAsync(_settings.DefaultTemplate, progress) is { } done)
                SayFolder(Loc.Format("Library_Organised", done.Moved), problem: false);
        }
        catch (Exception ex)
        {
            RPM.Core.Diagnostics.Scope.Said("library", $"organising the kept library stopped: {ex.Message}");
            SayFolder(Loc.Get("Library_OrganiseStopped"), problem: true);
        }
        finally
        {
            OrganiseKeptButton.IsEnabled = true;
            ShowKept();
        }
    }
}
