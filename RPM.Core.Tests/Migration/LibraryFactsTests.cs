using RPM.Core.Migration;

namespace RPM.Core.Tests;

/// <summary>What the import window shows about a library before it is imported. The web app has the same
/// cases (test/unit/migration-facts.test.ts).</summary>
public class LibraryFactsTests
{
    private static SourceTrack Track(
        string id, string artist, string album, string file = "/m/a.flac", string albumArtist = "", int year = 0,
        double seconds = 60, long size = 1000, int rating = 0, bool favourite = false, int plays = 0,
        DateTimeOffset? lastPlayed = null, DateTimeOffset? added = null) =>
        new(id, new LocalFile(file), "Title " + id, artist, album, albumArtist, 1, 1, year, "", seconds, size, rating, favourite, plays, lastPlayed, added);

    private static SourcePlaylist List(string name, string[] folder, bool smart = false, params string[] tracks) =>
        new(name, name, folder, smart, tracks, []);

    private static SourceLibrary Library(SourceTrack[] tracks, params SourcePlaylist[] playlists) =>
        new(SourceKind.ITunes, "x", "iTunes", tracks, playlists, []);

    [Fact]
    public void Counts_tracks_albums_artists_time_and_size()
    {
        var facts = LibraryFacts.Of(Library([
            Track("1", "OutKast", "Aquemini", seconds: 100, size: 10),
            Track("2", "outkast ", "AQUEMINI", seconds: 200, size: 20),
            Track("3", "Guest", "Aquemini", albumArtist: "OutKast", seconds: 300, size: 30),
            Track("4", "DJ Shadow", "Endtroducing", seconds: 400, size: 40),
            Track("5", "DJ Shadow", " ", seconds: 500, size: 50),
            Track("6", "", "", seconds: 600, size: 60),
        ]));

        Assert.Equal(6, facts.Tracks);
        // OutKast / Aquemini (three spellings and a guest under the album artist) and DJ Shadow / Endtroducing.
        // A blank album is not an album.
        Assert.Equal(2, facts.Albums);
        // A blank artist is not an artist; spellings that differ in case and spaces are one.
        Assert.Equal(3, facts.Artists);
        Assert.Equal(2100, facts.Seconds);
        Assert.Equal(210, facts.Bytes);
    }

    [Fact]
    public void Names_the_three_most_common_formats_in_capitals()
    {
        var facts = LibraryFacts.Of(Library([
            Track("1", "A", "x", file: "/m/1.flac"),
            Track("2", "A", "x", file: "/m/2.FLAC"),
            Track("3", "A", "x", file: "/m/3.mp3"),
            Track("4", "A", "x", file: "/m/4.mp3"),
            Track("5", "A", "x", file: "/m/5.mp3"),
            Track("6", "A", "x", file: "/m/6.ogg"),
            Track("7", "A", "x", file: "/m/7.m4a"),
            Track("8", "A", "x", file: "/m/8"),
        ]));

        // Equal counts are in name order.
        Assert.Equal(["MP3", "FLAC", "M4A"], facts.Formats);
    }

    [Fact]
    public void Reads_the_format_of_a_file_on_a_server_from_its_extension() =>
        Assert.Equal(["OPUS"], LibraryFacts.Of(new SourceLibrary(SourceKind.Plex, "p", "Plex",
            [Track("1", "A", "x") with { File = new RemoteFile("k", ".opus", 5, null) }], [], [])).Formats);

    [Fact]
    public void Counts_what_comes_along()
    {
        var facts = LibraryFacts.Of(Library(
            [
                Track("1", "A", "x", rating: 8, plays: 3, lastPlayed: DateTimeOffset.UnixEpoch.AddYears(50)),
                Track("2", "A", "x", favourite: true, plays: 4, added: DateTimeOffset.UnixEpoch.AddYears(40)),
                Track("3", "A", "x", rating: 2, favourite: true, added: DateTimeOffset.UnixEpoch.AddYears(45)),
            ],
            List("Mix", []), List("Party", ["Parties"])));

        Assert.Equal(2, facts.Rated);
        Assert.Equal(2, facts.Favourites);
        Assert.Equal(7, facts.Plays);
        Assert.Equal(1, facts.LastPlayed);
        Assert.Equal(2, facts.Added);
        Assert.Equal(2, facts.Playlists);
    }

    [Fact]
    public void Lists_the_most_played_artists_when_the_library_has_plays()
    {
        var facts = LibraryFacts.Of(Library([
            Track("1", "OutKast", "x", plays: 10),
            Track("2", "outkast", "x", plays: 5),
            Track("3", "DJ Shadow", "y", plays: 20),
            Track("4", "Many Tracks", "z"),
            Track("5", "Many Tracks", "z"),
            Track("6", "Many Tracks", "z"),
            Track("7", "", "z", plays: 99),
        ]));

        Assert.True(facts.TopByPlays);
        // An artist with no plays is not among the most played, and a blank artist is no one.
        Assert.Equal([new ArtistTally("DJ Shadow", 1, 20), new ArtistTally("OutKast", 2, 15)], facts.TopArtists);
    }

    [Fact]
    public void Lists_the_artists_with_the_most_tracks_when_the_library_has_no_plays()
    {
        var facts = LibraryFacts.Of(Library([
            Track("1", "B", "x"), Track("2", "B", "x"), Track("3", "A", "x"), Track("4", "A", "x"),
            Track("5", "C", "x"), Track("6", "D", "x"), Track("7", "E", "x"), Track("8", "F", "x"),
        ]));

        Assert.False(facts.TopByPlays);
        // Five at most; equal counts in name order.
        Assert.Equal(["A", "B", "C", "D", "E"], facts.TopArtists.Select(a => a.Name));
        Assert.Equal(2, facts.TopArtists[0].Tracks);
    }

    [Fact]
    public void Counts_tracks_by_decade_with_the_decades_between_as_empty_columns()
    {
        var facts = LibraryFacts.Of(Library([
            Track("1", "A", "x", year: 1969),
            Track("2", "A", "x", year: 1994),
            Track("3", "A", "x", year: 1999),
            Track("4", "A", "x", year: 0),
            Track("5", "A", "x", year: 1066),
        ]));

        Assert.Equal([new DecadeTally(1960, 1), new DecadeTally(1970, 0), new DecadeTally(1980, 0), new DecadeTally(1990, 2)], facts.Decades);
    }

    [Fact]
    public void A_library_without_years_has_no_decades() =>
        Assert.Empty(LibraryFacts.Of(Library([Track("1", "A", "x")])).Decades);

    [Fact]
    public void Puts_the_playlists_in_their_folders_in_the_order_they_came()
    {
        var facts = LibraryFacts.Of(Library(
            [Track("1", "A", "x")],
            List("Warm-up", ["Parties"], tracks: ["1", "1"]),
            List("Sunday", []),
            List("Five stars", ["Parties", "Smart"], smart: true),
            List("After midnight", ["Parties"])));

        var root = facts.PlaylistFolders;
        Assert.Equal(["Sunday"], root.Playlists.Select(p => p.Name));
        var parties = Assert.Single(root.Folders);
        Assert.Equal("Parties", parties.Name);
        Assert.Equal(["Warm-up", "After midnight"], parties.Playlists.Select(p => p.Name));
        Assert.Equal(2, parties.Playlists[0].TrackIds.Count);
        var smart = Assert.Single(parties.Folders);
        Assert.True(smart.Playlists[0].Smart);
        // The count of a folder takes in the folders inside it.
        Assert.Equal(3, parties.Count);
        Assert.Equal(4, root.Count);
    }

    [Fact]
    public void Counts_only_the_tracks_asked_for()
    {
        var library = Library([
            Track("1", "A", "x", rating: 8, plays: 3),
            Track("2", "B", "y", favourite: true, plays: 4),
        ]);

        var facts = LibraryFacts.Of(library, new HashSet<string>(["2"], StringComparer.Ordinal));

        Assert.Equal(1, facts.Tracks);
        Assert.Equal(0, facts.Rated);
        Assert.Equal(1, facts.Favourites);
        Assert.Equal(4, facts.Plays);
        Assert.Equal(["B"], facts.TopArtists.Select(a => a.Name));
    }
}
