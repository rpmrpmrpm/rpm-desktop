using RPM.Core.Library;
using RPM.Core.Metadata.Providers;
using RPM.Fingerprint.Catalog;

namespace RPM.Core.Tests;

/// <summary>rpm's own records ("rpm-...") are not MusicBrainz records, and their ids are never given out as
/// MusicBrainz ids.</summary>
public class EntryIdsTests
{
    [Theory]
    [InlineData("rpm-0f3c9a", true)]
    [InlineData("RPM-0F3C9A", true)]
    [InlineData(" rpm-1", true)]
    [InlineData("8e1b9c2d-0000-4000-8000-000000000001", false)]
    [InlineData("rpmx-1", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void An_rpm_id_is_told_by_its_prefix(string? id, bool rpm) => Assert.Equal(rpm, EntryIds.IsRpm(id));

    [Fact]
    public void An_album_linked_to_an_rpm_release_has_no_musicbrainz_release_id()
    {
        var linked = new AlbumMeta("Halo", false, 0, null, 0, "rpm-0f3c9a", ReleaseProvider: RpmMetadataProvider.ProviderId);

        Assert.True(linked.IsLinkedToPressing);
        Assert.Null(linked.MusicBrainzReleaseId);
    }

    [Fact]
    public void An_album_linked_to_a_musicbrainz_release_gives_its_id()
    {
        const string Mb = "11111111-2222-4333-8444-555555555555";
        var linked = new AlbumMeta("Halo", false, 0, null, 0, Mb, ReleaseProvider: RpmMetadataProvider.ProviderId);

        Assert.Equal(Mb, linked.MusicBrainzReleaseId);
    }
}
