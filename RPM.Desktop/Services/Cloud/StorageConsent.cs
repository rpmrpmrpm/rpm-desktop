using RPM.Desktop.Services.Account;
using RPM.Desktop.Strings;

namespace RPM.Desktop.Services.Cloud;

/// <summary>
/// Shows a provider's consent page and brings back its answer. One is made for each link and disposed
/// after it.
/// </summary>
public interface IStorageConsent : IDisposable
{
    /// <summary>The way back that <c>connections/{provider}/start</c> is told: <c>rpm</c> or
    /// <c>loopback</c>.</summary>
    string NativeScheme { get; }

    /// <summary>The port the browser comes back to, for <c>loopback</c>. Null otherwise.</summary>
    int? Port { get; }

    /// <summary>Shows <paramref name="page"/> and waits for the answer.</summary>
    Task<StorageReturn> ShowAsync(Uri page, string provider, CancellationToken ct);
}

/// <summary>The consent sheet for this computer: the system sheet on macOS, the browser and a loopback port
/// on Windows and Linux, as for social sign-in.</summary>
public static partial class StorageConsent
{
    /// <summary>How long the browser has to come back on Windows and Linux, as for social sign-in.</summary>
    public static readonly TimeSpan BrowserLimit = TimeSpan.FromMinutes(3);

    public static IStorageConsent ForThisComputer() =>
        MacWebAuth.Applicable ? new MacSheet() : new Loopback();

    /// <summary>ASWebAuthenticationSession. It closes itself when the accounts service sends the browser to
    /// <c>rpm://storage?…</c>. It must be started on the UI thread.</summary>
    private sealed partial class MacSheet : IStorageConsent
    {
        public string NativeScheme => MacWebAuth.CallbackScheme;
        public int? Port => null;

        public async Task<StorageReturn> ShowAsync(Uri page, string provider, CancellationToken ct) =>
            await MacWebAuth.AuthenticateAsync(page, ct) is { } callback
                ? StorageReturn.FromCallback(callback, provider)
                : new StorageReturn.Closed();

        public void Dispose() { }
    }

    /// <summary>The person's browser, coming back to a port on <c>127.0.0.1</c>. A browser tab cannot be
    /// seen closing, so a link that is not finished ends after <see cref="BrowserLimit"/>.</summary>
    private sealed partial class Loopback : IStorageConsent
    {
        private readonly LoopbackCallback _listener = LoopbackCallback.Open();

        public string NativeScheme => "loopback";
        public int? Port => _listener.Port;

        public async Task<StorageReturn> ShowAsync(Uri page, string provider, CancellationToken ct)
        {
            await Windows.System.Launcher.LaunchUriAsync(page);

            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(BrowserLimit);
            try
            {
                var done = LoopbackCallback.Page(Loc.Get("Linked_BrowserDoneTitle"), Loc.Get("Linked_BrowserDoneBody"));
                return await _listener.WaitForStorageAsync(provider, done, limit.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return new StorageReturn.TimedOut();
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}
