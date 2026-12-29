using System.Net;
using System.Text;
using RPM.Core.Cloud;

namespace RPM.Core.Tests;

/// <summary>
/// Which client a cloud request goes out on. The API's client keeps idle connections for minutes; the
/// storage service closes them after seconds. So a request to a presigned storage address must go out on
/// the storage client, and an API call on the API's.
/// </summary>
public class CloudStorageClientTests
{
    private sealed class Recording(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<string> Seen { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Seen.Add($"{request.Method} {request.RequestUri!.Host}{request.RequestUri.AbsolutePath}");
            return Task.FromResult(answer(request));
        }
    }

    [Fact]
    public async Task An_upload_asks_the_api_for_the_address_and_sends_the_bytes_on_the_storage_client()
    {
        var api = new Recording(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"url":"https://bucket.storage.test/playlist-art/p1"}""", Encoding.UTF8, "application/json"),
        });
        var storage = new Recording(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var client = new RpmCloudClient(
            new HttpClient(api) { BaseAddress = new Uri("https://api.test/") },
            new HttpClient(storage),
            _ => Task.FromResult<string?>("token"));

        // A PNG header, so the type sniffs as a picture.
        await client.PutPlaylistArtAsync("p1", [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3]);

        Assert.Equal(["POST api.test/cloud/playlist-art/p1"], api.Seen);
        Assert.Equal(["PUT bucket.storage.test/playlist-art/p1"], storage.Seen);
    }

    // ── an upload: the bytes first, then the confirmation ──

    /// <summary>The API and the store of one upload. <paramref name="init"/> is what the API answers to
    /// <c>cloud/upload/init</c>.</summary>
    private static (RpmCloudClient Client, Recording Api, Recording Storage, List<string> Bodies) Upload(
        string init, string confirmed, HttpStatusCode stored = HttpStatusCode.OK)
    {
        var bodies = new List<string>();
        var api = new Recording(request =>
        {
            bodies.Add(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            var answer = request.RequestUri!.AbsolutePath switch
            {
                "/cloud/upload/init" => init,
                "/cloud/upload/prove" => """{"status":"proven"}""",
                _ => confirmed,
            };
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer, Encoding.UTF8, "application/json"),
            };
        });
        var storage = new Recording(request =>
        {
            // The body is only read when something reads it, as the connection does.
            request.Content!.CopyToAsync(Stream.Null).GetAwaiter().GetResult();
            return new HttpResponseMessage(stored) { Content = new StringContent("") };
        });
        return (new RpmCloudClient(
            new HttpClient(api) { BaseAddress = new Uri("https://api.test/") },
            new HttpClient(storage),
            _ => Task.FromResult<string?>("token")), api, storage, bodies);
    }

    private static async Task<(CanonicalFile File, TagSidecar Sidecar)> Track(int bytes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"rpm-upload-{Guid.NewGuid():N}.mp3");
        await File.WriteAllBytesAsync(path, new byte[bytes]);
        return (new CanonicalFile(path, "sha-1", bytes), new TagSidecar
        {
            RelativePath = "Band/Record/01 One.mp3", Extension = ".mp3", Title = "One", Artist = "Band", Album = "Record",
        });
    }

    private const string Confirmed =
        """{"items":[{"rpmId":"gid-1","status":200,"reason":null,"message":null}],"quota":{"usedBytes":7,"quotaBytes":100,"fileCount":1}}""";

    [Fact]
    public async Task A_new_track_is_sent_and_then_confirmed_with_a_request_for_the_small_copy()
    {
        var (client, api, storage, bodies) = Upload(
            """{"status":"upload","sidecarUrl":"https://bucket.storage.test/sidecar","blobUrl":"https://bucket.storage.test/blob","checksumSha256":"c2hh"}""",
            Confirmed);
        var (file, sidecar) = await Track(300_000);
        try
        {
            long counted = 0;
            var sent = await client.SendUploadAsync(
                "gid-1", file, sidecar, 400_000, addedAtUnix: 12, bytes => counted += bytes, CancellationToken.None);

            Assert.False(sent.Deduplicated);
            Assert.Equal(300_000, counted);
            Assert.Equal(["PUT bucket.storage.test/sidecar", "PUT bucket.storage.test/blob"], storage.Seen);
            Assert.Equal(["POST api.test/cloud/upload/init"], api.Seen);

            var answer = await client.ConfirmUploadsAsync([sent], CancellationToken.None);

            Assert.Equal("POST api.test/cloud/upload/complete/batch", api.Seen[^1]);
            Assert.Equal((200, 7L), (answer.Items[0].Status, answer.Quota.UsedBytes));
            using var body = System.Text.Json.JsonDocument.Parse(bodies[^1]);
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal("gid-1", item.GetProperty("rpmId").GetString());
            Assert.Equal("sha-1", item.GetProperty("sha256").GetString());
            Assert.Equal("Record", item.GetProperty("album").GetString());
            Assert.Equal(12, item.GetProperty("addedAt").GetInt64());
            Assert.True(item.GetProperty("wantsRendition").GetBoolean());
        }
        finally
        {
            File.Delete(file.Path);
        }
    }

    [Fact]
    public async Task Audio_the_store_has_already_is_proven_and_counts_with_its_size()
    {
        var (client, api, storage, _) = Upload(
            """{"status":"challenge","sidecarUrl":"https://bucket.storage.test/sidecar","challengeId":"c1","nonce":"AAAA","ranges":[{"offset":0,"length":10}]}""",
            Confirmed);
        var (file, sidecar) = await Track(5000);
        try
        {
            long counted = 0;
            var sent = await client.SendUploadAsync(
                "gid-1", file, sidecar, 6000, addedAtUnix: 0, bytes => counted += bytes, CancellationToken.None);

            Assert.True(sent.Deduplicated);
            Assert.Equal(5000, counted);
            Assert.Equal(["PUT bucket.storage.test/sidecar"], storage.Seen);
            Assert.Equal("POST api.test/cloud/upload/prove", api.Seen[^1]);
        }
        finally
        {
            File.Delete(file.Path);
        }
    }

    /// <summary>A store that is too busy did not judge the bytes. The status stays on the exception, because
    /// the number of uploads at once goes down for that answer only.</summary>
    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.Forbidden, false)]
    public async Task A_busy_store_is_not_a_refusal_of_the_track(HttpStatusCode status, bool busy)
    {
        var (client, _, _, _) = Upload(
            """{"status":"upload","sidecarUrl":"https://bucket.storage.test/sidecar","blobUrl":"https://bucket.storage.test/blob"}""",
            Confirmed, status);
        var (file, sidecar) = await Track(10);
        try
        {
            var failure = await Assert.ThrowsAnyAsync<Exception>(() => client.SendUploadAsync(
                "gid-1", file, sidecar, 10, addedAtUnix: 0, _ => { }, CancellationToken.None));

            Assert.Equal(busy, RPM.Core.Net.TransientHttp.GotNoAnswer(failure));
            Assert.Equal(!busy, failure is CloudRejectedException);
        }
        finally
        {
            File.Delete(file.Path);
        }
    }
}
