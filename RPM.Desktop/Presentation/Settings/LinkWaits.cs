namespace RPM.Desktop.Presentation.Settings;

/// <summary>
/// The links of the linked storage card that wait for the person to finish on the provider's page, one per
/// provider. A wait ends when the person presses Cancel on its row (<see cref="Cancel"/>), or when the page
/// closes (the page's token given to <see cref="Start"/>). A browser tab cannot be seen closing, so without
/// this the row's buttons stay off until the time limit of the browser wait.
/// </summary>
public sealed class LinkWaits
{
    private readonly Dictionary<string, CancellationTokenSource> _waits = [];

    /// <summary>Starts the wait of <paramref name="provider"/> and returns its token. The token is
    /// cancelled by <see cref="Cancel"/> or by <paramref name="pageStop"/>. End the wait with
    /// <see cref="End"/>.</summary>
    public CancellationToken Start(string provider, CancellationToken pageStop)
    {
        End(provider);
        var wait = CancellationTokenSource.CreateLinkedTokenSource(pageStop);
        _waits[provider] = wait;
        return wait.Token;
    }

    /// <summary>Whether a link of <paramref name="provider"/> is waiting. Its row shows Cancel.</summary>
    public bool IsWaiting(string provider) => _waits.ContainsKey(provider);

    /// <summary>Ends the wait of <paramref name="provider"/> early. Nothing happens when there is none.</summary>
    public void Cancel(string provider)
    {
        if (_waits.TryGetValue(provider, out var wait))
            wait.Cancel();
    }

    /// <summary>The wait of <paramref name="provider"/> is over.</summary>
    public void End(string provider)
    {
        if (_waits.Remove(provider, out var wait))
            wait.Dispose();
    }
}
