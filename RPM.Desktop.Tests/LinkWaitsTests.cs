using RPM.Desktop.Presentation.Settings;

namespace RPM.Desktop.Tests;

/// <summary>
/// The links of the linked storage card that wait for the person to finish on the provider's page. A wait
/// ends when its row's Cancel is pressed or when the page closes, so a closed browser tab never leaves the
/// row's buttons off until the time limit.
/// </summary>
public class LinkWaitsTests
{
    [Fact]
    public void Cancel_ends_only_the_wait_of_its_provider()
    {
        using var page = new CancellationTokenSource();
        var waits = new LinkWaits();
        var dropbox = waits.Start("dropbox", page.Token);
        var onedrive = waits.Start("onedrive", page.Token);

        waits.Cancel("dropbox");

        Assert.True(dropbox.IsCancellationRequested);
        Assert.False(onedrive.IsCancellationRequested);
    }

    [Fact]
    public void Closing_the_page_ends_every_wait()
    {
        using var page = new CancellationTokenSource();
        var waits = new LinkWaits();
        var dropbox = waits.Start("dropbox", page.Token);
        var onedrive = waits.Start("onedrive", page.Token);

        page.Cancel();

        Assert.True(dropbox.IsCancellationRequested);
        Assert.True(onedrive.IsCancellationRequested);
    }

    [Fact]
    public void A_wait_is_shown_from_its_start_to_its_end()
    {
        using var page = new CancellationTokenSource();
        var waits = new LinkWaits();
        Assert.False(waits.IsWaiting("dropbox"));

        waits.Start("dropbox", page.Token);
        Assert.True(waits.IsWaiting("dropbox"));

        waits.End("dropbox");
        Assert.False(waits.IsWaiting("dropbox"));
        waits.Cancel("dropbox");
    }
}
