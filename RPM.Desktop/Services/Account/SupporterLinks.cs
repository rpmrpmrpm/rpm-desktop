using Microsoft.Extensions.DependencyInjection;
using RPM.Core.Cloud;

namespace RPM.Desktop.Services.Account;

/// <summary>
/// Where people go to support rpm, and how the desktop app opens that page.
///
/// <para>The supporter slider (<c>SupporterStopsPanel</c>, in the supporter window and on the cloud
/// settings page) opens a checkout for the stop chosen through <see cref="OpenBecomeSupporterAsync"/>.
/// The recognition window and the last step of the setup open the supporter window, so the amount is
/// always chosen on the slider. The website's address is <see cref="RPM.Core.Cloud.RpmSite"/>, because
/// the phone app offers the same link and the two must stay the same.</para>
/// </summary>
public static class SupporterLinks
{
    /// <summary>The app's own page.</summary>
    public const string BecomeSupporterUrl = RPM.Core.Cloud.RpmSite.BecomeSupporter;

    /// <summary>
    /// Opens a place to pay for a storage stop in the user's browser. For a signed-in account that is a
    /// Stripe Checkout for that account, so the payment reaches it. When no checkout could be had, it is
    /// the website's supporter page, which leads to the web app and the same checkout. Best effort:
    /// nothing here throws out of a click handler.
    /// </summary>
    /// <param name="stop">The paid stop chosen on the slider.</param>
    public static async Task OpenBecomeSupporterAsync(StorageStop stop)
    {
        var supporter = App.Services.GetRequiredService<SupporterService>();
        Open(WhereToPay(await supporter.CheckoutAsync(stop)));
    }

    /// <summary>Opens the website's supporter page, for a window that cannot show the slider because the
    /// account's standing is not known.</summary>
    public static void OpenWebsite() => Open(BecomeSupporterUrl);

    /// <summary>The string that says why the Stripe portal did not open.</summary>
    public static string ManageNoteKey(SupporterService.PaymentPage page) => page switch
    {
        SupporterService.PaymentPage.InStore inStore => inStore.NoteKey,
        SupporterService.PaymentPage.NoPayments => "Supporter_NoSubscription",
        _ => "Supporter_CheckoutFailed",
    };

    /// <summary>The address to open for an answer from the accounts service.</summary>
    public static string WhereToPay(SupporterService.PaymentPage page) =>
        page is SupporterService.PaymentPage.At at ? at.Url : BecomeSupporterUrl;

    /// <summary>Opens a Stripe page in the user's browser. Best effort, like the supporter page.</summary>
    public static void OpenPage(SupporterService.PaymentPage.At page) => Open(page.Url);

    private static void Open(string url)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch
        {
            // Nothing to say and nothing to do. The address is also shown as text on the settings page.
        }
    }
}
