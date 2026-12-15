using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using RPM.Core.Cloud;
using RPM.Core.Cloud.Linked;
using RPM.Core.Net;
using RPM.Desktop.Services.Account;

namespace RPM.Desktop.Services.Cloud;

/// <summary>What the linked storage card can show.</summary>
public abstract record LinkedCardState
{
    private LinkedCardState() { }

    /// <summary>Nobody is signed in to rpm, so there is nothing to ask.</summary>
    public sealed record SignedOut : LinkedCardState;

    /// <summary>The list could not be read. This is never shown as "Not linked".</summary>
    public sealed record Failed : LinkedCardState;

    /// <summary>The linked accounts. An empty list means nothing is linked. <paramref name="Access"/> says
    /// whether the person may link, as the server decides.</summary>
    public sealed record Ready(IReadOnlyList<LinkedSourceEntry> Sources, LinkAccess Access) : LinkedCardState;
}

/// <summary>How an attempt to link an account ended.</summary>
public abstract record LinkOutcome
{
    private LinkOutcome() { }

    /// <summary>The account is linked. <paramref name="AccountName"/> is its name at the provider.</summary>
    public sealed record Linked(string AccountName) : LinkOutcome;

    /// <summary>The person closed the consent sheet. Nothing changed.</summary>
    public sealed record Cancelled : LinkOutcome;

    /// <summary>The browser did not come back within <see cref="StorageConsent.BrowserLimit"/>.</summary>
    public sealed record TimedOut : LinkOutcome;

    /// <summary>The person refused at the provider.</summary>
    public sealed record Refused : LinkOutcome;

    /// <summary>Another account of this provider is linked, named <paramref name="LinkedAccount"/>. Nothing
    /// changed. Linking again with <c>replace</c> replaces it.</summary>
    public sealed record OtherAccount(string LinkedAccount) : LinkOutcome;

    /// <summary>The account signed in to has no drive, such as a Microsoft work or school account without
    /// OneDrive. Nothing changed.</summary>
    public sealed record NoDrive : LinkOutcome;

    /// <summary>The link took too long between the consent and <c>finish</c>, or was finished already.</summary>
    public sealed record Expired : LinkOutcome;

    /// <summary>Anything else. The reason is in the log.</summary>
    public sealed record Failed : LinkOutcome;
}

/// <summary>
/// Links and unlinks the person's Dropbox and OneDrive, and chooses the folders rpm reads there.
///
/// <para>A link has three steps. <c>connections/{provider}/start</c> on the accounts service gives the
/// provider's consent page. The page is shown (see <see cref="IStorageConsent"/>), and the accounts service
/// hands the provider's code back to this app. <c>connections/{provider}/finish</c> then makes the link with
/// that code and this app's sign-in. The provider's tokens never reach the app.</para>
///
/// <para>The rest goes to the cloud API (<see cref="RpmCloudClient"/>): the list of linked accounts, the
/// folders, and unlinking, which removes the account's tracks from the library first.</para>
/// </summary>
public sealed partial class LinkedStorageService
{
    private readonly AuthService _auth;
    private readonly RpmCloudClient _cloud;
    private readonly HttpClient _accounts;
    private readonly Func<IStorageConsent> _consent;
    private readonly ILogger _log;

    public LinkedStorageService(AuthService auth, RpmCloudClient cloud, ILogger<LinkedStorageService> log)
        : this(auth, cloud, Wire.Outside(Destination.Service(AuthService.AccountsBase), TimeSpan.FromSeconds(20)),
               StorageConsent.ForThisComputer, log)
    {
    }

    /// <param name="accounts">The accounts service, at its base address.</param>
    /// <param name="consent">Makes the consent sheet for one link.</param>
    internal LinkedStorageService(
        AuthService auth, RpmCloudClient cloud, HttpClient accounts, Func<IStorageConsent> consent, ILogger log)
    {
        _auth = auth;
        _cloud = cloud;
        _accounts = accounts;
        _consent = consent;
        _log = log;
    }

    /// <summary>The last list the card showed, with the account and the access it was shown with. It lasts
    /// while the app runs, so the settings window opens with the list and not with a wait. Set and read on
    /// the UI thread.</summary>
    public (string Account, LinkAccess Access, LinkedCardState.Ready State)? LastShown { get; set; }

    /// <summary>The linked accounts, for the card. A list that cannot be read is
    /// <see cref="LinkedCardState.Failed"/>, never an empty list.</summary>
    public async Task<LinkedCardState> ReadAsync(CancellationToken ct)
    {
        if (!_auth.IsLoggedIn)
            return new LinkedCardState.SignedOut();
        try
        {
            var list = await _cloud.ListLinkedAsync(ct);
            // An answer without the list says nothing about what is linked.
            return list.Sources is { } sources ? new LinkedCardState.Ready(sources, list.Permission) : new LinkedCardState.Failed();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _log.LogWarning(ex, "[linked] the linked storage list could not be read");
            return new LinkedCardState.Failed();
        }
    }

    /// <summary>Links <paramref name="provider"/> (<c>dropbox</c> or <c>onedrive</c>).</summary>
    /// <param name="replace">The person agreed to replace the account of this provider that is linked now.
    /// Its tracks are removed from the library. False the first time: the answer is then
    /// <see cref="LinkOutcome.OtherAccount"/>, so the person can be asked.</param>
    public async Task<LinkOutcome> LinkAsync(string provider, bool replace, CancellationToken ct)
    {
        if (!_auth.IsLoggedIn)
            return new LinkOutcome.Failed();
        var name = Uri.EscapeDataString(provider);
        try
        {
            using var consent = _consent();

            using var started = await PostAsync(
                $"connections/{name}/start",
                JsonContent.Create(new StartBody(consent.NativeScheme, consent.Port), LinkedStorageJson.Default.StartBody),
                ct);
            if (!started.IsSuccessStatusCode)
            {
                _log.LogWarning("[linked] {Provider} link not started: {Status}", provider, (int)started.StatusCode);
                return new LinkOutcome.Failed();
            }
            var url = (await started.Content.ReadFromJsonAsync(LinkedStorageJson.Default.StartAnswer, ct))?.AuthorizeUrl;
            if (!Uri.TryCreate(url, UriKind.Absolute, out var page))
            {
                _log.LogWarning("[linked] {Provider} link started with no consent page", provider);
                return new LinkOutcome.Failed();
            }

            switch (await consent.ShowAsync(page, provider, ct))
            {
                case StorageReturn.Closed:
                    return new LinkOutcome.Cancelled();
                case StorageReturn.TimedOut:
                    return new LinkOutcome.TimedOut();
                case StorageReturn.Code back:
                    return await FinishAsync(provider, back, replace, ct);
                default:
                    return new LinkOutcome.Refused();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return new LinkOutcome.Cancelled();
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "[linked] {Provider} link failed", provider);
            return new LinkOutcome.Failed();
        }
    }

    private async Task<LinkOutcome> FinishAsync(string provider, StorageReturn.Code back, bool replace, CancellationToken ct)
    {
        using var finished = await PostAsync(
            $"connections/{Uri.EscapeDataString(provider)}/finish",
            JsonContent.Create(new FinishBody(back.State, back.Value, replace), LinkedStorageJson.Default.FinishBody),
            ct);

        switch (finished.StatusCode)
        {
            case HttpStatusCode.OK:
                var linked = await finished.Content.ReadFromJsonAsync(LinkedStorageJson.Default.FinishAnswer, ct);
                return new LinkOutcome.Linked(linked?.DisplayName ?? "");

            case HttpStatusCode.Conflict:
                var conflict = await finished.Content.ReadFromJsonAsync(LinkedStorageJson.Default.ConflictAnswer, ct);
                // An account the provider gave no name for is still another account, so the person is
                // asked. The question names the provider instead.
                if (conflict is { Reason: "other-account" })
                    return new LinkOutcome.OtherAccount(
                        conflict.LinkedAccount is { Length: > 0 } other ? other : LinkedProviders.Name(provider));
                if (conflict is { Reason: "no-drive" })
                    return new LinkOutcome.NoDrive();
                break;

            case HttpStatusCode.Gone:
                return new LinkOutcome.Expired();
        }

        _log.LogWarning("[linked] {Provider} link not finished: {Status}", provider, (int)finished.StatusCode);
        return new LinkOutcome.Failed();
    }

    /// <summary>What is directly in <paramref name="parentId"/>, or in the root of the drive when null:
    /// its folders, its audio files and its cover.</summary>
    public Task<DriveContents> ContentsAsync(string provider, string? parentId, CancellationToken ct) =>
        _cloud.LinkedContentsAsync(provider, parentId, ct);

    /// <summary>The audio files under <paramref name="folder"/> and their size, counted at the provider.</summary>
    public Task<FolderTally> TallyAsync(string provider, LinkedFolder folder, CancellationToken ct) =>
        _cloud.LinkedTallyAsync(provider, folder, ct);

    /// <summary>Replaces the folders rpm reads, and the folders inside them it leaves out, and starts a
    /// scan.</summary>
    public Task SaveFoldersAsync(
        string provider, IReadOnlyList<LinkedFolder> folders, IReadOnlyList<LinkedFolder> excluded, CancellationToken ct) =>
        _cloud.SetLinkedFoldersAsync(provider, folders, excluded, ct);

    /// <summary>Scans the account's folders now. The list read after this shows it as scanning.</summary>
    public Task ScanAsync(string provider, CancellationToken ct) =>
        _cloud.ScanLinkedAsync(provider, ct);

    /// <summary>How many of the account's tracks are under <paramref name="path"/>.</summary>
    public Task<int> CountAsync(string provider, string path, CancellationToken ct) =>
        _cloud.LinkedFolderCountAsync(provider, path, ct);

    /// <summary>Unlinks the account. Its tracks leave the library; the files stay at the provider.</summary>
    public Task UnlinkAsync(string provider, CancellationToken ct) =>
        _cloud.UnlinkStorageAsync(provider, ct);

    /// <summary>A POST to the accounts service with this app's sign-in.</summary>
    private async Task<HttpResponseMessage> PostAsync(string path, HttpContent content, CancellationToken ct)
    {
        var token = await _auth.GetAccessTokenAsync()
            ?? throw new InvalidOperationException("Not signed in to rpm.");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return await _accounts.SendAsync(request, ct);
    }

    // The bodies the accounts service takes and gives. Named types with a source-generated context: a
    // published build is Native AOT and serializes nothing by reflection.

    internal sealed record StartBody(
        [property: JsonPropertyName("nativeScheme")] string NativeScheme,
        [property: JsonPropertyName("port"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Port);

    internal sealed record StartAnswer([property: JsonPropertyName("authorizeUrl")] string? AuthorizeUrl);

    internal sealed record FinishBody(
        [property: JsonPropertyName("state")] string State,
        [property: JsonPropertyName("code")] string Code,
        [property: JsonPropertyName("replace")] bool Replace);

    internal sealed record FinishAnswer([property: JsonPropertyName("displayName")] string? DisplayName);

    internal sealed record ConflictAnswer(
        [property: JsonPropertyName("reason")] string? Reason,
        [property: JsonPropertyName("linkedAccount")] string? LinkedAccount);

    [JsonSerializable(typeof(StartBody))]
    [JsonSerializable(typeof(StartAnswer))]
    [JsonSerializable(typeof(FinishBody))]
    [JsonSerializable(typeof(FinishAnswer))]
    [JsonSerializable(typeof(ConflictAnswer))]
    internal sealed partial class LinkedStorageJson : JsonSerializerContext;
}
