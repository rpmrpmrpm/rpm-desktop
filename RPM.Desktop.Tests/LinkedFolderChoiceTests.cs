using RPM.Core.Cloud.Linked;
using RPM.Desktop.Presentation.Settings;

namespace RPM.Desktop.Tests;

/// <summary>
/// The folder picker's ticks, and what Save asks before it sends them. Unticking a folder removes its
/// tracks from the library at the next scan, so Save asks first when that takes any.
/// </summary>
public class LinkedFolderChoiceTests
{
    private static readonly LinkedFolder Music = new("id:1", "/Music");
    private static readonly LinkedFolder Live = new("id:2", "/Live sets");

    private static DriveFolder Folder(string path) => new("id:" + path, path, path[(path.LastIndexOf('/') + 1)..]);

    private static LinkedFolder Selected(string path) => new("id:" + path, path);

    [Fact]
    public void A_selected_folder_includes_the_folders_inside_it()
    {
        var choice = new LinkedFolderChoice([], []);
        Assert.True(choice.Select(Folder("/Music/Blur")));

        Assert.Equal(FolderSelection.Partial, choice.Of(Folder("/Music")));
        Assert.Equal(FolderSelection.Full, choice.Of(Folder("/Music/Blur")));
        Assert.Equal(FolderSelection.Full, choice.Of(Folder("/Music/Blur/13")));
        Assert.Equal(FolderSelection.None, choice.Of(Folder("/Music/Abba")));
        // A name that only starts the same is another folder.
        Assert.Equal(FolderSelection.None, choice.Of(Folder("/Music/Blurred")));
        Assert.Equal(Selected("/Music/Blur"), choice.Around(Folder("/Music/Blur/13")));
        Assert.Null(choice.Around(Folder("/Music/Blur")));
    }

    [Fact]
    public void Selecting_a_folder_takes_the_folders_inside_it_out_of_the_list()
    {
        LinkedFolder[] saved = [Selected("/Music/Blur"), Live, Selected("/Music/Cher")];
        var choice = new LinkedFolderChoice(saved, []);
        Assert.True(choice.Select(Folder("/Music")));

        Assert.Equal([Live, Selected("/Music")], choice.Ticked);
        // Nothing left the library: both are still read as part of /Music.
        Assert.Empty(choice.Removed(saved));
    }

    [Fact]
    public void A_saved_list_with_a_folder_and_one_inside_it_keeps_the_outer_one()
    {
        LinkedFolder[] saved = [Selected("/Music/Blur"), Selected("/Music")];
        var choice = new LinkedFolderChoice(saved, []);

        Assert.Equal([Selected("/Music")], choice.Ticked);
        choice.Deselect(Folder("/Music"));
        Assert.Equal([Selected("/Music")], choice.Removed(saved));
    }

    [Fact]
    public void Deselecting_a_folder_inside_a_selected_one_leaves_it_out()
    {
        LinkedFolder[] saved = [Selected("/Music"), Live];
        var choice = new LinkedFolderChoice(saved, []);
        Assert.True(choice.Deselect(Folder("/Music/Blur/13")));

        Assert.Equal(saved, choice.Ticked);
        Assert.Equal([Selected("/Music/Blur/13")], choice.LeftOut);
        Assert.Equal(FolderSelection.Partial, choice.Of(Folder("/Music")));
        Assert.Equal(FolderSelection.Partial, choice.Of(Folder("/Music/Blur")));
        Assert.Equal(FolderSelection.None, choice.Of(Folder("/Music/Blur/13")));
        Assert.Equal(FolderSelection.None, choice.Of(Folder("/Music/Blur/13/Disc 1")));
        Assert.Equal(FolderSelection.Full, choice.Of(Folder("/Music/Abba")));
        Assert.Equal([Selected("/Music/Blur/13")], choice.Removed(saved));

        // The folder around it takes its place.
        Assert.True(choice.Select(Folder("/Music/Blur")));
        Assert.True(choice.Deselect(Folder("/Music/Blur")));
        Assert.Equal([Selected("/Music/Blur")], choice.LeftOut);

        // Selecting it again, or a folder around it, leaves nothing out.
        Assert.True(choice.Select(Folder("/Music/Blur")));
        Assert.Empty(choice.LeftOut);
        choice.Deselect(Folder("/Music/Abba"));
        Assert.True(choice.Select(Folder("/Music")));
        Assert.Empty(choice.LeftOut);
        Assert.Equal(saved, choice.Ticked);
        Assert.Empty(choice.Removed(saved));
    }

    [Fact]
    public void A_folder_inside_a_left_out_one_can_be_selected()
    {
        LinkedFolder[] saved = [Selected("/Music")];
        var choice = new LinkedFolderChoice(saved, []);
        choice.Deselect(Folder("/Music/Talk"));
        Assert.True(choice.Select(Folder("/Music/Talk/Songs")));

        Assert.Equal([Selected("/Music"), Selected("/Music/Talk/Songs")], choice.Ticked);
        Assert.Equal([Selected("/Music/Talk")], choice.LeftOut);
        Assert.Equal(FolderSelection.Partial, choice.Of(Folder("/Music/Talk")));
        Assert.Equal(FolderSelection.Full, choice.Of(Folder("/Music/Talk/Songs/A")));

        // Save counts what left /Music/Talk without what is selected in it.
        Assert.Equal([Selected("/Music/Talk")], choice.Removed(saved));
        Assert.Equal([Selected("/Music/Talk/Songs")], choice.Within(Selected("/Music/Talk")));

        // Deselecting the outer folder deselects everything in it.
        Assert.True(choice.Deselect(Folder("/Music")));
        Assert.Empty(choice.Ticked);
        Assert.Empty(choice.LeftOut);
        Assert.Equal(FolderSelection.None, choice.Of(Folder("/Music")));
    }

    [Fact]
    public void A_saved_choice_opens_as_it_was_and_asks_nothing_about_what_was_left_out_before()
    {
        LinkedFolder[] saved = [Selected("/Music"), Selected("/Music/Talk/Songs")];
        var choice = new LinkedFolderChoice(saved, [Selected("/Music/Talk"), Selected("/Music/Talk/Old"), Selected("/Elsewhere")]);

        Assert.Equal(saved, choice.Ticked);
        Assert.Equal([Selected("/Music/Talk")], choice.LeftOut);
        Assert.Empty(choice.Removed(saved));
    }

    [Fact]
    public void A_folder_that_cannot_be_left_out_stays_selected()
    {
        // A server that does not know left-out folders.
        var old = new LinkedFolderChoice([Selected("/Music")], null);
        Assert.False(old.CanLeaveOut);
        Assert.False(old.Deselect(Folder("/Music/0")));
        Assert.Equal(FolderSelection.Full, old.Of(Folder("/Music/0")));
        Assert.True(old.Deselect(Folder("/Music")));

        // The cloud refuses more than 200 (LinkedController.MaxExcluded).
        Assert.Equal(200, LinkedFolderChoice.MaxLeftOut);
        var full = new LinkedFolderChoice(
            [Selected("/Music")], [.. Enumerable.Range(0, 200).Select(i => Selected($"/Music/A/{i}"))]);
        Assert.False(full.Deselect(Folder("/Music/B")));
        Assert.Equal(FolderSelection.Full, full.Of(Folder("/Music/B")));
        // One folder in place of many makes room.
        Assert.True(full.Deselect(Folder("/Music/A")));
        Assert.Equal([Selected("/Music/A")], full.LeftOut);
    }

    [Fact]
    public void Saving_without_a_removed_folder_asks_nothing()
    {
        var choice = new LinkedFolderChoice([Music], []);
        choice.Select(new DriveFolder("id:2", "/Live sets", "Live sets"));

        Assert.Equal([Music, Live], choice.Ticked);
        Assert.Empty(choice.Removed([Music]));
        Assert.Null(LinkedFolderChoice.Question(choice.Ticked, [], allTracks: 30, "Dropbox"));
    }

    [Fact]
    public void A_folder_past_the_limit_of_the_cloud_is_not_ticked()
    {
        // The cloud refuses more than 50 folders (LinkedController.MaxFolders).
        Assert.Equal(50, LinkedFolderChoice.MaxFolders);
        var choice = new LinkedFolderChoice(
            [.. Enumerable.Range(0, 50).Select(i => new LinkedFolder($"id:{i}", $"/F{i}"))], []);

        Assert.False(choice.Select(new DriveFolder("id:new", "/New", "New")));
        Assert.False(choice.IsTicked("id:new"));
        Assert.Equal(50, choice.Ticked.Count);

        // A folder already ticked can be ticked again, and one can be unticked to make room.
        Assert.True(choice.Select(new DriveFolder("id:0", "/F0", "F0")));
        Assert.True(choice.Deselect(new DriveFolder("id:1", "/F1", "F1")));
        Assert.True(choice.Select(new DriveFolder("id:new", "/New", "New")));
        Assert.Equal(50, choice.Ticked.Count);
    }

    [Fact]
    public void Unticking_a_folder_with_tracks_asks_with_its_count()
    {
        var choice = new LinkedFolderChoice([Music, Live], []);
        choice.Deselect(new DriveFolder("id:2", "/Live sets", "Live sets"));

        Assert.Equal([Live], choice.Removed([Music, Live]));
        Assert.Equal(
            Sentence.Of("Linked_RemoveFolderBody", 12, "/Live sets"),
            LinkedFolderChoice.Question(choice.Ticked, [(Live, 12)], allTracks: 30, "Dropbox"));

        // A folder with no tracks in the library takes nothing with it.
        Assert.Null(LinkedFolderChoice.Question(choice.Ticked, [(Live, 0)], allTracks: 30, "Dropbox"));
    }

    [Fact]
    public void Several_removed_folders_are_one_question_with_the_total()
    {
        var other = new LinkedFolder("id:3", "/Old");

        Assert.Equal(
            Sentence.Of("Linked_RemoveFolderBody", 15, "/Live sets, /Old"),
            LinkedFolderChoice.Question([Music], [(Live, 12), (other, 3)], allTracks: 30, "Dropbox"));
    }

    [Fact]
    public void Saving_no_folders_asks_to_remove_all()
    {
        var choice = new LinkedFolderChoice([Music], []);
        choice.Deselect(new DriveFolder("id:1", "/Music", "Music"));

        Assert.Empty(choice.Ticked);
        Assert.Equal(
            Sentence.Of("Linked_RemoveAllBody", 30, "OneDrive"),
            LinkedFolderChoice.Question(choice.Ticked, [(Music, 30)], allTracks: 30, "OneDrive"));
        Assert.Null(LinkedFolderChoice.Question(choice.Ticked, [], allTracks: 0, "OneDrive"));
    }

    /// <summary>Saving nothing for an account with no folders saved would add no music, so Save waits for a
    /// ticked folder. With folders saved, nothing ticked removes them all, after a question.</summary>
    [Fact]
    public void Nothing_ticked_is_saved_only_for_an_account_with_folders_saved()
    {
        Assert.False(LinkedFolderChoice.CanSave([], []));
        Assert.True(LinkedFolderChoice.CanSave([Music], []));
        Assert.True(LinkedFolderChoice.CanSave([], [Music]));
        Assert.True(LinkedFolderChoice.CanSave([Music], [Music]));

        var fresh = new LinkedFolderChoice([], []);
        Assert.False(LinkedFolderChoice.CanSave(fresh.Ticked, []));
        Assert.True(fresh.Select(Folder("/Music")));
        Assert.True(LinkedFolderChoice.CanSave(fresh.Ticked, []));
        Assert.True(fresh.Deselect(Folder("/Music")));
        Assert.False(LinkedFolderChoice.CanSave(fresh.Ticked, []));
    }

    /// <summary>A read that failed is said once, at the top. The tree is left out when its top level could
    /// not be read, so the same error is not said twice.</summary>
    [Fact]
    public void A_failed_read_is_said_once_and_a_tree_that_could_not_be_read_is_left_out()
    {
        Assert.Equal(new LinkedFoldersView(false, Tree: true), LinkedFoldersView.For(failedReads: 0, rootFailed: false));
        Assert.Equal(new LinkedFoldersView(true, Tree: false), LinkedFoldersView.For(failedReads: 1, rootFailed: true));
        Assert.Equal(new LinkedFoldersView(true, Tree: true), LinkedFoldersView.For(failedReads: 2, rootFailed: false));
    }
}
