using System.Net;
using System.Net.Http;
using RPM.Core.Net;
using RPM.Desktop.Services.Art;
using RPM.Desktop.Services.Catalog;
using RPM.Fingerprint.Catalog;
using RPM.Fingerprint.Net;

namespace RPM.Desktop.Tests;

/// <summary>
/// The rpm API answers at once and marks an answer that is only part of one (X-RPM-Partial, Retry-After).
/// The app shows it, does not keep it, and asks once more after the wait.
/// </summary>
public class FirstAnswerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rpm-first-answer-tests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    /// <summary>Answers each request with the next of <paramref name="answers"/>, the last one again when
    /// they run out, and counts the requests.</summary>
    private sealed class Script(params Func<HttpResponseMessage>[] answers) : HttpMessageHandler
    {
        public int Asked;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var i = Interlocked.Increment(ref Asked) - 1;
            return Task.FromResult(answers[Math.Min(i, answers.Length - 1)]());
        }
    }

    private static Func<HttpResponseMessage> Answer(string body, string? retryAfter = null, bool partial = false,
                                                    HttpStatusCode status = HttpStatusCode.OK)
        => () =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
            };
            if (partial) response.Headers.Add(AnswerMarks.PartialHeader, "1");
            if (retryAfter is not null) response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
            return response;
        };

    /// <summary>A wait that records how long it was asked to wait and returns at once, or when released.</summary>
    private sealed class Waits
    {
        public List<TimeSpan> Asked { get; } = [];
        public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Held { get; init; }

        public Task Wait(TimeSpan wait)
        {
            lock (Asked) Asked.Add(wait);
            return Held ? Gate.Task : Task.CompletedTask;
        }
    }

    private HttpClient Client(Script script) => new(script) { BaseAddress = new Uri("https://api.example.com/") };

    private RpmMetadataApi Metadata(Script script, Waits waits)
        => new(TestSessions.Auth(_dir), Client(script), waits.Wait);

    private ArtworkService Artwork(Script script, Waits waits)
        => new(TestSessions.Auth(_dir), Client(script), waits.Wait);

    private const string Papers = """{"artist":{"name":"Talk Talk"}}""";
    private const string Song = """{"cover":"https://img.example/1.jpg"}""";

    [Fact]
    public async Task Papers_partial_answer_is_a_part_and_asks_once_more()
    {
        var script = new Script(Answer(Papers, "11", partial: true), Answer(Papers));
        var waits = new Waits();

        Assert.True((await Metadata(script, waits).GetPapersAsync("Talk Talk", null, 0)).Answers(out var first, out _));
        Assert.False(first.Whole);
        Assert.NotNull(first.Later);

        Assert.True((await first.Later!).Answers(out var second, out _));
        Assert.True(second.Whole);
        Assert.Null(second.Later);
        Assert.Equal(2, script.Asked);
        Assert.Equal([TimeSpan.FromSeconds(11)], waits.Asked);
    }

    [Fact]
    public async Task Papers_whole_answer_has_no_later()
    {
        var script = new Script(Answer(Papers));

        Assert.True((await Metadata(script, new Waits()).GetPapersAsync("Talk Talk", null, 0)).Answers(out var reply, out _));
        Assert.True(reply.Whole);
        Assert.Null(reply.Later);
        Assert.Equal(1, script.Asked);
    }

    [Fact]
    public async Task Second_answer_still_partial_is_a_last_part()
    {
        var script = new Script(Answer(Papers, "5", partial: true));

        Assert.True((await Metadata(script, new Waits()).GetPapersAsync("Talk Talk", null, 0)).Answers(out var first, out _));
        Assert.True((await first.Later!).Answers(out var second, out _));

        Assert.False(second.Whole);
        Assert.Null(second.Later);
        Assert.Equal(2, script.Asked);
    }

    [Fact]
    public async Task Song_503_with_retry_after_asks_once_more()
    {
        var script = new Script(Answer("", "3", status: HttpStatusCode.ServiceUnavailable), Answer(Song));
        var waits = new Waits();

        Assert.True((await Metadata(script, waits).GetSongCoverAsync("Beyoncé", "Halo", 600)).Answers(out var reply, out _));
        Assert.True(reply.Whole);
        Assert.Equal("https://img.example/1.jpg", reply.Value.Cover);
        Assert.Equal(2, script.Asked);
        Assert.Equal([TimeSpan.FromSeconds(3)], waits.Asked);
    }

    [Fact]
    public async Task Song_503_twice_is_unanswered_after_one_reask()
    {
        var script = new Script(Answer("", "3", status: HttpStatusCode.ServiceUnavailable));

        Assert.False((await Metadata(script, new Waits()).GetSongCoverAsync("Beyoncé", "Halo", 600)).Answers(out _, out _));
        Assert.Equal(2, script.Asked);
    }

    [Fact]
    public async Task Song_503_without_retry_after_is_not_asked_again()
    {
        var script = new Script(Answer("", status: HttpStatusCode.ServiceUnavailable));

        Assert.False((await Metadata(script, new Waits()).GetSongCoverAsync("Beyoncé", "Halo", 600)).Answers(out _, out _));
        Assert.Equal(1, script.Asked);
    }

    [Fact]
    public async Task Reask_is_not_cancelled_by_the_callers_token()
    {
        var script = new Script(Answer(Papers, "11", partial: true), Answer(Papers));
        var waits = new Waits { Held = true };
        using var leave = new CancellationTokenSource();

        Assert.True((await Metadata(script, waits).GetPapersAsync("Talk Talk", null, 0, leave.Token)).Answers(out var first, out _));
        leave.Cancel();
        waits.Gate.SetResult();

        Assert.True((await first.Later!.WaitAsync(TimeSpan.FromSeconds(5))).Answers(out var second, out _));
        Assert.True(second.Whole);
        Assert.Equal(2, script.Asked);
    }

    private const string Art = """{"cover":null,"backgrounds":["https://img.example/a.jpg"]}""";
    private const string WholeArt = """{"cover":null,"backgrounds":["https://img.example/a.jpg","https://img.example/b.jpg"]}""";

    [Fact]
    public async Task Artwork_partial_answer_is_held_with_its_reask_and_replaced_by_the_whole_one()
    {
        var script = new Script(Answer(Art, "11", partial: true), Answer(WholeArt));
        var waits = new Waits { Held = true };
        var service = Artwork(script, waits);

        Assert.True((await service.GetAsync("Talk Talk", "Spirit of Eden")).Answers(out var first, out _));
        Assert.False(first.Whole);

        // Asked again while the re-ask waits: the same reply, and no second request.
        Assert.True((await service.GetAsync("Talk Talk", "Spirit of Eden")).Answers(out var again, out _));
        Assert.Same(first.Later, again.Later);
        Assert.Equal(1, script.Asked);

        waits.Gate.SetResult();
        Assert.True((await first.Later!.WaitAsync(TimeSpan.FromSeconds(5))).Answers(out var second, out _));
        Assert.True(second.Whole);

        // The whole answer stands for the run; no third request.
        await Task.Yield();
        Assert.True((await service.GetAsync("Talk Talk", "Spirit of Eden")).Answers(out var now, out _));
        Assert.True(now.Whole);
        Assert.Equal(2, now.Value.Backgrounds.Count);
        Assert.Equal(2, script.Asked);
        Assert.Equal([TimeSpan.FromSeconds(11)], waits.Asked);
    }

    /// <summary>A screen that shows an artist's pictures is told when the whole answer is kept, and only
    /// then: a re-ask that is still partial tells nobody.</summary>
    [Fact]
    public async Task Artwork_whole_reask_is_announced_for_its_artist()
    {
        var told = new List<(string Artist, string? Album)>();
        var whole = new ArtworkService(TestSessions.Auth(_dir), Client(new Script(Answer(Art, "11", partial: true), Answer(WholeArt))), new Waits().Wait);
        whole.WholeArrived += (artist, album) => { lock (told) told.Add((artist, album)); };

        Assert.True((await whole.GetAsync("Talk Talk", "Spirit of Eden")).Answers(out var first, out _));
        await first.Later!;
        for (var i = 0; i < 50 && told.Count == 0; i++)
            await Task.Delay(10);
        Assert.Equal([("Talk Talk", (string?)"Spirit of Eden")], told);

        var still = new ArtworkService(TestSessions.Auth(_dir), Client(new Script(Answer(Art, "11", partial: true))), new Waits().Wait);
        still.WholeArrived += (artist, album) => { lock (told) told.Add((artist, album)); };
        Assert.True((await still.GetAsync("Talk Talk", "Spirit of Eden")).Answers(out var part, out _));
        await part.Later!;
        await Task.Delay(50);
        Assert.Single(told);
    }

    /// <summary>The provisional photographs (ArtistPortraits) ask this when a choice from a part is finished,
    /// so a whole answer kept during the choice is not missed.</summary>
    [Fact]
    public async Task Artwork_keeps_whole_only_once_the_whole_reask_is_in_place()
    {
        var waits = new Waits { Held = true };
        var service = Artwork(new Script(Answer(Art, "11", partial: true), Answer(WholeArt)), waits);
        Assert.False(service.KeepsWhole("Talk Talk", "Spirit of Eden"));

        Assert.True((await service.GetAsync("Talk Talk", "Spirit of Eden")).Answers(out var first, out _));
        Assert.False(service.KeepsWhole("Talk Talk", "Spirit of Eden"));

        waits.Gate.SetResult();
        await first.Later!;
        for (var i = 0; i < 50 && !service.KeepsWhole("Talk Talk", "Spirit of Eden"); i++)
            await Task.Delay(10);
        Assert.True(service.KeepsWhole("TALK TALK", "spirit of eden"));
        Assert.False(service.KeepsWhole("Talk Talk", "Laughing Stock"));
    }

    /// <summary>The now playing header takes the whole list of photographs after a partial one without
    /// dressing the record again: the sleeve goes up once, and the whole list's first picture is loaded.</summary>
    [Fact]
    public async Task Header_takes_the_whole_photographs_without_dressing_the_record_again()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "track.flac");
        await File.WriteAllBytesAsync(file, [0]);

        var waits = new Waits { Held = true };
        const string part = """{"cover":null,"backgrounds":["https://img.example/b.jpg"]}""";
        var artwork = Artwork(new Script(Answer(part, "11", partial: true), Answer(WholeArt)), waits);
        var stage = new RecordingArtStage();
        var manager = new RPM.Desktop.Presentation.NowPlaying.ArtworkManager(
            stage, artwork, library: null, preselector: null, headerArtistPhoto: () => true);
        manager.SetPlaying(new RPM.Desktop.Presentation.NowPlaying.TrackRef("Song", "Talk Talk", "Spirit of Eden", file));

        await Until(() => stage.Backdrops.Count >= 1);
        waits.Gate.SetResult();
        await Until(() => stage.Backdrops.Count >= 2);

        Assert.Equal(["https://img.example/b.jpg", "https://img.example/a.jpg"], stage.Backdrops);
        Assert.Single(stage.Calls, call => call == "ShowCover");

        static async Task Until(Func<bool> done)
        {
            for (var waited = 0; !done() && waited < 5000; waited += 20)
                await Task.Delay(20);
        }
    }

    /// <summary>The player hands the header a track by its path only, and the header reads the tags itself. The
    /// whole photographs still reach the header: the track it shows is the one it was handed, not the copy
    /// with the tags filled in.</summary>
    [Fact]
    public async Task Header_takes_the_whole_photographs_for_a_track_handed_in_by_path_only()
    {
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "track.mp3");
        var frame = new byte[417];
        frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90;
        await File.WriteAllBytesAsync(file, frame);
        RPM.Core.Metadata.TagReader.WriteAll(file, new RPM.Core.Models.TrackInfo
        {
            FilePath = file, Extension = ".mp3", Title = "Song", Artist = "Talk Talk", Album = "Spirit of Eden",
        });

        var waits = new Waits { Held = true };
        const string part = """{"cover":null,"backgrounds":["https://img.example/b.jpg"]}""";
        var artwork = Artwork(new Script(Answer(part, "11", partial: true), Answer(WholeArt)), waits);
        var stage = new RecordingArtStage();
        var manager = new RPM.Desktop.Presentation.NowPlaying.ArtworkManager(
            stage, artwork, library: null, preselector: null, headerArtistPhoto: () => true);
        manager.SetPlaying(new RPM.Desktop.Presentation.NowPlaying.TrackRef(null, null, null, file));

        await Until(() => stage.Backdrops.Count >= 1);
        waits.Gate.SetResult();
        await Until(() => stage.Backdrops.Count >= 2);

        Assert.Equal(["https://img.example/b.jpg", "https://img.example/a.jpg"], stage.Backdrops);

        static async Task Until(Func<bool> done)
        {
            for (var waited = 0; !done() && waited < 5000; waited += 20)
                await Task.Delay(20);
        }
    }

    [Fact]
    public async Task Artwork_reask_still_partial_is_dropped_and_the_next_look_asks_again()
    {
        var script = new Script(Answer(Art, "11", partial: true));
        var service = Artwork(script, new Waits());

        Assert.True((await service.GetAsync("Talk Talk", "Spirit of Eden")).Answers(out var first, out _));
        await first.Later!;
        await Task.Yield();

        Assert.True((await service.GetAsync("Talk Talk", "Spirit of Eden")).Answers(out var next, out _));
        Assert.False(next.Whole);
        Assert.NotSame(first.Later, next.Later);
        Assert.Equal(4, script.Asked);   // the next look asked again, and its own re-ask (no wait here) with it
    }
}
