using System.Text.Json;
using RPM.Fingerprint.Catalog;
using RPM.Fingerprint.External;

namespace RPM.Core.Tests;

/// <summary>
/// Reading MusicBrainz release JSON without fetching it. The web service and MusicBrainz's JSON dumps
/// write a release in the same shape, so one set of readers serves both.
/// </summary>
public class MusicBrainzReadTests
{
    private const string Release = """
        {
          "id": "e8ad745f-2a6e-4d2d-8053-629cbce2e4b4",
          "title": "Piano Concertos nos. 1–5",
          "date": "1995-02-06",
          "country": "XE",
          "barcode": "0028944386523",
          "disambiguation": "",
          "artist-credit": [
            { "name": "Saint-Saëns", "joinphrase": "; ", "artist": { "id": "a1", "name": "Camille Saint-Saëns", "sort-name": "Saint-Saëns, Camille" } },
            { "name": "Pascal Rogé", "joinphrase": "", "artist": { "id": "a2", "name": "Pascal Rogé", "sort-name": "Rogé, Pascal" } }
          ],
          "label-info": [ { "catalog-number": "443 865-2", "label": { "id": "l1", "name": "Decca Classics" } } ],
          "release-group": {
            "id": "530321f2-rg",
            "first-release-date": "1981",
            "primary-type": "Album",
            "secondary-types": ["Compilation"],
            "genres": [ { "name": "classical", "count": 3 }, { "name": "romantic classical", "count": 1 } ]
          },
          "genres": [],
          "media": [
            {
              "position": 1,
              "format": "CD",
              "title": "",
              "track-count": 2,
              "tracks": [
                {
                  "position": 1,
                  "title": "Piano Concerto no. 1 in D major, op. 17: I. Andante – Allegro assai",
                  "length": 612000,
                  "recording": {
                    "id": "r1",
                    "title": "Piano Concerto no. 1 in D major, op. 17: I. Andante – Allegro assai",
                    "length": 611000,
                    "isrcs": ["GBF079500001"],
                    "relations": [
                      { "type": "conductor", "target-type": "artist", "attributes": [], "artist": { "id": "c1", "name": "Charles Dutoit", "sort-name": "Dutoit, Charles" } },
                      { "type": "performing orchestra", "target-type": "artist", "attributes": [], "artist": { "id": "o1", "name": "Philharmonia Orchestra", "sort-name": "Philharmonia Orchestra" } },
                      { "type": "performance", "target-type": "work", "work": {
                          "id": "w1",
                          "title": "Piano Concerto no. 1 in D major, op. 17: I. Andante – Allegro assai",
                          "relations": [
                            { "type": "composer", "target-type": "artist", "direction": "backward", "artist": { "id": "a1", "name": "Camille Saint-Saëns", "sort-name": "Saint-Saëns, Camille" } },
                            { "type": "parts", "target-type": "work", "direction": "backward", "ordering-key": 1, "work": { "id": "w0", "title": "Piano Concerto no. 1 in D major, op. 17" } }
                          ] } }
                    ]
                  }
                },
                {
                  "position": 2,
                  "title": "Piano Concerto no. 1 in D major, op. 17: II. Andante sostenuto quasi adagio",
                  "length": 450000,
                  "recording": { "id": "r2", "title": "II. Andante sostenuto", "length": 450000, "isrcs": [], "relations": [] }
                }
              ]
            },
            {
              "position": 2,
              "format": "DVD-Video",
              "title": "Bonus",
              "track-count": 1,
              "tracks": [
                { "position": 1, "title": "Film", "length": 3600000, "recording": { "id": "r3", "title": "Film", "relations": [] } }
              ]
            }
          ]
        }
        """;

    private static JsonElement Element() => JsonDocument.Parse(Release).RootElement;

    [Fact]
    public void ReadRelease_reads_the_pressing_and_its_credits()
    {
        var release = MusicBrainzClient.ReadRelease(Element());

        Assert.NotNull(release);
        Assert.Equal("e8ad745f-2a6e-4d2d-8053-629cbce2e4b4", release.Id);
        Assert.Equal("Piano Concertos nos. 1–5", release.Title);
        Assert.Equal("Saint-Saëns; Pascal Rogé", release.Artist);
        Assert.Equal(1995u, release.Year);
        Assert.Equal(1981u, release.OriginalYear);
        Assert.Equal("530321f2-rg", release.ReleaseGroupId);
        Assert.Equal("0028944386523", release.Barcode);
        Assert.Equal("Decca Classics", release.Label);
        Assert.Equal("443 865-2", release.CatalogNumber);
        Assert.Equal("Album", release.PrimaryType);
        Assert.Equal(3, release.Tracks.Count);
        Assert.Equal(2, release.Media.Count);

        var first = release.Tracks[0];
        Assert.Equal("Piano Concerto no. 1 in D major, op. 17: I. Andante – Allegro assai", first.Title);
        Assert.Equal(612.0, first.LengthSeconds);
        Assert.Equal("r1", first.RecordingId);
        Assert.Equal("GBF079500001", first.Isrc);
        Assert.Equal("Camille Saint-Saëns", first.Composers);
        Assert.Equal("Charles Dutoit", first.Conductor);
        Assert.Equal("Piano Concerto no. 1 in D major, op. 17", first.Work);
    }

    [Fact]
    public void ReadReleaseCandidates_gives_one_per_medium()
    {
        var candidates = MusicBrainzClient.ReadReleaseCandidates(Element());

        Assert.Equal(2, candidates.Count);
        Assert.Equal(["CD", "DVD-Video"], candidates.Select(c => c.Format));
        Assert.Equal([2, 1], candidates.Select(c => c.TrackCount));
        Assert.All(candidates, c => Assert.Equal("Decca Classics", c.Label));
        Assert.All(candidates, c => Assert.Equal("530321f2-rg", c.ReleaseGroupId));
        Assert.Equal("1995-02-06", candidates[0].Date);
        Assert.Null(candidates[0].Disambiguation);
    }

    [Fact]
    public void A_label_credit_with_no_label_keeps_its_catalogue_number()
    {
        // A dump line writes a missing label as null, where the web service leaves the field out.
        var json = Release.Replace(
            "{ \"catalog-number\": \"443 865-2\", \"label\": { \"id\": \"l1\", \"name\": \"Decca Classics\" } }",
            "{ \"catalog-number\": \"82876 63548 2\", \"label\": null }");
        var element = JsonDocument.Parse(json).RootElement;

        var candidate = MusicBrainzClient.ReadReleaseCandidates(element)[0];
        var release = MusicBrainzClient.ReadRelease(element);

        Assert.Null(candidate.Label);
        Assert.Equal("82876 63548 2", candidate.CatalogNumber);
        Assert.Null(release.Label);
        Assert.Equal("82876 63548 2", release.CatalogNumber);
    }

    [Fact]
    public void ReadDvdCandidates_keeps_only_the_dvd()
    {
        var dvd = Assert.Single(MusicBrainzClient.ReadDvdCandidates(Element()));

        Assert.Equal("DVD-Video", dvd.Format);
        Assert.Equal(2u, dvd.MediumPosition);
        Assert.Equal(1, dvd.TrackCount);
    }

    [Fact]
    public void Track_popularity_reads_an_element_as_it_reads_text()
    {
        var fromElement = TrackPopularity.Tracks(Element());

        Assert.Equal(TrackPopularity.Tracks(Release), fromElement);
        Assert.Equal(["r1", "r2", "r3"], fromElement.Select(t => t.RecordingMbid));
    }
}
