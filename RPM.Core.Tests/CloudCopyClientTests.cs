using System.Net;
using RPM.Core.Cloud;

namespace RPM.Core.Tests;

/// <summary>
/// The copy route on the wire: a track the account lists is listed again under a new id, for a row
/// that has no file to upload. Each refusal is its own answer, because the sync keeps or clears the
/// row's copy mark by it.
/// </summary>
public class CloudCopyClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add((request, request.Content is null ? null : await request.Content.ReadAsStringAsync(ct)));
            return answer(request);
        }
    }

    private static (RpmCloudClient Client, Handler Handler) Client(HttpStatusCode status, string body = "{}")
    {
        var handler = new Handler(_ => new HttpResponseMessage(status) { Content = new StringContent(body) });
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") };
        return (new RpmCloudClient(http, http, _ => Task.FromResult<string?>("token")), handler);
    }

    private static readonly CopyListing Listing =
        new("Enya/And Winter Came/11 - My! My! Time Flies!.m4a", "My! My! Time Flies!", "Enya", "And Winter Came", "Enya", 11);

    [Fact]
    public async Task Copy_sends_the_new_id_and_where_it_is_filed_and_reads_each_answer()
    {
        var (client, handler) = Client(HttpStatusCode.OK, """{"rpmId":"b"}""");

        Assert.Equal(CopyAnswer.Copied, await client.CopyTrackAsync("a", "b", Listing, CancellationToken.None));
        var (request, body) = handler.Seen.Single();
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/cloud/track/a/copy", request.RequestUri!.AbsolutePath);
        Assert.Equal(
            """{"to":"b","relativePath":"Enya/And Winter Came/11 - My! My! Time Flies!.m4a","title":"My! My! Time Flies!","artist":"Enya","album":"And Winter Came","albumArtist":"Enya","trackNumber":11}""",
            body);

        Assert.Equal(CopyAnswer.SourceGone, await Client(HttpStatusCode.NotFound).Client.CopyTrackAsync("a", "b", Listing, CancellationToken.None));
        Assert.Equal(CopyAnswer.Refused, await Client(HttpStatusCode.Conflict, """{"reason":"taken"}""").Client.CopyTrackAsync("a", "b", Listing, CancellationToken.None));
        Assert.Equal(CopyAnswer.Full, await Client(HttpStatusCode.RequestEntityTooLarge, """{"usedBytes":10,"quotaBytes":10}""").Client.CopyTrackAsync("a", "b", Listing, CancellationToken.None));
    }

    [Fact]
    public async Task Copy_throws_on_a_server_error()
    {
        var (client, _) = Client(HttpStatusCode.InternalServerError);

        await Assert.ThrowsAsync<HttpRequestException>(() => client.CopyTrackAsync("a", "b", Listing, CancellationToken.None));
    }
}
