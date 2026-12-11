using System.Net;
using RPM.Core.Cloud;
using RPM.Desktop.Presentation.Controls;
using RPM.Desktop.Services.Account;

namespace RPM.Desktop.Tests;

/// <summary>
/// The storage stops on the desktop: what the account service says the account pays for, what the
/// supporter slider offers for each stop, and how the answer to a change of stop is read.
/// </summary>
public class SupporterStopsTests
{
    private static SupporterService.Status Free => new(false, null, IsTester: false, Stop: StorageStop.Free, Store: null);
    private static SupporterService.Status Tester => new(true, null, IsTester: true, Stop: StorageStop.Free, Store: null);
    private static SupporterService.Status Paying(StorageStop stop) =>
        new(true, DateTimeOffset.UtcNow.AddMonths(1), IsTester: false, Stop: stop, Store: null);

    // ── what the account service says ──

    [Fact]
    public void The_account_says_its_stop_and_the_store_that_pays()
    {
        var status = SupporterService.Status.FromMe(
            """{"grSupporter":true,"grSupporterUntil":1800000000,"grTester":false,"grStorageStop":"unlimited","grSupporterStore":"apple"}""");

        Assert.Equal(StorageStop.Unlimited, status.Stop);
        Assert.Equal("apple", status.Store);
        Assert.True(status.IsSupporter);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000), status.Until);
    }

    [Fact]
    public void A_stripe_supporter_has_no_store()
    {
        var status = SupporterService.Status.FromMe(
            """{"grSupporter":true,"grSupporterUntil":1800000000,"grStorageStop":"gb100","grSupporterStore":null}""");

        Assert.Equal(StorageStop.Gb100, status.Stop);
        Assert.Null(status.Store);
        Assert.False(status.IsTester);
    }

    [Fact]
    public void A_store_the_app_does_not_know_is_no_store()
    {
        var status = SupporterService.Status.FromMe("""{"grSupporter":true,"grStorageStop":"unlimited","grSupporterStore":"stripe"}""");

        Assert.Null(status.Store);
    }

    [Theory]
    [InlineData("""{"grSupporter":false,"grStorageStop":"gb500"}""")]
    [InlineData("""{"grSupporter":false}""")]
    public void An_account_whose_stop_is_not_known_is_not_read_as_free(string json)
    {
        Assert.Throws<FormatException>(() => SupporterService.Status.FromMe(json));
    }

    // ── what the slider offers ──

    [Fact]
    public void The_slider_is_for_accounts_whose_stop_is_known_and_not_paid_in_a_store()
    {
        Assert.True(SupporterOffer.ShowsSlider(Free));
        Assert.True(SupporterOffer.ShowsSlider(Tester));
        Assert.True(SupporterOffer.ShowsSlider(Paying(StorageStop.Gb250)));

        // Not known: offer nothing.
        Assert.False(SupporterOffer.ShowsSlider(null));
        // A standing remembered from an earlier run has no stop.
        Assert.False(SupporterOffer.ShowsSlider(Paying(StorageStop.Gb100) with { Stop = null }));
        // A store subscription is changed in the store.
        Assert.False(SupporterOffer.ShowsSlider(Paying(StorageStop.Unlimited) with { Store = "google" }));
    }

    [Fact]
    public void The_slider_opens_on_the_stop_paid_for_or_on_unlimited()
    {
        Assert.Equal(StorageStop.Unlimited, SupporterOffer.Opening(Free));
        Assert.Equal(StorageStop.Unlimited, SupporterOffer.Opening(Tester));
        Assert.Equal(StorageStop.Gb100, SupporterOffer.Opening(Paying(StorageStop.Gb100)));
    }

    [Fact]
    public void Someone_who_does_not_pay_checks_out_for_the_stop_chosen()
    {
        Assert.Equal(new SupporterOffer.Action.Checkout(StorageStop.Gb250), SupporterOffer.ActionFor(Free, StorageStop.Gb250));
        Assert.Equal(new SupporterOffer.Action.Checkout(StorageStop.Gb100), SupporterOffer.ActionFor(Tester, StorageStop.Gb100));
        Assert.IsType<SupporterOffer.Action.Nothing>(SupporterOffer.ActionFor(Free, StorageStop.Free));
    }

    [Fact]
    public void A_supporter_changes_to_another_paid_stop()
    {
        Assert.Equal(new SupporterOffer.Action.Change(StorageStop.Unlimited, Up: true), SupporterOffer.ActionFor(Paying(StorageStop.Gb100), StorageStop.Unlimited));
        Assert.Equal(new SupporterOffer.Action.Change(StorageStop.Gb100, Up: false), SupporterOffer.ActionFor(Paying(StorageStop.Unlimited), StorageStop.Gb100));
    }

    [Fact]
    public void A_supporter_manages_the_subscription_on_their_own_stop_and_on_free()
    {
        // Cancelling is done in the Stripe portal, so Free is not a change of stop.
        Assert.IsType<SupporterOffer.Action.Manage>(SupporterOffer.ActionFor(Paying(StorageStop.Gb250), StorageStop.Gb250));
        Assert.IsType<SupporterOffer.Action.Manage>(SupporterOffer.ActionFor(Paying(StorageStop.Gb250), StorageStop.Free));
    }

    // ── what a change sends ──

    [Fact]
    public void A_change_says_whether_the_app_showed_a_charge()
    {
        // The server charges only a change the app showed as charged today.
        Assert.Equal("""{"stop":"gb250","up":false}""", SupporterService.ChangeBody(StorageStop.Gb250, up: false));
        Assert.Equal("""{"stop":"unlimited","up":true}""", SupporterService.ChangeBody(StorageStop.Unlimited, up: true));
    }

    // ── the setup's last step ──

    [Fact]
    public void The_setup_names_the_storage_range_and_not_unlimited()
    {
        // The step says "From €5 / $5 a month", and €5 buys 100 GB.
        Assert.Equal(SupporterPerks.All.Count, SupporterPerks.ForSetup.Count);
        Assert.DoesNotContain(SupporterPerks.ForSetup, p => p.StringKey == "Supporter_PerkStorage");
        Assert.Equal("Supporter_PerkStorageRange", SupporterPerks.ForSetup[0].StringKey);
        Assert.Equal(SupporterPerks.All.Select(p => p.Glyph), SupporterPerks.ForSetup.Select(p => p.Glyph));
    }

    // ── the answer to a change ──

    [Fact]
    public void A_move_up_is_applied_now()
    {
        Assert.Equal(new SupporterService.StopChange.Up(StorageStop.Gb250),
            SupporterService.StopChange.Read(HttpStatusCode.OK, """{"stop":"gb250","up":true,"keepsUntil":1800000000}"""));
    }

    [Fact]
    public void A_move_down_keeps_the_stop_paid_for_until_a_date()
    {
        Assert.Equal(new SupporterService.StopChange.Down(StorageStop.Gb100, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000)),
            SupporterService.StopChange.Read(HttpStatusCode.OK, """{"stop":"gb100","up":false,"keepsUntil":1800000000}"""));
    }

    [Fact]
    public void The_stop_already_paid_for_is_no_change()
    {
        Assert.IsType<SupporterService.StopChange.Same>(SupporterService.StopChange.Read(HttpStatusCode.OK, """{"same":true}"""));
    }

    [Fact]
    public void A_declined_card_and_no_subscription_are_said_as_they_are()
    {
        Assert.IsType<SupporterService.StopChange.Declined>(SupporterService.StopChange.Read(HttpStatusCode.PaymentRequired, """{"error":"x"}"""));
        Assert.IsType<SupporterService.StopChange.NoSubscription>(SupporterService.StopChange.Read(HttpStatusCode.NotFound, """{"error":"x"}"""));
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, """{"error":"x"}""")]
    [InlineData(HttpStatusCode.Conflict, """{"store":"apple"}""")]
    [InlineData(HttpStatusCode.OK, """{"stop":"free","up":false,"keepsUntil":1}""")]
    [InlineData(HttpStatusCode.OK, """{"stop":"gb500","up":true,"keepsUntil":1}""")]
    [InlineData(HttpStatusCode.OK, """{"stop":"gb100","up":false}""")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, "")]
    public void Anything_else_is_a_failure(HttpStatusCode status, string body)
    {
        Assert.IsType<SupporterService.StopChange.Failed>(SupporterService.StopChange.Read(status, body));
    }
}
