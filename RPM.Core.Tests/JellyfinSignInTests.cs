using System.Net;
using System.Text;
using RPM.Core.Migration;

namespace RPM.Core.Tests;

/// <summary>The bodies the Jellyfin sign-in sends, and the session read from the answer.</summary>
public class JellyfinSignInTests
{
    private const string Session =
        """{"AccessToken":"token-1","ServerId":"server-1","User":{"Id":"user-1","ServerId":"server-1"}}""";

    /// <summary>Keeps each request body and answers every request with the same JSON.</summary>
    private sealed class Server(string answer) : HttpMessageHandler
    {
        public List<(string Path, string Body)> Asked { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Asked.Add((request.RequestUri!.AbsolutePath, body));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer, Encoding.UTF8, "application/json"),
            };
        }
    }

    [Fact]
    public async Task A_password_sign_in_sends_the_names_as_the_api_writes_them()
    {
        var server = new Server(Session);
        var session = await JellyfinSignIn.WithPasswordAsync(
            new HttpClient(server), new Uri("https://jelly.test/"), "ann", "pw-1", CancellationToken.None);

        var (path, body) = Assert.Single(server.Asked);
        Assert.Equal("/Users/AuthenticateByName", path);
        Assert.Equal("""{"Username":"ann","Pw":"pw-1"}""", body);
        Assert.Equal(("server-1", "user-1", "token-1"), (session.ServerId, session.UserId, session.Token));
    }

    [Fact]
    public async Task A_quick_connect_sign_in_sends_the_secret()
    {
        var server = new Server("""{"Authenticated":true,"AccessToken":"token-1","ServerId":"server-1","User":{"Id":"user-1"}}""");
        var session = await JellyfinSignIn.FinishQuickConnectAsync(
            new HttpClient(server), new Uri("https://jelly.test/"), "secret-1", CancellationToken.None);

        Assert.NotNull(session);
        Assert.Equal(2, server.Asked.Count);
        Assert.Equal("/Users/AuthenticateWithQuickConnect", server.Asked[1].Path);
        Assert.Equal("""{"Secret":"secret-1"}""", server.Asked[1].Body);
    }
}
