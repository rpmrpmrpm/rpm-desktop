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

    [Fact]
    public void Saving_without_a_removed_folder_asks_nothing()
    {
        var choice = new LinkedFolderChoice([Music]);
        choice.Set(new DriveFolder("id:2", "/Live sets", "Live sets"), ticked: true);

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

        Assert.False(choice.Set(new DriveFolder("id:new", "/New", "New"), ticked: true));
        Assert.False(choice.IsTicked("id:new"));
        Assert.Equal(50, choice.Ticked.Count);

        // A folder already ticked can be ticked again, and one can be unticked to make room.
        Assert.True(choice.Set(new DriveFolder("id:0", "/F0", "F0"), ticked: true));
        Assert.True(choice.Set(new DriveFolder("id:1", "/F1", "F1"), ticked: false));
        Assert.True(choice.Set(new DriveFolder("id:new", "/New", "New"), ticked: true));
        Assert.Equal(50, choice.Ticked.Count);
    }

    [Fact]
    public void Unticking_a_folder_with_tracks_asks_with_its_count()
    {
        var choice = new LinkedFolderChoice([Music, Live]);
        choice.Set(new DriveFolder("id:2", "/Live sets", "Live sets"), ticked: false);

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
        choice.Set(new DriveFolder("id:1", "/Music", "Music"), ticked: false);

        Assert.Empty(choice.Ticked);
        Assert.Equal(
            Sentence.Of("Linked_RemoveAllBody", 30, "OneDrive"),
            LinkedFolderChoice.Question(choice.Ticked, [(Music, 30)], allTracks: 30, "OneDrive"));
        Assert.Null(LinkedFolderChoice.Question(choice.Ticked, [], allTracks: 0, "OneDrive"));
    }

    [Fact]
    public void The_shortlist_shows_the_ticked_folders_first_and_each_folder_once()
    {
        var nested = new LinkedFolder("id:9", "/Archive/2019/Vinyl rips");
        var suggested = new[]
        {
            new DriveFolder("id:2", "/Live sets", "Live sets"),
            new DriveFolder("id:3", "/Podcasts/Music", "Music"),
        };

        Assert.Equal(
            [
                new DriveFolder("id:9", "/Archive/2019/Vinyl rips", "Vinyl rips"),
                new DriveFolder("id:2", "/Live sets", "Live sets"),
                new DriveFolder("id:3", "/Podcasts/Music", "Music"),
            ],
            LinkedFolderChoice.Shortlist([nested, Live], suggested));
    }

    /// <summary>A read that failed is said once, at the top. A section whose read failed and that has
    /// nothing to show is left out, so the same error is not said twice.</summary>
    [Fact]
    public void A_failed_read_is_said_once_and_a_section_with_nothing_to_show_is_left_out()
    {
        var jazz = new DriveFolder("id:5", "/Jazz", "Jazz");

        Assert.Equal(new LinkedFoldersView(false, SuggestedShown.Looking, Tree: true),
            LinkedFoldersView.For(failedReads: 0, suggestFailed: false, rootFailed: false, suggested: null, shortlisted: 0));
        Assert.Equal(new LinkedFoldersView(true, SuggestedShown.Hidden, Tree: false),
            LinkedFoldersView.For(failedReads: 2, suggestFailed: true, rootFailed: true, suggested: null, shortlisted: 0));
        Assert.Equal(new LinkedFoldersView(true, SuggestedShown.List, Tree: true),
            LinkedFoldersView.For(failedReads: 1, suggestFailed: true, rootFailed: false, suggested: null, shortlisted: 1));
        Assert.Equal(new LinkedFoldersView(true, SuggestedShown.None, Tree: true),
            LinkedFoldersView.For(failedReads: 1, suggestFailed: false, rootFailed: false, suggested: [], shortlisted: 0));
        Assert.Equal(new LinkedFoldersView(false, SuggestedShown.List, Tree: true),
            LinkedFoldersView.For(failedReads: 0, suggestFailed: false, rootFailed: false, suggested: [jazz], shortlisted: 1));
    }
}
