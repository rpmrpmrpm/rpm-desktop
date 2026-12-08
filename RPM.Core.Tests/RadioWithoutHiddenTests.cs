using RPM.Core.Radio;

namespace RPM.Core.Tests;

/// <summary>
/// The admin hides directory ROWS. A station in the list is several rows folded into one, so hiding
/// some of its rows has to leave the others playing, and the hidden ones must never be played.
/// </summary>
public class RadioWithoutHiddenTests
{
    private static RadioStation Station(
        string name, string codec, int bitrate, string? stream = null, string country = "NL")
        => new()
        {
            Uuid = $"{name}-{codec}-{bitrate}",
            Name = name,
            StreamUrl = stream ?? $"http://example.test/{name}/{codec}/{bitrate}",
            Codec = codec,
            BitrateKbps = bitrate,
            CountryCode = country,
            Reachable = true,
        };

    private static Func<string, bool> Hidden(params string[] uuids)
    {
        var set = new HashSet<string>(uuids, StringComparer.OrdinalIgnoreCase);
        return set.Contains;
    }

    [Fact]
    public void A_folded_station_remembers_every_row_it_was_made_from()
    {
        var one = Assert.Single(RadioResults.OnePerStation([
            Station("NPO Radio 1", "AAC", 32),
            Station("NPO Radio 1", "MP3", 192),
            Station("NPO Radio 1", "AAC", 64),
        ]));

        Assert.Equal(
            ["NPO Radio 1-AAC-32", "NPO Radio 1-MP3-192", "NPO Radio 1-AAC-64"],
            one.MergedFrom.Select(s => s.Uuid));
        Assert.All(one.MergedFrom, row => Assert.Empty(row.MergedFrom));
    }

    [Fact]
    public void Hiding_the_weaker_streams_keeps_the_station_on_its_best_one()
    {
        var folded = RadioResults.OnePerStation([
            Station("NPO Radio 1", "MP3", 192),
            Station("NPO Radio 1", "AAC", 32),
        ]);

        var shown = RadioResults.WithoutHidden(folded, Hidden("NPO Radio 1-AAC-32"));

        var one = Assert.Single(shown);
        Assert.Equal(192, one.BitrateKbps);
        Assert.DoesNotContain("NPO Radio 1-AAC-32", one.AlsoFiledAs);
    }

    /// <summary>The fold picks the highest bitrate. When that stream is hidden (for example, because its
    /// audio is bad), the station plays the best of the streams that are left, not the hidden one.</summary>
    [Fact]
    public void A_hidden_best_stream_is_never_played()
    {
        var folded = RadioResults.OnePerStation([
            Station("NPO Radio 1", "MP3", 320),
            Station("NPO Radio 1", "MP3", 192),
            Station("NPO Radio 1", "AAC", 32),
        ]);
        Assert.Equal(320, Assert.Single(folded).BitrateKbps);

        var one = Assert.Single(RadioResults.WithoutHidden(folded, Hidden("NPO Radio 1-MP3-320")));

        Assert.Equal(192, one.BitrateKbps);
        Assert.Equal(["NPO Radio 1-MP3-192", "NPO Radio 1-AAC-32"], one.MergedFrom.Select(s => s.Uuid));
    }

    [Fact]
    public void A_station_with_every_row_hidden_leaves_the_list()
    {
        var folded = RadioResults.OnePerStation([
            Station("NPO Radio 1", "MP3", 192),
            Station("NPO Radio 1", "AAC", 32),
            Station("Qmusic", "MP3", 128),
        ]);

        var shown = RadioResults.WithoutHidden(folded, Hidden("NPO Radio 1-MP3-192", "NPO Radio 1-AAC-32"));

        Assert.Equal(["Qmusic"], shown.Select(s => s.Name));
    }

    /// <summary>A favourite is one stream somebody chose and was never folded. It goes only when it is
    /// hidden under every uuid it carries, and it is never swapped for another stream.</summary>
    [Fact]
    public void A_row_that_was_not_folded_goes_only_when_all_its_uuids_are_hidden()
    {
        var favourite = Station("NPO Radio 1", "AAC", 32) with { AlsoFiledAs = ["other"] };

        Assert.Same(favourite, Assert.Single(RadioResults.WithoutHidden([favourite], Hidden(favourite.Uuid))));
        Assert.Empty(RadioResults.WithoutHidden([favourite], Hidden(favourite.Uuid, "other")));
    }

    /// <summary>A station saved from a search is kept as the stream that was chosen. With its merged rows
    /// still on it, hiding that stream would quietly switch the favourite to another one.</summary>
    [Fact]
    public void A_saved_station_is_kept_as_the_stream_that_was_chosen()
    {
        var folded = Assert.Single(RadioResults.OnePerStation([
            Station("NPO Radio 1", "MP3", 192),
            Station("NPO Radio 1", "AAC", 32),
        ]));
        var favourites = new RadioFavorites(Path.Combine(Path.GetTempPath(), $"rpm-fav-{Guid.NewGuid():N}.json"), TimeProvider.System);

        favourites.Add(folded);

        var saved = Assert.Single(favourites.Stations);
        Assert.Empty(saved.MergedFrom);
        Assert.Empty(RadioResults.WithoutHidden([saved], Hidden(saved.Uuid, "NPO Radio 1-AAC-32")));
    }

    [Fact]
    public void Nothing_hidden_returns_the_same_list()
    {
        var folded = RadioResults.OnePerStation([
            Station("NPO Radio 1", "MP3", 192),
            Station("NPO Radio 1", "AAC", 32),
        ]);

        Assert.Same(folded, RadioResults.WithoutHidden(folded, Hidden()));
    }

    /// <summary>"NPO 2" and "NPO Radio 2" share one address and fold into one station. When the row the
    /// fold kept is hidden, the row that is left is the station, in the same place in the list.</summary>
    [Fact]
    public void Rows_left_that_no_longer_belong_together_take_the_stations_place()
    {
        var folded = RadioResults.OnePerStation([
            Station("Qmusic", "MP3", 128),
            Station("NPO Radio 2", "MP3", 192, stream: "http://icecast.test/radio2"),
            Station("NPO 2", "MP3", 192, stream: "http://icecast.test/radio2"),
            Station("Sky Radio", "MP3", 128),
        ]);
        Assert.Equal(["Qmusic", "NPO Radio 2", "Sky Radio"], folded.Select(s => s.Name));

        // The kept row is hidden, so the station is now only "NPO 2", which still plays.
        var shown = RadioResults.WithoutHidden(folded, Hidden("NPO Radio 2-MP3-192"));

        Assert.Equal(["Qmusic", "NPO 2", "Sky Radio"], shown.Select(s => s.Name));
    }
}
