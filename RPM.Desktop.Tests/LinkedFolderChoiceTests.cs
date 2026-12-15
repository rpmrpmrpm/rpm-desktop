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

    private static DriveContents? Unread(string id) => null;

    private static DriveFolder Folder(string path) => new("id:" + path, path, path[(path.LastIndexOf('/') + 1)..]);

    private static LinkedFolder Selected(string path) => new("id:" + path, path);

    /// <summary>/Music holds Abba, Blur and Cher, and /Music/Blur holds 13 and Parklife.</summary>
    private static DriveContents? Read(string id) => id switch
    {
        "id:/Music" => new([Folder("/Music/Abba"), Folder("/Music/Blur"), Folder("/Music/Cher")], [], null),
        "id:/Music/Blur" => new([Folder("/Music/Blur/13"), Folder("/Music/Blur/Parklife")], [], null),
        _ => null,
    };

    [Fact]
    public void A_selected_folder_includes_the_folders_inside_it()
    {
        var choice = new LinkedFolderChoice([]);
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
        var choice = new LinkedFolderChoice([Selected("/Music/Blur"), Live, Selected("/Music/Cher")]);
        Assert.True(choice.Select(Folder("/Music")));

        Assert.Equal([Live, Selected("/Music")], choice.Ticked);
        // Nothing left the library: both are still read as part of /Music.
        Assert.Empty(choice.Removed([Selected("/Music/Blur"), Live, Selected("/Music/Cher")]));
    }

    [Fact]
    public void A_saved_list_with_a_folder_and_one_inside_it_keeps_the_outer_one()
    {
        LinkedFolder[] saved = [Selected("/Music/Blur"), Selected("/Music")];
        var choice = new LinkedFolderChoice(saved);

        Assert.Equal([Selected("/Music")], choice.Ticked);
        choice.Deselect(Folder("/Music"), Unread);
        Assert.Equal([Selected("/Music")], choice.Removed(saved));
    }

    [Fact]
    public void Deselecting_a_folder_inside_a_selected_one_selects_the_others_on_each_level()
    {
        var choice = new LinkedFolderChoice([Selected("/Music"), Live]);
        Assert.True(choice.Deselect(Folder("/Music/Blur/13"), Read));

        Assert.Equal(
            [Selected("/Music/Abba"), Selected("/Music/Cher"), Selected("/Music/Blur/Parklife"), Live], choice.Ticked);
        Assert.Equal(FolderSelection.Partial, choice.Of(Folder("/Music")));
        Assert.Equal(FolderSelection.Partial, choice.Of(Folder("/Music/Blur")));
        Assert.Equal(FolderSelection.None, choice.Of(Folder("/Music/Blur/13")));

        // Save counts what left /Music without what is still selected in it.
        Assert.Equal([Selected("/Music")], choice.Removed([Selected("/Music"), Live]));
        Assert.Equal(3, choice.Within(Selected("/Music")).Count);
    }

    [Fact]
    public void A_folder_that_cannot_be_left_out_stays_selected()
    {
        var loose = new DriveAudioFile("f", "a.mp3", 1, "MP3", null, "a");
        DriveFolder[] many = [.. Enumerable.Range(0, 52).Select(i => Folder($"/Music/{i}"))];

        foreach (var read in new Func<string, DriveContents?>[]
                 {
                     Unread,
                     _ => new([Folder("/Music/0"), Folder("/Music/1")], [loose], null),
                     _ => new(many, [], null),
                 })
        {
            var choice = new LinkedFolderChoice([Selected("/Music")]);
            Assert.False(choice.Deselect(Folder("/Music/0"), read));
            Assert.Equal([Selected("/Music")], choice.Ticked);
        }
    }

    [Fact]
    public void Saving_without_a_removed_folder_asks_nothing()
    {
        var choice = new LinkedFolderChoice([Music]);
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
            [.. Enumerable.Range(0, 50).Select(i => new LinkedFolder($"id:{i}", $"/F{i}"))]);

        Assert.False(choice.Select(new DriveFolder("id:new", "/New", "New")));
        Assert.False(choice.IsTicked("id:new"));
        Assert.Equal(50, choice.Ticked.Count);

        // A folder already ticked can be ticked again, and one can be unticked to make room.
        Assert.True(choice.Select(new DriveFolder("id:0", "/F0", "F0")));
        Assert.True(choice.Deselect(new DriveFolder("id:1", "/F1", "F1"), Unread));
        Assert.True(choice.Select(new DriveFolder("id:new", "/New", "New")));
        Assert.Equal(50, choice.Ticked.Count);
    }

    [Fact]
    public void Unticking_a_folder_with_tracks_asks_with_its_count()
    {
        var choice = new LinkedFolderChoice([Music, Live]);
        choice.Deselect(new DriveFolder("id:2", "/Live sets", "Live sets"), Unread);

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
        var choice = new LinkedFolderChoice([Music]);
        choice.Deselect(new DriveFolder("id:1", "/Music", "Music"), Unread);

        Assert.Empty(choice.Ticked);
        Assert.Equal(
            Sentence.Of("Linked_RemoveAllBody", 30, "OneDrive"),
            LinkedFolderChoice.Question(choice.Ticked, [(Music, 30)], allTracks: 30, "OneDrive"));
        Assert.Null(LinkedFolderChoice.Question(choice.Ticked, [], allTracks: 0, "OneDrive"));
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
