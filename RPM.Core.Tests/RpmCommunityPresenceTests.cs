using System.Net;
using System.Text;
using RPM.Core.Cloud;
using Xunit;

namespace RPM.Core.Tests;

/// <summary>The online dot and the profile glow: what the profile carries, what a server older than them
/// means, and the addresses the switches and the heartbeat ask.</summary>
public sealed class RpmCommunityPresenceTests
{
    private const string Bare =
        """{ "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0 }""";

    [Fact]
    public async Task A_profile_from_a_server_older_than_the_dot_shows_no_dot_and_keeps_the_glow()
    {
        var person = await Client(new Answering(Bare)).GetPersonAsync("u");

        Assert.NotNull(person);
        Assert.Null(person.Online);
        Assert.False(person.SharesPresence);
        Assert.True(person.Glow);
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("false", false)]
    [InlineData("null", null)]
    public async Task Online_is_read_as_the_server_says_it(string online, bool? expected)
    {
        var json = $$"""{ "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0, "online": {{online}} }""";

        var person = await Client(new Answering(json)).GetPersonAsync("u");

        Assert.Equal(expected, person?.Online);
    }

    [Fact]
    public async Task The_own_profile_carries_the_presence_switch_and_the_glow()
    {
        var handler = new Answering(
            """{ "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0, "supporter": true, "sharesPresence": true, "glow": false }""");

        var own = await Client(handler, "t").GetOwnPersonAsync();

        Assert.Equal("/profile", handler.Asked);
        Assert.True(own?.SharesPresence);
        Assert.False(own?.Glow);
        Assert.True(own?.Supporter);
    }

    [Fact]
    public async Task The_presence_switch_is_put_and_answers_with_the_own_profile()
    {
        var handler = new Answering(
            """{ "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0, "sharesPresence": true }""");

        var own = await Client(handler, "t").SetSharesPresenceAsync(true);

        Assert.Equal("PUT", handler.Method);
        Assert.Equal("/profile/presence-sharing", handler.Asked);
        Assert.Contains("\"sharesPresence\":true", handler.Sent, StringComparison.Ordinal);
        Assert.True(own?.SharesPresence);
    }

    [Fact]
    public async Task The_glow_switch_is_put_and_answers_with_the_own_profile()
    {
        var handler = new Answering(
            """{ "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0, "glow": false }""");

        var own = await Client(handler, "t").SetGlowAsync(false);

        Assert.Equal("PUT", handler.Method);
        Assert.Equal("/profile/glow", handler.Asked);
        Assert.Contains("\"glow\":false", handler.Sent, StringComparison.Ordinal);
        Assert.False(own?.Glow);
    }

    [Fact]
    public async Task The_heartbeat_is_a_put_with_no_body_and_leaving_is_a_delete()
    {
        var handler = new Answering(null, HttpStatusCode.NoContent);
        var client = Client(handler, "t");

        await client.BeatPresenceAsync();
        Assert.Equal("PUT", handler.Method);
        Assert.Equal("/profile/presence", handler.Asked);
        Assert.Null(handler.Sent);

        await client.ClearPresenceAsync();
        Assert.Equal("DELETE", handler.Method);
        Assert.Equal("/profile/presence", handler.Asked);
    }

    [Fact]
    public async Task A_server_without_the_heartbeat_is_not_a_failure()
    {
        // Not deployed yet: a 404 is no answer, and the heartbeat says nothing.
        await Client(new Answering(null, HttpStatusCode.NotFound), "t").BeatPresenceAsync();
    }

    private static RpmCommunityClient Client(HttpMessageHandler handler, string? token = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") },
            _ => Task.FromResult(token));

    private sealed class Answering(string? json, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        public string? Asked { get; private set; }

        public string? Method { get; private set; }

        public string? Sent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.RequestUri?.PathAndQuery;
            Method = request.Method.Method;
            Sent = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            var answer = new HttpResponseMessage(status);
            if (json is not null)
                answer.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return answer;
        }
    }
}
