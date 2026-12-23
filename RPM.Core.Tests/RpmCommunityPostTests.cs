using System.Net;
using System.Text;
using RPM.Core.Cloud;
using Xunit;

namespace RPM.Core.Tests;

/// <summary>One post read by its ids: the post a notification names, on anybody's page and however
/// old.</summary>
public sealed class RpmCommunityPostTests
{
    private const string OnePost = """
        { "ownerId": "u-ana", "postId": "p1", "authorName": "ana", "hasAvatar": true,
          "body": "New speakers today.", "createdAt": 1790000300000,
          "ups": 3, "downs": 1, "score": 2, "myVote": 1, "replyCount": 4 }
        """;

    [Fact]
    public async Task One_post_is_read_by_its_ids()
    {
        var handler = new Answering(HttpStatusCode.OK, OnePost);

        var post = await Client(handler).GetPostAsync("u-ana", "p1");

        Assert.Equal("GET", handler.Method);
        Assert.Equal("/profiles/u-ana/posts/p1", handler.Asked);
        Assert.Equal(("p1", "u-ana", 1), (post?.PostId, post?.OwnerId, post?.MyVote));
    }

    /// <summary>A post that is gone (deleted, or hidden by a block) is null, not a failure.</summary>
    [Fact]
    public async Task A_missing_post_is_null()
    {
        Assert.Null(await Client(new Answering(HttpStatusCode.NotFound, null)).GetPostAsync("u-ana", "p1"));
    }

    /// <summary>A failure is thrown, so a caller never reads it as a post that is gone.</summary>
    [Fact]
    public async Task A_failure_throws()
    {
        await Assert.ThrowsAsync<HttpRequestException>(
            () => Client(new Answering(HttpStatusCode.InternalServerError, null)).GetPostAsync("u-ana", "p1"));
    }

    private static RpmCommunityClient Client(HttpMessageHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") },
            _ => Task.FromResult<string?>("t"));

    /// <summary>Answers every request with <paramref name="status"/> and <paramref name="json"/> (no body
    /// when it is null), and notes what was asked.</summary>
    private sealed class Answering(HttpStatusCode status, string? json) : HttpMessageHandler
    {
        public string? Asked { get; private set; }

        public string? Method { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.RequestUri?.PathAndQuery;
            Method = request.Method.Method;
            var answer = new HttpResponseMessage(status);
            if (json is not null)
                answer.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return Task.FromResult(answer);
        }
    }
}
