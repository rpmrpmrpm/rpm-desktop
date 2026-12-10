using System.Net;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using RPM.Core.Cloud;
using RPM.Desktop.Services.Account;
using RPM.Desktop.Services.Cloud;

namespace RPM.Desktop.Tests;

/// <summary>
/// How long a signed stream link is kept, and what is remembered when the cloud refuses one. A link to a
/// file in the person's Dropbox or OneDrive lives for as long as the provider says (about 50 minutes for
/// OneDrive), not for the six hours rpm's own storage signs for.
/// </summary>
public sealed class CloudStreamServiceTests : IDisposable
{
    private const string RpmId = "7d2a1fab-2c3d-4e4f-9051-627384950611";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rpm-stream-tests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); } catch { }
    }

    /// <summary>A clock the test moves by hand.</summary>
    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.FromUnixTimeSeconds(1_765_400_000);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Answers each stream request from <see cref="Answer"/> and counts them.</summary>
    private sealed class FakeApi : HttpMessageHandler
    {
        public int Asked { get; private set; }

        public Func<(HttpStatusCode Status, string Body)> Answer { get; set; } =
            () => (HttpStatusCode.OK, """{"url":"https://dl.test/a","kilobits":0,"expiresInSeconds":0}""");

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked++;
            var (status, json) = Answer();
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            });
        }
    }

    private CloudStreamService Service(FakeApi api, TimeProvider clock)
    {
        Directory.CreateDirectory(_dir);
        var auth = TestSessions.Auth(_dir);
        auth.SeedSession(new AuthService.Session(
            UserId: "u1", Email: "someone@example.com", DisplayName: "Someone",
            AccessToken: "token", RefreshToken: "refresh", ExpiresUtc: DateTime.UtcNow.AddHours(1)));

        var http = new HttpClient(api) { BaseAddress = new Uri("https://api.test/") };
        var cloud = new RpmCloudClient(http, http, _ => Task.FromResult<string?>("token"));
        return new CloudStreamService(cloud, auth, clock, NullLogger<CloudStreamService>.Instance);
    }

    private static (HttpStatusCode, string) Link(string url, int seconds) =>
        (HttpStatusCode.OK, $$"""{"url":"{{url}}","kilobits":0,"expiresInSeconds":{{seconds}}}""");

    [Fact]
    public async Task A_link_is_kept_only_for_its_life()
    {
        var api = new FakeApi { Answer = () => Link("https://od.test/first", 3000) };
        var clock = new Clock();
        var streams = Service(api, clock);

        Assert.Equal("https://od.test/first", await streams.UrlAsync(RpmId));

        clock.Now += TimeSpan.FromSeconds(2999);
        Assert.Equal("https://od.test/first", await streams.UrlAsync(RpmId));
        Assert.Equal(1, api.Asked);

        api.Answer = () => Link("https://od.test/second", 3000);
        clock.Now += TimeSpan.FromSeconds(2);

        Assert.Equal("https://od.test/second", await streams.UrlAsync(RpmId));
        Assert.Equal(2, api.Asked);
    }

    [Theory]
    [InlineData(0)]          // an older server, which states no life: rpm's own storage, six hours
    [InlineData(21_600)]     // six hours stated
    public async Task A_long_life_is_capped_at_four_hours(int seconds)
    {
        var api = new FakeApi { Answer = () => Link("https://blob.test/a", seconds) };
        var clock = new Clock();
        var streams = Service(api, clock);

        await streams.UrlAsync(RpmId);
        clock.Now += TimeSpan.FromHours(4) - TimeSpan.FromSeconds(1);
        await streams.UrlAsync(RpmId);
        Assert.Equal(1, api.Asked);

        clock.Now += TimeSpan.FromSeconds(2);
        await streams.UrlAsync(RpmId);
        Assert.Equal(2, api.Asked);
    }

    [Fact]
    public async Task A_refusal_is_remembered_and_cleared_by_a_link()
    {
        var api = new FakeApi { Answer = () => (HttpStatusCode.Conflict, """{"reason":"needs-signin"}""") };
        var streams = Service(api, new Clock());

        Assert.Null(await streams.UrlAsync(RpmId));
        Assert.Equal(CloudStreamRefusedException.NeedsSignin, streams.RefusalFor(RpmId));

        api.Answer = () => Link("https://dl.test/back", 3000);

        Assert.Equal("https://dl.test/back", await streams.UrlAsync(RpmId));
        Assert.Null(streams.RefusalFor(RpmId));
    }

    [Fact]
    public async Task A_dropped_link_is_asked_for_again()
    {
        var api = new FakeApi { Answer = () => Link("https://dl.test/a", 3000) };
        var streams = Service(api, new Clock());

        await streams.UrlAsync(RpmId);
        streams.Drop(RpmId);
        await streams.UrlAsync(RpmId);

        Assert.Equal(2, api.Asked);
    }
}
