namespace RPM.Core.Cloud;

/// <summary>
/// How much cloud storage an account pays for. The values are in order of size, so a larger stop
/// compares greater. <see cref="Free"/> is the 25 GB every account has without paying.
/// </summary>
public enum StorageStop { Free, Gb100, Gb250, Unlimited }

/// <summary>
/// The storage stops by the names the accounts service uses in <c>grStorageStop</c>. These names are
/// the same in the service, the web app and here. Change them together.
/// </summary>
public static class StorageStops
{
    /// <summary>Every stop, smallest first. This is the order of the supporter slider.</summary>
    public static readonly IReadOnlyList<StorageStop> All =
        [StorageStop.Free, StorageStop.Gb100, StorageStop.Gb250, StorageStop.Unlimited];

    public static string WireName(StorageStop stop) => stop switch
    {
        StorageStop.Free => "free",
        StorageStop.Gb100 => "gb100",
        StorageStop.Gb250 => "gb250",
        StorageStop.Unlimited => "unlimited",
        _ => throw new ArgumentOutOfRangeException(nameof(stop), stop, null),
    };

    /// <summary>The stop a name stands for. A name that is not known throws: an account whose stop is
    /// not known must not be read as a free account.</summary>
    /// <exception cref="FormatException">The name is not one of the four.</exception>
    public static StorageStop FromWire(string? wire)
    {
        foreach (var stop in All)
            if (string.Equals(WireName(stop), wire, StringComparison.Ordinal))
                return stop;
        throw new FormatException($"Unknown storage stop: {wire ?? "(none)"}");
    }

    /// <summary>Whether the stop is paid for. Every paid stop has all the supporter features.</summary>
    public static bool IsPaid(StorageStop stop) => stop != StorageStop.Free;
}
