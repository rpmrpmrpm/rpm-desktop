using System.Net;
using RPM.Core.Cloud;
using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// The sync step that lists each marked row as a copy of the same audio. The mark is the only record
/// that the row still needs a listing, so it goes only when the store has made one (and the row takes
/// the new id), or when there is nothing left to copy from. Every other answer keeps it for the next
/// pass, and the row keeps the shared id, which plays.
/// </summary>
public class CloudCopyStepTests : IDisposable
{
    private const string FirstShared = "cc71ab14-905e-44f0-80ec-51ae9222f3db";
    private const string SecondShared = "dd82bc25-a16f-4b51-91fd-62bf0333a4ec";

    private readonly string _root;
    private readonly LibraryDatabase _db;

    public CloudCopyStepTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"copystep-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _db = new LibraryDatabase(MirrorLocation.InFolder(_root));
    }

    public void Dispose()
    {
        _db.Dispose();
        try { Directory.Delete(_root, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    private sealed class Handler(Func<HttpRequestMessage, string?, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Path, string? Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Seen.Add((request.RequestUri!.AbsolutePath, body));
            return answer(request, body);
        }
    }

    private static (RpmCloudClient Client, Handler Handler) Client(Func<HttpRequestMessage, string?, HttpResponseMessage> answer)
    {
        var handler = new Handler(answer);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") };
        return (new RpmCloudClient(http, http, _ => Task.FromResult<string?>("token")), handler);
    }

    private static HttpResponseMessage Status(HttpStatusCode status, string body = "{}")
        => new(status) { Content = new StringContent(body) };

    /// <summary>A cloud-only row of this library's own under <paramref name="rpmId"/>, with the tags of
    /// the compilation the shared listing describes.</summary>
    private void Own(string path, string name, string rpmId)
    {
        var slash = path.LastIndexOf('/');
        _db.Upsert(new LibraryTrack
        {
            RelativePath = path,
            Folder = path[..slash],
            FileName = path[(slash + 1)..],
            Extension = ".flac",
            SizeBytes = 1000,
            ModifiedUtcTicks = 1,
            Title = name,
            Artist = "Band",
            AlbumArtist = "Various Artists",
            Album = "Hits",
            TrackNumber = 7,
            RpmId = rpmId,
        });
        var row = _db.FindByRelativePath(path)!;
        _db.SetCloudState(row.Id, CloudState.Uploading);
        Assert.True(_db.MarkSynced(row.Id, name + "-sha", 1000, 1));
        Assert.True(_db.MarkOffloaded(row.Id));
    }

    /// <summary>Two rows that share <paramref name="sharedId"/>: the compilation's, which the listing
    /// describes, and the album's, which is marked for a copy.</summary>
    private static string AlbumPath(string name) => $"Band/Album/01 - {name}.flac";

    private CloudTrack Group(string name, string sharedId)
    {
        Own($"Various Artists/Hits/07 - {name}.flac", name, sharedId);
        Own(AlbumPath(name), name, sharedId);
        return new CloudTrack(
            RpmId: sharedId, Sha256: name + "-sha", RelativePath: $"Various Artists/Hits/07 - {name}.flac",
            OriginalSize: 1000, Title: name, Artist: "Band", Album: "Hits", AddedAt: 1,
            Tags: new CloudTrackTags(TrackNumber: 7, AlbumArtist: "Various Artists"));
    }

    /// <summary>The album rows of First and Second, each marked for a copy.</summary>
    private (CopyDue First, CopyDue Second) TwoMarked()
    {
        _db.MirrorCloudLibrary([Group("First", FirstShared), Group("Second", SecondShared)]);
        var due = _db.QueryDueForCopy();
        Assert.Equal(2, due.Count);
        return (due.Single(d => d.From == FirstShared), due.Single(d => d.From == SecondShared));
    }

    [Fact]
    public async Task Each_marked_row_gets_a_listing_where_it_is_filed_and_then_its_new_id()
    {
        var (first, second) = TwoMarked();
        var (client, handler) = Client((_, body) => Status(HttpStatusCode.OK, """{"rpmId":"x"}"""));

        var results = await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.Equal(
            [
                ($"/cloud/track/{FirstShared}/copy",
                 $$"""{"to":"{{first.To}}","relativePath":"Band/Album/01 - First.flac","title":"First","artist":"Band","album":"Album","albumArtist":"Band","trackNumber":1}"""),
                ($"/cloud/track/{SecondShared}/copy",
                 $$"""{"to":"{{second.To}}","relativePath":"Band/Album/01 - Second.flac","title":"Second","artist":"Band","album":"Album","albumArtist":"Band","trackNumber":1}"""),
            ],
            handler.Seen);
        Assert.All(results, r => Assert.Equal(CopyOutcome.Made, r.Outcome));
        Assert.Empty(_db.QueryDueForCopy());
        var row = _db.FindByRelativePath(AlbumPath("First"))!;
        Assert.Equal((first.To, "Album", 1u), (row.RpmId, row.Album, row.TrackNumber));
    }

    [Fact]
    public async Task A_full_account_keeps_the_mark_and_stops_the_step()
    {
        var (first, _) = TwoMarked();
        var (client, handler) = Client((_, _) => Status(HttpStatusCode.RequestEntityTooLarge, """{"usedBytes":10,"quotaBytes":10}"""));

        var results = await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.Single(handler.Seen);   // the rest would not fit either
        var result = Assert.Single(results);
        Assert.Equal((first, CopyOutcome.Full), (result.Due, result.Outcome));
        Assert.Equal(2, _db.QueryDueForCopy().Count);
        Assert.Equal(FirstShared, _db.FindByRelativePath(AlbumPath("First"))!.RpmId);   // still plays
    }

    [Fact]
    public async Task A_gone_source_clears_the_mark_and_the_row_keeps_its_id()
    {
        TwoMarked();
        var (client, _) = Client((_, _) => Status(HttpStatusCode.NotFound));

        var results = await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.Equal(2, results.Count);
        Assert.All(results, r => Assert.Equal(CopyOutcome.SourceGone, r.Outcome));
        Assert.Empty(_db.QueryDueForCopy());
        Assert.Equal(FirstShared, _db.FindByRelativePath(AlbumPath("First"))!.RpmId);
    }

    [Fact]
    public async Task A_refused_copy_keeps_the_mark()
    {
        TwoMarked();
        var (client, _) = Client((_, _) => Status(HttpStatusCode.Conflict, """{"reason":"no-sidecar"}"""));

        var results = await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.All(results, r => Assert.Equal(CopyOutcome.Refused, r.Outcome));
        Assert.Equal(2, _db.QueryDueForCopy().Count);
    }

    [Fact]
    public async Task A_network_failure_keeps_the_mark_and_the_step_goes_on()
    {
        var (first, second) = TwoMarked();
        var (client, _) = Client((request, _) => request.RequestUri!.AbsolutePath.Contains(FirstShared)
            ? throw new HttpRequestException("connection reset")
            : Status(HttpStatusCode.OK, """{"rpmId":"x"}"""));

        var results = await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        var failed = results.Single(r => r.Due == first);
        Assert.Equal(CopyOutcome.Failed, failed.Outcome);
        Assert.IsType<HttpRequestException>(failed.Error);
        Assert.Equal(CopyOutcome.Made, results.Single(r => r.Due == second).Outcome);
        Assert.Equal(first, Assert.Single(_db.QueryDueForCopy()));
    }

    /// <summary>The answer to a copy that was made was lost. The next step asks again, the store answers
    /// 200 for the copy it holds, and the row takes its id then.</summary>
    [Fact]
    public async Task A_copy_whose_answer_was_lost_is_completed_by_the_next_step()
    {
        var (first, _) = TwoMarked();
        var lost = Client((_, _) => throw new HttpRequestException("the answer did not come back")).Client;
        await CloudCopies.MakeAsync(_db, lost, CancellationToken.None);
        Assert.Equal(FirstShared, _db.FindByRelativePath(AlbumPath("First"))!.RpmId);

        var (client, _) = Client((_, _) => Status(HttpStatusCode.OK, """{"rpmId":"x"}"""));
        await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.Equal(first.To, _db.FindByRelativePath(AlbumPath("First"))!.RpmId);
        Assert.Empty(_db.QueryDueForCopy());
    }

    private List<string> CatalogueRows() =>
        [.. _db.QueryRowsWithOwnListing(limit: 100).Select(r => r.RelativePath).Order(StringComparer.Ordinal)];

    /// <summary>Until its copy is made, a marked row plays from a listing that describes another row. The
    /// catalogue pass reads only the rows a listing describes, so the marked row sends its path and tags to
    /// that listing never, and takes the other row's from it never.</summary>
    [Fact]
    public async Task The_catalogue_pass_reads_a_marked_row_only_once_its_copy_is_made()
    {
        TwoMarked();
        _db.Upsert(new LibraryTrack
        {
            RelativePath = "Band/Other/01 - Held.flac", Folder = "Band/Other", FileName = "01 - Held.flac",
            Extension = ".flac", SizeBytes = 1000, ModifiedUtcTicks = 1, Title = "Held",
            RpmId = "ee93cd36-b2f0-4ac1-a3e1-73c0444b5fb5",
        });
        var held = _db.FindByRelativePath("Band/Other/01 - Held.flac")!;
        _db.SetCloudState(held.Id, CloudState.Uploading);
        Assert.True(_db.MarkSynced(held.Id, "held-sha", 1000, 1));

        Assert.Equal(
            ["Band/Other/01 - Held.flac", "Various Artists/Hits/07 - First.flac", "Various Artists/Hits/07 - Second.flac"],
            CatalogueRows());

        var (client, _) = Client((_, _) => Status(HttpStatusCode.OK, """{"rpmId":"x"}"""));
        await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.Equal(
            [AlbumPath("First"), AlbumPath("Second"), "Band/Other/01 - Held.flac",
             "Various Artists/Hits/07 - First.flac", "Various Artists/Hits/07 - Second.flac"],
            CatalogueRows());
    }

    /// <summary>A rating imported onto a marked row is the listener's word on that row. It is not sent to
    /// the shared listing, which is the other row's, and it goes to the copy once the copy is made.</summary>
    [Fact]
    public async Task A_rating_imported_onto_a_marked_row_is_sent_to_its_copy()
    {
        var (first, _) = TwoMarked();
        Assert.True(_db.SetImportedRating(first.TrackId, 8));

        Assert.DoesNotContain(_db.RatingsToSend(100), r => r.Id == first.TrackId);

        var (client, _) = Client((_, _) => Status(HttpStatusCode.OK, """{"rpmId":"x"}"""));
        await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.Equal([(first.TrackId, first.To, 8)], _db.RatingsToSend(100));
    }

    /// <summary>The shared listing's rating is the other row's. A marked row does not take it.</summary>
    [Fact]
    public void A_marked_row_does_not_take_the_rating_of_the_listing_it_plays_from()
    {
        var (_, second) = TwoMarked();

        Assert.Equal(1, _db.AcceptTrackRatings([(SecondShared, 4)]));

        Assert.Equal(0, _db.FindById(second.TrackId)!.Rating);
        Assert.Equal(4, _db.FindByRelativePath("Various Artists/Hits/07 - Second.flac")!.Rating);
    }

    [Fact]
    public async Task Nothing_marked_sends_nothing()
    {
        var (client, handler) = Client((_, _) => Status(HttpStatusCode.OK));

        Assert.Empty(await CloudCopies.MakeAsync(_db, client, CancellationToken.None));
        Assert.Empty(handler.Seen);
    }
}
