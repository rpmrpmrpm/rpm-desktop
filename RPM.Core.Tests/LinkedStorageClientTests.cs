using System.Net;
using System.Text;
using RPM.Core.Cloud;
using RPM.Core.Cloud.Linked;

namespace RPM.Core.Tests;

/// <summary>
/// Linked storage as the desktop reads it from the cloud API: rows whose files are in the person's
/// Dropbox or OneDrive, the stream link's life, the answers that say why a linked track cannot play,
/// and the routes the settings use.
/// </summary>
public class LinkedStorageClientTests
{
    private const string RpmId = "7d2a1fab-2c3d-4e4f-9051-627384950611";
    private const string Friend = "friend-sub";

    /// <summary>Answers each request from <see cref="Answer"/> and records what was sent.</summary>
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

    private static FakeApi Listing(string files, string? owner = null) => new()
    {
        Answer = _ => (HttpStatusCode.OK,
            $$"""{"files":[{{files}}],"cursor":null,"owner":{{(owner is null ? "null" : $"\"{owner}\"")}}}"""),
    };

    [Fact]
    public async Task A_linked_row_reads_its_source_provider_and_state_and_an_empty_sha()
    {
        var api = Listing($$"""
            {"rpmId":"{{RpmId}}","sha256":null,"relativePath":"Music/x.flac","originalSize":30000000,
             "title":"Halo","artist":"DM","album":"Violator","addedAt":2,
             "source":"linked","provider":"dropbox","state":"needs-signin"}
            """);

        var track = Assert.Single(await Client(api).ListAsync(CloudShelf.Own));

        Assert.True(track.IsLinked);
        Assert.Equal(("linked", "dropbox", "needs-signin"), (track.Source, track.Provider, track.State));
        Assert.Equal("", track.Sha256);
    }

    [Fact]
    public async Task An_old_row_reads_as_blob_and_available()
    {
        var api = Listing($$"""
            {"rpmId":"{{RpmId}}","sha256":"abc","relativePath":"a/b.flac","originalSize":1,
             "title":"T","artist":"A","album":"B","addedAt":2}
            """);

        var track = Assert.Single(await Client(api).ListAsync(CloudShelf.Own));

        Assert.False(track.IsLinked);
        Assert.Equal(("blob", null, "available"), (track.Source, track.Provider, track.State));
        Assert.Equal("abc", track.Sha256);
    }

    [Fact]
    public async Task The_listing_asks_for_linked_rows()
    {
        var api = Listing("");

        await Client(api).ListAsync(CloudShelf.Own);

        Assert.Contains("linked=1", Assert.Single(api.Asked).PathAndQuery);
    }

    [Fact]
    public async Task A_borrowed_listing_asks_for_linked_rows()
    {
        var api = Listing("", owner: Friend);

        await Client(api).ListAsync(CloudShelf.Of(Friend));

        var asked = Assert.Single(api.Asked).PathAndQuery;
        Assert.Contains($"owner={Friend}", asked);
        Assert.Contains("linked=1", asked);
    }

    [Fact]
    public async Task A_stream_answer_carries_its_life()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.OK, """{"url":"https://od.test/x","kilobits":0,"expiresInSeconds":3000}""") };

        var link = await Client(api).GetStreamAsync(CloudShelf.Own, RpmId);

        Assert.Equal(new CloudStreamLink("https://od.test/x", 0, 3000), link);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "missing")]
    [InlineData(HttpStatusCode.NotFound, "unlinked")]
    [InlineData(HttpStatusCode.Conflict, "needs-signin")]
    public async Task A_refused_stream_throws_the_reason(HttpStatusCode status, string reason)
    {
        var api = new FakeApi { Answer = _ => (status, $$"""{"reason":"{{reason}}","message":"x"}""") };

        var refused = await Assert.ThrowsAsync<CloudStreamRefusedException>(
            () => Client(api).GetStreamAsync(CloudShelf.Own, RpmId));

        Assert.Equal(reason, refused.Reason);
    }

    [Fact]
    public async Task A_404_without_a_reason_is_not_a_refusal()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.NotFound, "") };

        await Assert.ThrowsAsync<HttpRequestException>(() => Client(api).GetStreamAsync(CloudShelf.Own, RpmId));
    }

    [Fact]
    public async Task Folder_queries_escape_the_id_and_the_path()
    {
        var api = new FakeApi
        {
            Answer = uri => uri.AbsolutePath switch
            {
                var path when path.EndsWith("/count", StringComparison.Ordinal) => (HttpStatusCode.OK, """{"tracks":4}"""),
                var path when path.EndsWith("/tally", StringComparison.Ordinal) => (HttpStatusCode.OK, """{"tracks":13,"bytes":512,"complete":false}"""),
                _ => (HttpStatusCode.OK, """
                    {"folders":[{"id":"id:1","path":"/Mü sic/#1","name":"#1"}],
                     "files":[{"id":"f","name":"01 - Intro.mp3","size":99,"format":"MP3","number":1,"title":"Intro"},
                              {"id":"g","name":"x.flac","size":5,"format":"FLAC","number":null,"title":"x"}],
                     "cover":"data:image/jpeg;base64,AQID"}
                    """),
            },
        };
        var client = Client(api);

        var contents = await client.LinkedContentsAsync("dropbox", "id:a b#c&d?", default);
        await client.LinkedContentsAsync("dropbox", null, default);
        var tally = await client.LinkedTallyAsync("onedrive", new LinkedFolder("id:1", "/Mü sic/#1"), default);
        var count = await client.LinkedFolderCountAsync("onedrive", "/Mü sic/#1", default);

        Assert.Equal(new DriveFolder("id:1", "/Mü sic/#1", "#1"), Assert.Single(contents.Folders));
        Assert.Equal(
            [new DriveAudioFile("f", "01 - Intro.mp3", 99, "MP3", 1, "Intro"), new DriveAudioFile("g", "x.flac", 5, "FLAC", null, "x")],
            contents.Files);
        Assert.Equal("data:image/jpeg;base64,AQID", contents.Cover);
        Assert.Equal(new FolderTally(13, 512, Complete: false), tally);
        Assert.Equal(4, count);
        Assert.Equal("/cloud/linked/dropbox/folders/contents?parent=id%3Aa%20b%23c%26d%3F", api.Asked[0].PathAndQuery);
        Assert.Equal("/cloud/linked/dropbox/folders/contents", api.Asked[1].PathAndQuery);
        Assert.Equal("/cloud/linked/onedrive/folders/tally?id=id%3A1&path=%2FM%C3%BC%20sic%2F%231", api.Asked[2].PathAndQuery);
        Assert.Equal("/cloud/linked/onedrive/folders/count?path=%2FM%C3%BC%20sic%2F%231", api.Asked[3].PathAndQuery);
    }

    [Fact]
    public async Task A_folder_answer_without_its_lists_or_numbers_is_an_error_and_a_cover_is_only_a_picture_in_the_answer()
    {
        var answer = """{"folders":[]}""";
        var api = new FakeApi { Answer = _ => (HttpStatusCode.OK, answer) };
        var client = Client(api);

        await Assert.ThrowsAsync<InvalidDataException>(() => client.LinkedContentsAsync("dropbox", null, default));
        answer = """{"tracks":3,"complete":true}""";
        await Assert.ThrowsAsync<InvalidDataException>(() => client.LinkedTallyAsync("dropbox", new LinkedFolder("id:1", "/A"), default));
        answer = """{"folders":[],"files":[],"cover":"https://elsewhere.example/c.jpg"}""";
        Assert.Null((await client.LinkedContentsAsync("dropbox", null, default)).Cover);
    }

    [Fact]
    public async Task The_list_of_linked_accounts_reads_every_field()
    {
        var api = new FakeApi
        {
            Answer = _ => (HttpStatusCode.OK, """
                {"sources":[{"provider":"onedrive","state":"linked","accountName":"Me","canWrite":true,
                  "folders":[{"id":"F1","path":"/Music"}],"trackCount":1204,"missingCount":2,"scanning":true,
                  "lastScanAt":1765400000,"lastScanResult":"folder-gone"}]}
                """),
        };

        var sources = await Client(api).ListLinkedAsync(default);

        var entry = Assert.Single(sources.Sources);
        Assert.Equal(("onedrive", "linked", "Me", true), (entry.Provider, entry.State, entry.AccountName, entry.CanWrite));
        Assert.Equal((1204, 2, true, 1765400000L, "folder-gone"),
            (entry.TrackCount, entry.MissingCount, entry.Scanning, entry.LastScanAt, entry.LastScanResult));
        Assert.Equal(new LinkedFolder("F1", "/Music"), Assert.Single(entry.Folders));
    }

    [Fact]
    public async Task Saving_folders_puts_the_whole_list()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.Accepted, "") };

        await Client(api).SetLinkedFoldersAsync("dropbox", [new LinkedFolder("id:1", "/Music")], [new LinkedFolder("id:2", "/Music/Talk")], default);

        var (method, path, body) = Assert.Single(api.Asked);
        Assert.Equal((HttpMethod.Put, "/cloud/linked/dropbox/folders"), (method, path));
        Assert.Equal("""{"folders":[{"id":"id:1","path":"/Music"}],"excluded":[{"id":"id:2","path":"/Music/Talk"}]}""", body);
    }

    [Fact]
    public async Task Unlink_sends_DELETE_to_the_provider()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.Accepted, "") };

        await Client(api).UnlinkStorageAsync("onedrive", default);

        Assert.Equal((HttpMethod.Delete, "/cloud/linked/onedrive"), (api.Asked[0].Method, api.Asked[0].PathAndQuery));
    }

    [Fact]
    public async Task Edits_send_only_the_given_fields()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.OK, """{"updatedAt":1765400001}""") };

        var stamp = await Client(api).PutLinkedEditsAsync(
            RpmId, new LinkedTrackEdits(Title: "Halo", Year: 1990), default);

        Assert.Equal(1765400001, stamp);
        var (method, path, body) = Assert.Single(api.Asked);
        Assert.Equal((HttpMethod.Put, $"/cloud/linked/edits/{RpmId}"), (method, path));
        Assert.Equal("""{"title":"Halo","year":1990}""", body);
    }

    [Fact]
    public async Task A_favourite_is_sent_as_a_track_mark()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.OK, """{"updatedAt":1765400002}""") };

        var stamp = await Client(api).PutTrackMarkAsync(RpmId, true, 1765400000, default);

        Assert.Equal(1765400002, stamp);
        var (method, path, body) = Assert.Single(api.Asked);
        Assert.Equal((HttpMethod.Put, $"/cloud/track-mark/{RpmId}"), (method, path));
        Assert.Equal("""{"favorite":true,"favoritedAt":1765400000}""", body);
    }

    [Fact]
    public async Task Refresh_asks_the_cloud_to_scan_the_account()
    {
        var api = new FakeApi { Answer = _ => (HttpStatusCode.Accepted, "") };

        await Client(api).ScanLinkedAsync("onedrive", CancellationToken.None);

        Assert.Equal((HttpMethod.Post, "/cloud/linked/onedrive/scan", (string?)null), Assert.Single(api.Asked));
    }
}

/// <summary>What the player says when the cloud refuses a link to a linked track.</summary>
public class LinkedPlaybackTests
{
    [Theory]
    [InlineData("needs-signin", "Linked_PlayNeedsSignin")]
    [InlineData("missing", "Linked_PlayMissing")]
    [InlineData("unlinked", "Linked_PlayMissing")]
    public void Each_refusal_stops_play_with_its_message(string reason, string key)
    {
        Assert.True(LinkedPlayback.StopsPlay(reason));
        Assert.Equal(key, LinkedPlayback.MessageKey(reason));
    }

    [Theory]
    [InlineData("needs-signin")]
    [InlineData("missing")]
    [InlineData("unlinked")]
    public void A_refused_track_stops_the_queue_only_when_the_listener_asked_for_it(string reason)
    {
        // A track the queue moved on to is passed over, so one file deleted from Dropbox does not stop an album.
        Assert.True(LinkedPlayback.StopsQueue(reason, TrackStart.Asked));
        Assert.False(LinkedPlayback.StopsQueue(reason, TrackStart.MovedOn));
    }

    [Fact]
    public void A_failure_that_is_not_a_refusal_never_stops_the_queue_here()
    {
        Assert.False(LinkedPlayback.StopsQueue(null, TrackStart.Asked));
        Assert.False(LinkedPlayback.StopsQueue("something-new", TrackStart.Asked));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("something-new")]
    public void Anything_else_is_not_a_reason_to_stop(string? reason)
    {
        Assert.False(LinkedPlayback.StopsPlay(reason));
        Assert.Null(LinkedPlayback.MessageKey(reason));
    }

    [Theory]
    [InlineData("dropbox", "Dropbox")]
    [InlineData("onedrive", "OneDrive")]
    [InlineData("googledrive", "Google Drive")]
    public void Provider_names_are_the_names_people_know(string provider, string name)
    {
        Assert.Equal(name, LinkedProviders.Name(provider));
    }
}
