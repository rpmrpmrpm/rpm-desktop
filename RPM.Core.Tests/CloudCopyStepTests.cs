using System.Net;
using RPM.Core.Cloud;
using RPM.Core.Library;

namespace RPM.Core.Tests;

/// <summary>
/// The sync step that lists each marked row as a copy of the same audio. The mark is the only record
/// that the row still needs a listing, so it is cleared only when the store has made one, or when there
/// is nothing left to copy from. Every other answer keeps it for the next pass.
/// </summary>
public class CloudCopyStepTests : IDisposable
{
    private const string FirstId = "6f896f6a-944c-40bd-9018-6532513fcc99";
    private const string SecondId = "7a1b2c3d-4e5f-4a6b-8c7d-9e0f1a2b3c4d";
    private const string FirstFrom = "cc71ab14-905e-44f0-80ec-51ae9222f3db";
    private const string SecondFrom = "dd82bc25-a16f-4b51-91fd-62bf0333a4ec";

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

    /// <summary>A cloud-only row of this library's own under <paramref name="rpmId"/>, which the catalogue
    /// does not list, with its audio listed only on another record under <paramref name="from"/>.</summary>
    private static (LibraryTrack Row, CloudTrack Listing) Pair(LibraryDatabase db, string name, string rpmId, string from)
    {
        var path = $"Band/Album/01 - {name}.flac";
        db.Upsert(new LibraryTrack
        {
            RelativePath = path,
            Folder = "Band/Album",
            FileName = $"01 - {name}.flac",
            Extension = ".flac",
            SizeBytes = 1000,
            ModifiedUtcTicks = 1,
            Title = name,
            Artist = "Band",
            AlbumArtist = "Band",
            Album = "Album",
            TrackNumber = 1,
            RpmId = rpmId,
        });
        var row = db.FindByRelativePath(path)!;
        db.SetCloudState(row.Id, CloudState.Uploading);
        Assert.True(db.MarkSynced(row.Id, name + "-sha", 1000, 1));
        Assert.True(db.MarkOffloaded(row.Id));

        var listing = new CloudTrack(
            RpmId: from, Sha256: name + "-sha", RelativePath: $"Various Artists/Hits/07 - {name}.flac",
            OriginalSize: 1000, Title: name, Artist: "Band", Album: "Hits", AddedAt: 1,
            Tags: new CloudTrackTags(TrackNumber: 7, AlbumArtist: "Various Artists"));
        return (db.FindByRelativePath(path)!, listing);
    }

    /// <summary>Two marked rows: First from FirstFrom, Second from SecondFrom.</summary>
    private (LibraryTrack First, LibraryTrack Second) TwoMarked()
    {
        var (first, firstListing) = Pair(_db, "First", FirstId, FirstFrom);
        var (second, secondListing) = Pair(_db, "Second", SecondId, SecondFrom);
        _db.MirrorCloudLibrary([firstListing, secondListing]);
        Assert.Equal(2, _db.QueryDueForCopy().Count);
        return (first, second);
    }

    [Fact]
    public async Task Each_marked_row_gets_a_listing_and_loses_its_mark()
    {
        var (first, second) = TwoMarked();
        var (client, handler) = Client((_, body) => Status(HttpStatusCode.OK, body!.Replace("\"to\"", "\"rpmId\"")));

        var results = await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.Equal(
            [($"/cloud/track/{FirstFrom}/copy", $$"""{"to":"{{FirstId}}"}"""), ($"/cloud/track/{SecondFrom}/copy", $$"""{"to":"{{SecondId}}"}""")],
            handler.Seen);
        Assert.Equal([first.Id, second.Id], results.Where(r => r.Outcome == CopyOutcome.Made).Select(r => r.TrackId));
        Assert.Empty(_db.QueryDueForCopy());
    }

    [Fact]
    public async Task A_full_account_keeps_the_mark_and_stops_the_step()
    {
        var (first, _) = TwoMarked();
        var (client, handler) = Client((_, _) => Status(HttpStatusCode.RequestEntityTooLarge, """{"usedBytes":10,"quotaBytes":10}"""));

        var results = await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.Single(handler.Seen);   // the rest would not fit either
        var result = Assert.Single(results);
        Assert.Equal((first.Id, CopyOutcome.Full), (result.TrackId, result.Outcome));
        Assert.Equal(2, _db.QueryDueForCopy().Count);
    }

    [Fact]
    public async Task A_gone_source_clears_the_mark_and_is_reported()
    {
        TwoMarked();
        var (client, _) = Client((_, _) => Status(HttpStatusCode.NotFound));

        var results = await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        Assert.All(results, r => Assert.Equal(CopyOutcome.SourceGone, r.Outcome));
        Assert.Equal(2, results.Count);
        Assert.Empty(_db.QueryDueForCopy());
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
        var (client, _) = Client((request, body) => request.RequestUri!.AbsolutePath.Contains(FirstFrom)
            ? throw new HttpRequestException("connection reset")
            : Status(HttpStatusCode.OK, """{"rpmId":"x"}"""));

        var results = await CloudCopies.MakeAsync(_db, client, CancellationToken.None);

        var failed = results.Single(r => r.TrackId == first.Id);
        Assert.Equal(CopyOutcome.Failed, failed.Outcome);
        Assert.IsType<HttpRequestException>(failed.Error);
        Assert.Equal(CopyOutcome.Made, results.Single(r => r.TrackId == second.Id).Outcome);
        Assert.Equal((first.Id, FirstId, FirstFrom), Assert.Single(_db.QueryDueForCopy()));
    }

    [Fact]
    public async Task Nothing_marked_sends_nothing()
    {
        var (client, handler) = Client((_, _) => Status(HttpStatusCode.OK));

        Assert.Empty(await CloudCopies.MakeAsync(_db, client, CancellationToken.None));
        Assert.Empty(handler.Seen);
    }
}
