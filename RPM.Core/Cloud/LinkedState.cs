namespace RPM.Core.Cloud.Linked;

/// <summary>
/// Whether rpm can read a linked track's file now. Stored in <c>tracks.cloud_linked_state</c>, so the
/// numbers must not change.
/// </summary>
public enum LinkedState
{
    /// <summary>The file is there and rpm can read it. Also the value on every row that is not linked.</summary>
    Available = 0,

    /// <summary>The file is gone from the person's storage. The row stays and is not shown.</summary>
    Missing = 1,

    /// <summary>The provider refused rpm's sign-in. The row is shown; playing it asks the person to sign
    /// in again.</summary>
    NeedsSignin = 2,
}

/// <summary>The wire values of <see cref="LinkedState"/>.</summary>
public static class LinkedStates
{
    /// <summary>The state the cloud API sends (<c>available</c>, <c>missing</c>, <c>needs-signin</c>).
    /// A value this build does not know reads as available, so a new state shows the row and does not
    /// hide it.</summary>
    public static LinkedState From(string? state) => state switch
    {
        "missing" => LinkedState.Missing,
        "needs-signin" => LinkedState.NeedsSignin,
        _ => LinkedState.Available,
    };
}
