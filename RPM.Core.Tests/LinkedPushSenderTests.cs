using System.Net;
using System.Text;
using RPM.Core.Cloud;
using RPM.Core.Cloud.Linked;
using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// How the changes to linked tracks are sent: each to its own route, the row marked in step with the
/// stamp the store hands back, and a row the store no longer links left for the next pass.
/// </summary>
public class LinkedPushSenderTests : IDisposable
{
    private const string RpmId = "7d2a1fab-2c3d-4e4f-9051-627384950611";
    private const string Path = "Music/Band/Record/01 One.flac";

    private readonly string _root;
    private readonly LibraryDatabase _db;

    public LinkedPushSenderTests()
    {
        _root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"linked-push-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _db = new LibraryDatabase(MirrorLocation.InFolder(_root));
        _db.MirrorCloudLibrary([new CloudTrack(
            RpmId: RpmId, Sha256: "", RelativePath: Path, OriginalSize: 100,
            Title: "One", Artist: "Band", Album: "Record", AddedAt: 1,
            Tags: new CloudTrackTags(DurationSeconds: 200, TrackNumber: 1, AlbumArtist: "Band"),
            UpdatedAt: 50, Source: "linked", Provider: "dropbox")]);
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private sealed class FakeApi : HttpMessageHandler
    {
        public List<(HttpMethod Method, string PathAndQuery, string? Body)> Asked { get; } = [];

        public Func<Uri, (HttpStatusCode Status, string Body)> Answer { get; set; } =
            _ => (HttpStatusCode.OK, "{}");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Asked.Add((request.Method, request.RequestUri!.PathAndQuery, body));
            var (status, json) = Answer(request.RequestUri!);
            return new HttpResponseMessage(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }

    private static RpmCloudClient Client(FakeApi api)
    {
        var http = new HttpClient(api) { BaseAddress = new Uri("https://api.test/") };
        return new(http, http, _ => Task.FromResult<string?>("token"));
    }

    private LibraryTrack Row() => _db.QueryUnderFolder("Music/Band/Record").Single();

    [Fact]
    public async Task A_sent_edit_marks_the_row_in_step_with_the_store_stamp()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.OK, """{"updatedAt":1765400009}""") };
        var row = Row();

        var outcome = await LinkedPushSender.SendAsync(
            Client(api), _db, [row], [new LinkedPush(RpmId, new LinkedTrackEdits(Title: "Two"), null, 0)],
            readAt: 4242, default);

        Assert.Equal(1, outcome.Sent);
        var (method, path, body) = Assert.Single(api.Asked);
        Assert.Equal((HttpMethod.Put, $"/cloud/linked/edits/{RpmId}", """{"title":"Two"}"""), (method, path, body));
        Assert.Equal((1765400009L, 4242L), (Row().CloudUpdatedAt, Row().CloudSyncedUtcTicks));
    }

    [Fact]
    public async Task A_favourite_and_an_edit_go_to_their_own_routes()
    {
        var api = new FakeApi
        {
            Answer = uri => uri.AbsolutePath.Contains("track-mark", StringComparison.Ordinal)
                ? (HttpStatusCode.OK, """{"updatedAt":1765400020}""")
                : (HttpStatusCode.OK, """{"updatedAt":1765400010}"""),
        };

        await LinkedPushSender.SendAsync(
            Client(api), _db, [Row()], [new LinkedPush(RpmId, new LinkedTrackEdits(Year: 1990), true, 777)],
            readAt: 4242, default);

        Assert.Equal(
            [$"/cloud/linked/edits/{RpmId}", $"/cloud/track-mark/{RpmId}"],
            api.Asked.Select(a => a.PathAndQuery));
        Assert.Equal("""{"favorite":true,"favoritedAt":777}""", api.Asked[1].Body);
        Assert.Equal(1765400020L, Row().CloudUpdatedAt);
    }

    [Fact]
    public async Task A_row_the_store_no_longer_links_is_left_for_the_next_pass()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.NotFound, """{"reason":"not-linked"}""") };

        var outcome = await LinkedPushSender.SendAsync(
            Client(api), _db, [Row()], [new LinkedPush(RpmId, new LinkedTrackEdits(Title: "Two"), null, 0)],
            readAt: 4242, default);

        Assert.Equal((0, 1), (outcome.Sent, outcome.Gone));
        Assert.Empty(outcome.Failed);
        Assert.Equal((50L, 0L), (Row().CloudUpdatedAt, Row().CloudSyncedUtcTicks));
    }

    [Fact]
    public async Task A_failure_is_reported_and_the_row_is_left()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.InternalServerError, "") };

        var outcome = await LinkedPushSender.SendAsync(
            Client(api), _db, [Row()], [new LinkedPush(RpmId, null, false, 0)],
            readAt: 4242, default);

        Assert.Equal(RpmId, Assert.Single(outcome.Failed).RpmId);
        Assert.Equal((50L, 0L), (Row().CloudUpdatedAt, Row().CloudSyncedUtcTicks));
    }

    [Fact]
    public void A_settled_row_is_marked_in_step_with_its_own_stamp()
    {
        Assert.True(_db.SetTrackVerdict(Path, SmartPlaylistKind.FavoriteTracks, TrackVerdict.Liked, atUtcTicks: 99));

        LinkedPushSender.Settle(_db, [Row()], [RpmId, "not-a-row"], readAt: 4242);

        Assert.Equal((50L, 4242L), (Row().CloudUpdatedAt, Row().CloudSyncedUtcTicks));
    }

    [Fact]
    public void An_edit_made_after_the_read_is_still_an_edit_after_the_settle()
    {
        // The decision was made from rows read at 40. The edit at 99 came after, so it is not settled away.
        Assert.True(_db.SetTrackVerdict(Path, SmartPlaylistKind.FavoriteTracks, TrackVerdict.Liked, atUtcTicks: 99));

        LinkedPushSender.Settle(_db, [Row()], [RpmId], readAt: 40);

        Assert.True(Row().MetadataEditedUtcTicks > Row().CloudSyncedUtcTicks);
    }
}
