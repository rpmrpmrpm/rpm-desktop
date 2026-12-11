using RPM.Core.Cloud;

namespace RPM.Core.Tests;

/// <summary>
/// The storage stops as the accounts service names them. An account whose stop is not known must not
/// be shown as a free account, so a name the app does not know is an error.
/// </summary>
public class StorageStopTests
{
    [Fact]
    public void Each_stop_has_the_service_s_name()
    {
        Assert.Equal(["free", "gb100", "gb250", "unlimited"], StorageStops.All.Select(StorageStops.WireName));
    }

    [Fact]
    public void Wire_names_read_back_to_the_same_stop()
    {
        foreach (var stop in StorageStops.All)
            Assert.Equal(stop, StorageStops.FromWire(StorageStops.WireName(stop)));
    }

    [Theory]
    [InlineData("gb500")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("Unlimited")]
    public void A_name_it_does_not_know_throws(string? wire)
    {
        Assert.Throws<FormatException>(() => StorageStops.FromWire(wire));
    }

    [Fact]
    public void Free_is_the_only_stop_nobody_pays_for()
    {
        Assert.Equal([StorageStop.Gb100, StorageStop.Gb250, StorageStop.Unlimited], StorageStops.All.Where(StorageStops.IsPaid));
    }
}
