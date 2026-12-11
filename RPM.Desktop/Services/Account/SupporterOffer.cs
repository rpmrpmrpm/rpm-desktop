using RPM.Core.Cloud;

namespace RPM.Desktop.Services.Account;

/// <summary>
/// What the supporter slider offers: whether it is shown, where it opens, and what its button does for
/// the stop chosen. These rules need no window, so they are here and not in the control.
/// </summary>
public static class SupporterOffer
{
    /// <summary>What the slider's button does for the stop chosen.</summary>
    public abstract record Action
    {
        private Action() { }

        /// <summary>No button: the account pays nothing and Free is chosen.</summary>
        public sealed record Nothing : Action;

        /// <summary>A Stripe checkout for the stop, for an account that does not pay.</summary>
        public sealed record Checkout(StorageStop Stop) : Action;

        /// <summary>A change of the Stripe subscription to another paid stop. <c>Up</c> is a higher stop,
        /// which is paid and applied now.</summary>
        public sealed record Change(StorageStop Stop, bool Up) : Action;

        /// <summary>The Stripe portal: on the stop paid for, and on Free, because cancelling is done there.</summary>
        public sealed record Manage : Action;
    }

    /// <summary>
    /// Whether the slider is shown. It is not shown when the standing is not known, when the stop is not
    /// known (a standing remembered from an earlier run), or when a store pays, because a store
    /// subscription is changed in the store.
    /// </summary>
    public static bool ShowsSlider(SupporterService.Status? status) =>
        status is { Stop: not null, Store: null };

    /// <summary>The stop paid for, or Unlimited for an account that does not pay.</summary>
    public static StorageStop Opening(SupporterService.Status status) =>
        Paid(status) is { } paid ? paid : StorageStop.Unlimited;

    public static Action ActionFor(SupporterService.Status status, StorageStop chosen)
    {
        if (Paid(status) is not { } paid)
            return StorageStops.IsPaid(chosen) ? new Action.Checkout(chosen) : new Action.Nothing();

        return chosen == paid || chosen == StorageStop.Free
            ? new Action.Manage()
            : new Action.Change(chosen, Up: chosen > paid);
    }

    /// <summary>The stop the account pays for, or null when it pays for none or the stop is not known.</summary>
    private static StorageStop? Paid(SupporterService.Status status) =>
        status.Stop is { } stop && StorageStops.IsPaid(stop) ? stop : null;
}
