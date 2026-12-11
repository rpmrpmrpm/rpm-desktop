using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RPM.Core.Cloud.Linked;
using RPM.Core.Cloud;
using RPM.Desktop.Services.Account;
using RPM.Desktop.Services.Cloud;

namespace RPM.Desktop.Tests;

/// <summary>
/// Linking Dropbox or OneDrive from the desktop: the consent page, the code that comes back, and the
/// accounts service's answer to <c>finish</c>. A link that does not finish changes nothing, and a list that
/// cannot be read is an error, never "nothing linked".
/// </summary>
public sealed class LinkedStorageServiceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rpm-linked-tests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    /// <summary>Answers each request from <see cref="Answer"/> and keeps what was asked.</summary>
    private sealed class FakeApi : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Body)> Asked { get; } = [];

        public Func<Uri, (HttpStatusCode Status, string Body)> Answer { get; set; } = uri =>
            uri.AbsolutePath.EndsWith("/start", StringComparison.Ordinal)
                ? (HttpStatusCode.OK, """{"authorizeUrl":"https://www.dropbox.com/oauth2/authorize?state=s1"}""")
                : (HttpStatusCode.OK, """{"provider":"dropbox","displayName":"Ann","canWrite":true}""");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Asked.Add((request.Method, request.RequestUri!.AbsolutePath, body));
            var (status, json) = Answer(request.RequestUri!);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    /// <summary>A consent sheet that gives <see cref="Back"/> without showing anything.</summary>
    private sealed class FakeConsent(StorageReturn back) : IStorageConsent
    {
        public StorageReturn Back { get; } = back;
        public Uri? Shown { get; private set; }
        public string NativeScheme => "loopback";
        public int? Port => 53123;

        public Task<StorageReturn> ShowAsync(Uri page, string provider, CancellationToken ct)
        {
            Shown = page;
            return Task.FromResult(Back);
        }

        public void Dispose() { }
    }

    private AuthService SignedIn()
    {
        Directory.CreateDirectory(_dir);
        var auth = TestSessions.Auth(_dir);
        auth.SeedSession(new AuthService.Session(
            UserId: "u1", Email: "someone@example.com", DisplayName: "Someone",
            AccessToken: "token", RefreshToken: "refresh", ExpiresUtc: DateTime.UtcNow.AddHours(1)));
        return auth;
    }

    private static RpmCloudClient Cloud(FakeApi api)
    {
        var http = new HttpClient(api) { BaseAddress = new Uri("https://api.test/") };
        return new RpmCloudClient(http, http, _ => Task.FromResult<string?>("token"));
    }

    private static LinkedStorageService Service(AuthService auth, FakeApi cloud, FakeApi accounts, FakeConsent consent) =>
        new(auth, Cloud(cloud), new HttpClient(accounts) { BaseAddress = new Uri("https://accounts.test/") },
            () => consent, NullLogger<LinkedStorageService>.Instance);

    [Fact]
    public async Task A_closed_sheet_changes_nothing()
    {
        var accounts = new FakeApi();
        var consent = new FakeConsent(new StorageReturn.Closed());

        var outcome = await Service(SignedIn(), new FakeApi(), accounts, consent).LinkAsync("dropbox", replace: false, default);

        Assert.IsType<LinkOutcome.Cancelled>(outcome);
        Assert.NotNull(consent.Shown);
        var (method, path, body) = Assert.Single(accounts.Asked);
        Assert.Equal((HttpMethod.Post, "/connections/dropbox/start"), (method, path));
        Assert.Equal("""{"nativeScheme":"loopback","port":53123}""", body);
    }

    [Fact]
    public async Task A_finished_link_is_linked_with_the_account_name()
    {
        var accounts = new FakeApi();
        var consent = new FakeConsent(new StorageReturn.Code("s1", "c1"));

        var outcome = await Service(SignedIn(), new FakeApi(), accounts, consent).LinkAsync("dropbox", replace: true, default);

        Assert.Equal(new LinkOutcome.Linked("Ann"), outcome);
        Assert.Equal(new Uri("https://www.dropbox.com/oauth2/authorize?state=s1"), consent.Shown);
        Assert.Equal(
            ("/connections/dropbox/finish", """{"state":"s1","code":"c1","replace":true}"""),
            (accounts.Asked[1].Path, accounts.Asked[1].Body));
    }

    [Fact]
    public async Task A_finish_409_is_other_account_with_its_name()
    {
        var accounts = new FakeApi();
        var start = accounts.Answer;
        accounts.Answer = uri => uri.AbsolutePath.EndsWith("/finish", StringComparison.Ordinal)
            ? (HttpStatusCode.Conflict, """{"reason":"other-account","linkedAccount":"Bob"}""")
            : start(uri);

        var outcome = await Service(SignedIn(), new FakeApi(), accounts, new FakeConsent(new StorageReturn.Code("s1", "c1")))
            .LinkAsync("onedrive", replace: false, default);

        Assert.Equal(new LinkOutcome.OtherAccount("Bob"), outcome);
    }

    [Fact]
    public async Task A_finish_409_without_a_name_is_other_account_with_the_provider_name()
    {
        var accounts = new FakeApi();
        var start = accounts.Answer;
        accounts.Answer = uri => uri.AbsolutePath.EndsWith("/finish", StringComparison.Ordinal)
            ? (HttpStatusCode.Conflict, """{"reason":"other-account","linkedAccount":null}""")
            : start(uri);

        var outcome = await Service(SignedIn(), new FakeApi(), accounts, new FakeConsent(new StorageReturn.Code("s1", "c1")))
            .LinkAsync("onedrive", replace: false, default);

        Assert.Equal(new LinkOutcome.OtherAccount("OneDrive"), outcome);
    }

    /// <summary>The account signed in to has no drive, such as a Microsoft work account without OneDrive.
    /// Nothing was linked, and the person is told to choose another account.</summary>
    [Fact]
    public async Task A_finish_409_no_drive_is_no_drive()
    {
        var accounts = new FakeApi();
        var start = accounts.Answer;
        accounts.Answer = uri => uri.AbsolutePath.EndsWith("/finish", StringComparison.Ordinal)
            ? (HttpStatusCode.Conflict, """{"reason":"no-drive","linkedAccount":null}""")
            : start(uri);

        var outcome = await Service(SignedIn(), new FakeApi(), accounts, new FakeConsent(new StorageReturn.Code("s1", "c1")))
            .LinkAsync("onedrive", replace: false, default);

        Assert.Equal(new LinkOutcome.NoDrive(), outcome);
    }

    [Fact]
    public async Task A_finish_410_is_expired()
    {
        var accounts = new FakeApi();
        var start = accounts.Answer;
        accounts.Answer = uri => uri.AbsolutePath.EndsWith("/finish", StringComparison.Ordinal)
            ? (HttpStatusCode.Gone, """{"error":"This link has expired. Start again."}""")
            : start(uri);

        var outcome = await Service(SignedIn(), new FakeApi(), accounts, new FakeConsent(new StorageReturn.Code("s1", "c1")))
            .LinkAsync("dropbox", replace: false, default);

        Assert.IsType<LinkOutcome.Expired>(outcome);
    }

    [Fact]
    public async Task A_link_error_from_the_provider_is_refused()
    {
        var accounts = new FakeApi();

        var outcome = await Service(SignedIn(), new FakeApi(), accounts, new FakeConsent(new StorageReturn.Refused()))
            .LinkAsync("dropbox", replace: false, default);

        Assert.IsType<LinkOutcome.Refused>(outcome);
        Assert.Single(accounts.Asked);

        // How the sheet on macOS reads the same answer.
        Assert.IsType<StorageReturn.Refused>(StorageReturn.FromCallback("rpm://storage?linkError=dropbox", "dropbox"));
        Assert.Equal(
            new StorageReturn.Code("s 1", "c&1"),
            StorageReturn.FromCallback("rpm://storage?link=dropbox&linkState=s%201&linkCode=c%261", "dropbox"));
    }

    [Fact]
    public async Task A_timed_out_browser_is_timed_out_and_finishes_nothing()
    {
        var accounts = new FakeApi();

        var outcome = await Service(SignedIn(), new FakeApi(), accounts, new FakeConsent(new StorageReturn.TimedOut()))
            .LinkAsync("onedrive", replace: false, default);

        Assert.IsType<LinkOutcome.TimedOut>(outcome);
        Assert.Single(accounts.Asked);
    }

    [Fact]
    public async Task An_unreachable_list_is_an_error_not_not_linked()
    {
        var cloud = new FakeApi { Answer = _ => (HttpStatusCode.ServiceUnavailable, "") };
        var service = Service(SignedIn(), cloud, new FakeApi(), new FakeConsent(new StorageReturn.Closed()));

        Assert.IsType<LinkedCardState.Failed>(await service.ReadAsync(default));

        cloud.Answer = _ => (HttpStatusCode.OK, """{"sources":[]}""");
        Assert.Equal(new LinkedCardState.Ready([], LinkAccess.Unknown), await service.ReadAsync(default), new ReadyComparer());
    }

    [Theory]
    [InlineData(",\"access\":\"allowed\"", LinkAccess.Allowed)]
    [InlineData(",\"access\":\"refused\"", LinkAccess.Refused)]
    [InlineData(",\"access\":\"unknown\"", LinkAccess.Unknown)]
    [InlineData(",\"access\":\"later\"", LinkAccess.Unknown)]
    [InlineData("", LinkAccess.Unknown)]
    public async Task ReadAsync_carries_the_access_of_the_answer(string field, LinkAccess access)
    {
        var cloud = new FakeApi { Answer = _ => (HttpStatusCode.OK, $$"""{"sources":[]{{field}}}""") };
        var service = Service(SignedIn(), cloud, new FakeApi(), new FakeConsent(new StorageReturn.Closed()));

        Assert.Equal(new LinkedCardState.Ready([], access), await service.ReadAsync(default), new ReadyComparer());
    }

    [Fact]
    public async Task Signed_out_reads_signed_out_without_a_call()
    {
        var cloud = new FakeApi();
        var service = Service(TestSessions.SignedOut(), cloud, new FakeApi(), new FakeConsent(new StorageReturn.Closed()));

        Assert.IsType<LinkedCardState.SignedOut>(await service.ReadAsync(default));
        Assert.Empty(cloud.Asked);
    }

    [Fact]
    public async Task The_loopback_returns_the_state_and_code_and_ignores_other_paths()
    {
        using var loopback = LoopbackCallback.Open();
        var wait = loopback.WaitForStorageAsync("dropbox", "<p>done</p>", CancellationToken.None);

        using var http = new HttpClient();
        var favicon = await http.GetAsync($"http://127.0.0.1:{loopback.Port}/favicon.ico");
        Assert.Equal(HttpStatusCode.NotFound, favicon.StatusCode);
        var signIn = await http.GetAsync($"http://127.0.0.1:{loopback.Port}/auth?sessionId=abc&code=1");
        Assert.Equal(HttpStatusCode.NotFound, signIn.StatusCode);
        var other = await http.GetAsync($"http://127.0.0.1:{loopback.Port}/storage?link=onedrive&linkState=s&linkCode=c");
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.False(wait.IsCompleted);

        var page = await http.GetStringAsync(
            $"http://127.0.0.1:{loopback.Port}/storage?link=dropbox&linkState=s%201&linkCode=c%261");
        Assert.Equal("<p>done</p>", page);
        Assert.Equal(new StorageReturn.Code("s 1", "c&1"), await wait.WaitAsync(TimeSpan.FromSeconds(5)));

        var refused = loopback.WaitForStorageAsync("dropbox", "<p>done</p>", CancellationToken.None);
        await http.GetStringAsync($"http://127.0.0.1:{loopback.Port}/storage?linkError=dropbox");
        Assert.IsType<StorageReturn.Refused>(await refused.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>Two ready states are equal when they hold the same sources and the same access. A record
    /// compares a list by reference.</summary>
    private sealed class ReadyComparer : IEqualityComparer<LinkedCardState>
    {
        public bool Equals(LinkedCardState? x, LinkedCardState? y) =>
            x is LinkedCardState.Ready a && y is LinkedCardState.Ready b && a.Sources.SequenceEqual(b.Sources)
            && a.Access == b.Access;

        public int GetHashCode(LinkedCardState obj) => 0;
    }
}
