using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// The line under a playlist's name on a wall of playlists. The iPhone, the Android phone and the Android TV
/// show the same line under the same list, so the desktop must pick it by their rule.
/// </summary>
public class ListLineTests
{
    [Fact]
    public void A_folder_says_it_is_a_folder()
    {
        Assert.Equal(ListLineKind.Folder, ListLine.Folder.Kind);
    }

    [Fact]
    public void A_made_list_names_the_owner()
    {
        Assert.Equal(new ListLine(ListLineKind.PlaylistBy, "Sam"), ListLine.Of(null, " Sam "));
    }

    /// <summary>Nobody signed in, or a lender whose name has not arrived: it is only a playlist.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void A_made_list_with_no_owner_known_is_a_playlist(string? owner)
    {
        Assert.Equal(new ListLine(ListLineKind.Playlist), ListLine.Of(null, owner));
    }

    [Fact]
    public void A_mood_cut_to_a_genre_names_the_genre_as_the_wall_does()
    {
        var line = ListLine.Of(SmartPlaylistId.Within(SmartPlaylistKind.Calm, "jazz"), "Sam");

        Assert.Equal(new ListLine(ListLineKind.Genre, "Jazz"), line);
    }

    [Fact]
    public void A_genre_the_wall_does_not_know_is_named_as_it_is()
    {
        var line = ListLine.Of(SmartPlaylistId.Within(SmartPlaylistKind.Calm, "Zydeco Fusion"), null);

        Assert.Equal(new ListLine(ListLineKind.Genre, "Zydeco Fusion"), line);
    }

    [Theory]
    [InlineData(SmartPlaylistKind.Calm)]
    [InlineData(SmartPlaylistKind.Sleep)]
    [InlineData(SmartPlaylistKind.Christmas)]
    [InlineData(SmartPlaylistKind.Classical)]
    public void A_whole_mood_is_a_mood_list(SmartPlaylistKind kind)
    {
        Assert.Equal(new ListLine(ListLineKind.MoodList), ListLine.Of(SmartPlaylistId.WholeShelf(kind), "Sam"));
    }

    [Fact]
    public void A_decade_is_a_mood_list()
    {
        var decade = SmartPlaylists.Decades[0];

        Assert.Equal(new ListLine(ListLineKind.MoodList), ListLine.Of(SmartPlaylistId.In(decade), "Sam"));
    }

    /// <summary>The phones' listening lists, and the lists about listening that only the desktop makes.</summary>
    [Theory]
    [InlineData(SmartPlaylistKind.RightNow)]
    [InlineData(SmartPlaylistKind.OnRepeat)]
    [InlineData(SmartPlaylistKind.FavoriteTracks)]
    [InlineData(SmartPlaylistKind.LateNight)]
    [InlineData(SmartPlaylistKind.MostPlayed)]
    [InlineData(SmartPlaylistKind.RecentlyAdded)]
    public void A_list_about_listening_says_how_much_it_holds(SmartPlaylistKind kind)
    {
        Assert.Equal(new ListLine(ListLineKind.Holding), ListLine.Of(SmartPlaylistId.WholeShelf(kind), "Sam"));
    }

    [Fact]
    public void Every_list_the_owner_alone_is_sent_says_how_much_it_holds()
    {
        foreach (var kind in SmartPlaylists.OwnerOnly)
            Assert.Equal(ListLineKind.Holding, ListLine.Of(SmartPlaylistId.WholeShelf(kind), null).Kind);
    }
}
