using RPM.Core.Cloud;

namespace RPM.Core.Tests;

/// <summary>
/// A listing of the cloud catalogue can still hold a track whose cloud copy this app has just deleted: it was
/// asked for before the delete returned, or the store had not caught up yet. Those tracks are left out, so the
/// mirror does not add them back as cloud rows with no audio behind them.
/// </summary>
public class CloudDeletionsTests
{
    private static CloudTrack Track(string id, long updatedAt) =>
        new(id, "", $"A/B/{id}.flac", 1, id, "A", "B", 1, UpdatedAt: updatedAt);

    [Fact]
    public void A_listing_asked_for_before_the_delete_leaves_the_track_out()
    {
        var deletions = new CloudDeletions();
        deletions.Deleted("one", stamp: 100, at: 50);

        var fresh = deletions.Fresh(new CloudListing([Track("one", 200), Track("two", 100)], AskedAt: 40));

        Assert.Equal(["two"], fresh.Select(t => t.RpmId));
    }

    [Fact]
    public void A_listing_asked_for_after_the_delete_leaves_the_track_out_while_its_row_is_the_deleted_one()
    {
        var deletions = new CloudDeletions();
        deletions.Deleted("one", stamp: 100, at: 50);

        var fresh = deletions.Fresh(new CloudListing([Track("one", 100)], AskedAt: 60));

        Assert.Empty(fresh);
    }

    [Fact]
    public void A_track_uploaded_again_after_the_delete_is_kept()
    {
        var deletions = new CloudDeletions();
        deletions.Deleted("one", stamp: 100, at: 50);

        var fresh = deletions.Fresh(new CloudListing([Track("one", 101)], AskedAt: 60));

        Assert.Equal(["one"], fresh.Select(t => t.RpmId));
    }

    [Fact]
    public void With_nothing_deleted_the_listing_is_used_as_it_is()
    {
        var tracks = new[] { Track("one", 100) };

        Assert.Same(tracks, new CloudDeletions().Fresh(new CloudListing(tracks, AskedAt: 1)));
    }

    [Fact]
    public async Task A_listing_takes_its_time_before_the_request_is_sent()
    {
        long? sentAfter = null;
        var listing = await CloudListing.ReadAsync(_ =>
        {
            sentAfter = System.Diagnostics.Stopwatch.GetTimestamp();
            return Task.FromResult<IReadOnlyList<CloudTrack>>([]);
        }, CancellationToken.None);

        Assert.True(listing.AskedAt <= sentAfter);
    }
}
