using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// The decade lists open on a written best-of list, matched against the collection, and the chart fills the
/// rest. An artist the collection holds stands in with another song of the same decade where the named song
/// is missing.
/// </summary>
public class DecadeCanonTests
{
    private static DecadeTrack Track(
        string folder, string artist, string title, int year, long? plays = null, string? path = null)
        => new(path ?? $"{folder}/{title}.flac", folder, artist, null, title, year, plays);

    private static IReadOnlyList<string> Compose(
        IReadOnlyList<CanonSong> canon, IEnumerable<DecadeTrack> tracks, int decade = 1980,
        IReadOnlySet<string>? folders = null, int most = 50)
        => DecadeCanon.Compose(canon, new DecadeShelf(tracks), decade, folders, most);

    // ── the canon ──

    [Fact]
    public void The_canon_comes_first_in_its_own_order_and_the_chart_after_it()
    {
        var canon = new[]
        {
            new CanonSong("Michael Jackson", "Billie Jean", 1982),
            new CanonSong("Madonna", "Like a Virgin", 1984),
        };
        var list = Compose(canon,
        [
            Track("Hits", "Somebody", "A Big Hit", 1985, plays: 1_000_000),
            Track("Like a Virgin", "Madonna", "Like a Virgin", 1984, plays: 10),
            Track("Thriller", "Michael Jackson", "Billie Jean", 1982, plays: 5),
        ]);

        Assert.Equal(["Thriller/Billie Jean.flac", "Like a Virgin/Like a Virgin.flac", "Hits/A Big Hit.flac"], list);
    }

    [Fact]
    public void A_canon_song_is_found_on_a_later_reissue_and_under_another_spelling()
    {
        var canon = new[] { new CanonSong("The Beatles", "Hey Jude", 1968) };
        var list = Compose(canon,
            [Track("1", "Beatles", "Hey Jude - Remastered 2015", 2015)], decade: 1960);

        Assert.Equal(["1/Hey Jude - Remastered 2015.flac"], list);
    }

    [Fact]
    public void The_plain_copy_wins_over_a_live_take()
    {
        var canon = new[] { new CanonSong("Queen", "Bohemian Rhapsody", 1975) };
        var list = Compose(canon,
        [
            Track("Live Killers", "Queen", "Bohemian Rhapsody (Live)", 1979, plays: 9_000),
            Track("A Night at the Opera", "Queen", "Bohemian Rhapsody", 1975, plays: 10),
        ], decade: 1970, most: 1);

        Assert.Equal(["A Night at the Opera/Bohemian Rhapsody.flac"], list);
    }

    [Fact]
    public void An_artist_without_the_named_song_stands_in_with_their_most_played_song_of_that_decade()
    {
        var canon = new[] { new CanonSong("Prince", "When Doves Cry", 1984) };
        var list = Compose(canon,
        [
            Track("Sign o' the Times", "Prince", "Sign o' the Times", 1987, plays: 500),
            Track("Parade", "Prince", "Kiss", 1986, plays: 900),
            Track("Diamonds and Pearls", "Prince", "Cream", 1991, plays: 5_000),
        ], most: 1);

        // Cream is played more, but it is from the nineties.
        Assert.Equal(["Parade/Kiss.flac"], list);
    }

    [Fact]
    public void A_stand_in_does_not_take_a_song_the_canon_names_further_down()
    {
        var canon = new[]
        {
            new CanonSong("Prince", "When Doves Cry", 1984),
            new CanonSong("Prince", "Kiss", 1986),
        };
        var list = Compose(canon,
        [
            Track("Parade", "Prince", "Kiss", 1986, plays: 900),
            Track("Sign o' the Times", "Prince", "Sign o' the Times", 1987, plays: 500),
        ]);

        // Kiss is played more, but the canon names it, so the stand-in for When Doves Cry is the other song.
        Assert.Equal(["Sign o' the Times/Sign o' the Times.flac", "Parade/Kiss.flac"], list);
    }

    [Fact]
    public void A_classical_piece_is_found_under_its_composer()
    {
        var canon = new[] { new CanonSong("Philip Glass", "Glassworks", 1982) };
        var shelf = new DecadeShelf(
        [
            new DecadeTrack("Glass/01.flac", "Glass", "Philip Glass Ensemble", null, "Glassworks: Opening", 1982, null,
                            Composer: "Philip Glass"),
        ]);

        // The title differs, so the composer's piece of the decade stands in, on a list whose canon names composers.
        Assert.Equal(["Glass/01.flac"], DecadeCanon.Compose(canon, shelf, 1980, null, 50, composers: true));
        Assert.Empty(DecadeCanon.Compose(canon, shelf, 1980, null, 50, composers: false));
    }

    [Fact]
    public void A_songwriter_credit_finds_the_song_but_never_stands_in_for_the_artist()
    {
        var canon = new[] { new CanonSong("Bruce Springsteen", "Born in the U.S.A.", 1984) };
        var list = Compose(canon,
        [
            new DecadeTrack("Live/07.flac", "Live", "A Singer", null, "Another Song (Live)", 1988, null,
                            Composer: "Bruce Springsteen"),
        ]);

        Assert.Empty(list);
    }

    [Fact]
    public void An_artist_the_collection_does_not_hold_is_skipped()
    {
        var canon = new[] { new CanonSong("Whitney Houston", "I Wanna Dance with Somebody", 1987) };
        var list = Compose(canon, [Track("Hits", "Somebody", "A Hit", 1985, plays: 3)]);

        Assert.Equal(["Hits/A Hit.flac"], list);
    }

    [Fact]
    public void A_song_played_from_the_canon_is_not_played_again_from_another_record()
    {
        var canon = new[] { new CanonSong("a-ha", "Take On Me", 1985) };
        var list = Compose(canon,
        [
            Track("Hunting High and Low", "a-ha", "Take On Me", 1985, plays: 50),
            Track("Now 6", "a-ha", "Take On Me", 1985, plays: 40),
        ]);

        Assert.Equal(["Hunting High and Low/Take On Me.flac"], list);
    }

    [Theory]
    [InlineData("Simon & Garfunkel", "Simon and Garfunkel")]
    [InlineData("The Police", "Police")]
    [InlineData("Beyoncé feat. Jay-Z", "Beyonce")]
    [InlineData("Daft Punk", "DAFT PUNK")]
    public void A_credit_is_matched_however_it_is_spelled(string written, string tagged)
    {
        var tagKeys = DecadeCanon.ArtistKeys(tagged);
        Assert.Contains(DecadeCanon.ArtistKeys(written), tagKeys.Contains);
    }

    [Theory]
    [InlineData("(I Can't Get No) Satisfaction", "Satisfaction (Mono Version)")]
    [InlineData("Hey Jude", "Hey Jude - Remastered 2009")]
    [InlineData("Don't Stop Believin'", "Don’t Stop Believin’")]
    public void A_title_is_matched_however_it_is_tagged(string written, string tagged)
        => Assert.Equal(DecadeCanon.TitleKey(written), DecadeCanon.TitleKey(tagged));

    [Fact]
    public void Only_the_brackets_and_the_suffix_say_that_a_title_is_another_take()
    {
        Assert.False(DecadeCanon.IsVersion("Live Forever"));
        Assert.False(DecadeCanon.IsVersion("Take On Me"));
        Assert.True(DecadeCanon.IsVersion("Take On Me (Live)"));
        Assert.True(DecadeCanon.IsVersion("Blue Monday - 1988 Remix"));
    }

    // ── the chart under the canon ──

    [Fact]
    public void A_genre_list_draws_its_chart_from_that_genres_records_only()
    {
        var list = Compose([],
        [
            Track("Rock Record", "A", "Rock Song", 1983, plays: 10),
            Track("Pop Record", "B", "Pop Song", 1983, plays: 99),
        ], folders: new HashSet<string>(["Rock Record"], StringComparer.OrdinalIgnoreCase));

        Assert.Equal(["Rock Record/Rock Song.flac"], list);
    }

    [Fact]
    public void The_chart_keeps_to_the_decade_and_to_songs_the_world_plays()
    {
        var list = Compose([],
        [
            Track("A", "A", "In It", 1989, plays: 10),
            Track("B", "B", "Too Late", 1990, plays: 99),
            Track("C", "C", "Never Asked", 1985, plays: null),
            Track("D", "D", "Nobody Plays", 1985, plays: 0),
        ]);

        Assert.Equal(["A/In It.flac"], list);
    }

    [Fact]
    public void The_list_stops_at_its_length_even_inside_the_canon()
    {
        var canon = new[]
        {
            new CanonSong("A", "One", 1980),
            new CanonSong("B", "Two", 1981),
        };
        var list = Compose(canon, [Track("A", "A", "One", 1980), Track("B", "B", "Two", 1981)], most: 1);

        Assert.Equal(["A/One.flac"], list);
    }

    [Fact]
    public void The_chart_takes_the_songs_of_its_own_ten_years_only()
    {
        var list = Compose([],
        [
            Track("Before", "B", "Last of the Seventies", 1979, plays: 9),
            Track("First", "F", "First Year", 1980, plays: 5),
            Track("Last", "L", "Last Year", 1989, plays: 7),
            Track("After", "A", "First of the Nineties", 1990, plays: 9),
            Track("Undated", "U", "No Year", 0, plays: 9),
        ]);

        Assert.Equal(["Last/Last Year.flac", "First/First Year.flac"], list);
    }

    [Fact]
    public void The_shelf_groups_its_songs_by_decade()
    {
        var shelf = new DecadeShelf(
        [
            Track("A", "A", "One", 1989),
            Track("B", "B", "Two", 1990),
            Track("C", "C", "Three", 0),
        ]);

        Assert.Equal(["One"], shelf.SongsIn(1980).Select(song => song.Track.Title));
        Assert.Equal(["Two"], shelf.SongsIn(1990).Select(song => song.Track.Title));
        Assert.Empty(shelf.SongsIn(2000));
        Assert.Throws<ArgumentOutOfRangeException>(() => shelf.SongsIn(1985));
    }

    // ── keys and names ──

    [Theory]
    [InlineData("Hip-Hop / Rap", "HipHopRap")]
    [InlineData("R&B", "RB")]
    [InlineData("Old School Hip Hop", "OldSchoolHipHop")]
    [InlineData("Electronic / Dance", "ElectronicDance")]
    [InlineData("Neo-Classical", "NeoClassical")]
    public void A_genre_becomes_a_part_of_a_string_key(string genre, string slug)
        => Assert.Equal(slug, DecadeCanon.Slug(genre));

    [Fact]
    public void An_article_key_names_the_decade_and_the_genre()
    {
        Assert.Equal("DecadeArticle_1990", DecadeCanon.ArticleKey(1990, null));
        Assert.Equal("DecadeArticle_1990_HipHopRap", DecadeCanon.ArticleKey(1990, "Hip-Hop / Rap"));
    }

    private static string English(string key) => key switch
    {
        "Playlists_DecadeShort" => "{0}'s",
        "Playlists_DecadeBestOf" => "Best of the {0}",
        "Playlists_DecadeInGenre" => "Decade in {0}: {1}",
        "Playlists_DecadesFolder" => "Decades",
        _ => key,
    };

    [Theory]
    [InlineData(1990, "Best of the 90's")]
    [InlineData(2000, "Best of the 00's")]
    [InlineData(1960, "Best of the 60's")]
    public void A_decade_list_is_the_best_of_its_decade(int decade, string name)
        => Assert.Equal(name, ListNames.Name(SmartPlaylistId.In(decade), English));

    [Fact]
    public void A_genre_list_names_its_genre_and_its_decade()
        => Assert.Equal("Decade in Rock: 90's", ListNames.Name(SmartPlaylistId.In(1990, "Rock"), English));

    /// <summary>A cut from another device carries the kind as a string. The decade lists have the same
    /// names when they are asked that way.</summary>
    [Theory]
    [InlineData(null, 1970, "Best of the 70's")]
    [InlineData("Rock", 1980, "Decade in Rock: 80's")]
    public void A_decade_list_has_the_same_name_with_the_kind_spelled_as_it_travels(
        string? genre, int decade, string name)
        => Assert.Equal(name, ListNames.Name("Decade", genre, decade, English));

    [Fact]
    public void A_genre_list_hangs_under_its_decades_own_list()
    {
        Assert.Equal(["Decades"], ListNames.FolderChain("Decade", null, 1990, English));
        Assert.Equal(["Decades", "Best of the 90's"], ListNames.FolderChain("Decade", "Rock", 1990, English));
    }

    [Fact]
    public void A_genre_decade_list_carries_both_and_asks_for_ten_songs()
    {
        var id = SmartPlaylistId.In(1980, "Rock");

        Assert.Equal(SmartPlaylistKind.Decade, id.Kind);
        Assert.Equal("Rock", id.Genre);
        Assert.Equal(1980, id.Decade);
        Assert.Equal(10, SmartPlaylists.LeastToShow(id));
    }

    [Fact]
    public void Every_genre_with_a_list_is_a_shelf_the_app_has()
    {
        foreach (var decade in SmartPlaylists.Decades)
        {
            Assert.True(DecadeCanon.HasList(decade, null), $"{decade} has no list of its own");
            foreach (var genre in DecadeCanon.GenresIn(decade))
                Assert.Contains(genre, Metadata.Genres.All);
        }
    }
}
