using RPM.Core.Cloud;

namespace RPM.Core.Tests;

/// <summary>The room that tracks under way hold in the account (<see cref="UploadRoom"/>).</summary>
public class UploadRoomTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private CloudSpace _space = new(UsedBytes: 0, QuotaBytes: 100);

    private UploadRoom Room() => new(() => _space);

    [Fact]
    public async Task Two_tracks_do_not_count_on_the_same_room()
    {
        var room = Room();
        var first = await room.ReserveAsync(60, CancellationToken.None);
        var second = room.ReserveAsync(60, CancellationToken.None);
        Assert.False(second.IsCompleted);

        // The first one failed, so its room is free again.
        first!.Dispose();
        Assert.NotNull(await second.WaitAsync(Soon));
    }

    [Fact]
    public async Task A_track_that_waits_is_refused_once_the_one_before_it_was_stored()
    {
        var room = Room();
        var first = await room.ReserveAsync(60, CancellationToken.None);
        var second = room.ReserveAsync(60, CancellationToken.None);

        _space = new(UsedBytes: 60, QuotaBytes: 100);
        first!.Dispose();

        var full = await Assert.ThrowsAsync<CloudQuotaExceededException>(() => second.WaitAsync(Soon));
        Assert.Equal((60, 100), (full.UsedBytes, full.QuotaBytes));
    }

    [Fact]
    public async Task A_track_larger_than_the_free_room_is_refused_at_once()
        => await Assert.ThrowsAsync<CloudQuotaExceededException>(() => Room().ReserveAsync(101, CancellationToken.None));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Room_that_is_unlimited_or_not_known_refuses_nothing(bool unlimited)
    {
        _space = unlimited ? new(0, 0, Unlimited: true) : CloudSpace.Unknown;
        var room = Room();
        for (var i = 0; i < 12; i++)
            Assert.NotNull(await room.ReserveAsync(long.MaxValue / 100, CancellationToken.None));
    }

    [Fact]
    public async Task A_cancelled_wait_holds_no_room()
    {
        var room = Room();
        var first = await room.ReserveAsync(60, CancellationToken.None);
        using var stop = new CancellationTokenSource();
        var second = room.ReserveAsync(60, stop.Token);
        await stop.CancelAsync();
        Assert.Null(await second.WaitAsync(Soon));

        // Giving a place back twice counts once.
        first!.Dispose();
        first.Dispose();
        Assert.NotNull(await room.ReserveAsync(100, CancellationToken.None));
        Assert.False(room.ReserveAsync(1, CancellationToken.None).IsCompleted);
    }
}
