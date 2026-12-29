using System.Net;
using RPM.Core.Cloud;

namespace RPM.Core.Tests;

/// <summary>Uploads confirmed several at a time (<see cref="UploadConfirmations"/>).</summary>
public class UploadConfirmationsTests
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(10);
    private static readonly CloudQuota Quota = new(50, 100, FileCount: 1);

    private readonly ManualClock _clock = new();
    private readonly CancellationTokenSource _run = new();
    private readonly List<string[]> _requests = [];

    private static SentUpload Upload(string id) => new(deduplicated: false, new RpmCloudClient.UploadCompleteRequest(
        id, $"sha-{id}", null, null, null, null, Tags: null!, AddedAt: 0, WantsRendition: true));

    private static ConfirmedUploads Everything(IReadOnlyList<SentUpload> uploads) =>
        new([.. uploads.Select(u => new ConfirmedUpload(u.RpmId, 200))], Quota);

    private UploadConfirmations Confirmations(Func<IReadOnlyList<SentUpload>, Task<ConfirmedUploads>> answer) =>
        new((uploads, _) =>
        {
            lock (_requests) _requests.Add([.. uploads.Select(u => u.RpmId)]);
            return answer(uploads);
        }, _clock, _run.Token);

    [Fact]
    public async Task Tracks_that_end_while_a_request_is_under_way_go_together_in_the_next_ones()
    {
        var first = new TaskCompletionSource();
        var confirmations = Confirmations(async uploads =>
        {
            await first.Task;
            return Everything(uploads);
        });

        var answers = Enumerable.Range(0, 60).Select(i => confirmations.ConfirmAsync(Upload($"t{i}"))).ToList();
        first.SetResult();

        Assert.All(await Task.WhenAll(answers).WaitAsync(Soon), quota => Assert.Equal(Quota, quota));
        Assert.Equal([1, RpmCloudClient.MostConfirmed, RpmCloudClient.MostConfirmed, 9], _requests.Select(r => r.Length));
        Assert.Equal(Enumerable.Range(0, 60).Select(i => $"t{i}"), _requests.SelectMany(r => r));

        // And one that comes later starts a request of its own.
        await confirmations.ConfirmAsync(Upload("later")).WaitAsync(Soon);
        Assert.Equal(["later"], _requests[^1]);
    }

    [Fact]
    public async Task One_refused_track_does_not_take_the_others_with_it()
    {
        var hold = new TaskCompletionSource();
        var confirmations = Confirmations(async uploads =>
        {
            await hold.Task;
            return new ConfirmedUploads([.. uploads.Select(u => u.RpmId switch
            {
                "full" => new ConfirmedUpload(u.RpmId, 413),
                "bad" => new ConfirmedUpload(u.RpmId, 400, "The hash is wrong."),
                _ => new ConfirmedUpload(u.RpmId, 200),
            })], Quota);
        });

        _ = confirmations.ConfirmAsync(Upload("first"));
        var good = confirmations.ConfirmAsync(Upload("good"));
        var full = confirmations.ConfirmAsync(Upload("full"));
        var bad = confirmations.ConfirmAsync(Upload("bad"));
        hold.SetResult();

        Assert.Equal(Quota, await good.WaitAsync(Soon));
        var refused = await Assert.ThrowsAsync<CloudQuotaExceededException>(() => full.WaitAsync(Soon));
        Assert.Equal((50, 100), (refused.UsedBytes, refused.QuotaBytes));
        Assert.Equal("The hash is wrong.", (await Assert.ThrowsAsync<CloudRejectedException>(() => bad.WaitAsync(Soon))).Message);
    }

    [Fact]
    public async Task An_answer_about_another_track_confirms_nothing()
    {
        var confirmations = Confirmations(_ => Task.FromResult(new ConfirmedUploads([new("other", 200)], Quota)));
        await Assert.ThrowsAsync<CloudRejectedException>(() => confirmations.ConfirmAsync(Upload("mine")).WaitAsync(Soon));

        var short_ = Confirmations(_ => Task.FromResult(new ConfirmedUploads([], Quota)));
        await Assert.ThrowsAsync<CloudRejectedException>(() => short_.ConfirmAsync(Upload("mine")).WaitAsync(Soon));
    }

    /// <summary>Moves the clock until the task has ended.</summary>
    private async Task Until(Task done)
    {
        for (var waited = 0; !done.IsCompleted && waited < 2000; waited++)
        {
            _clock.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(1);
        }
        Assert.True(done.IsCompleted);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    public async Task A_request_without_an_answer_is_sent_again(HttpStatusCode? status)
    {
        var confirmations = Confirmations(uploads => _requests.Count < 3
            ? throw new HttpRequestException("no answer", null, status)
            : Task.FromResult(Everything(uploads)));

        var answer = confirmations.ConfirmAsync(Upload("t"));
        await Until(answer);
        Assert.Equal(Quota, await answer);
        Assert.Equal(3, _requests.Count);
    }

    [Fact]
    public async Task It_gives_up_after_a_few_tries_and_the_next_track_starts_again()
    {
        var down = true;
        var confirmations = Confirmations(uploads => down
            ? throw new HttpRequestException("no answer")
            : Task.FromResult(Everything(uploads)));

        var lost = confirmations.ConfirmAsync(Upload("lost"));
        await Until(lost);
        await Assert.ThrowsAsync<HttpRequestException>(() => lost);
        Assert.Equal(UploadConfirmations.Tries, _requests.Count);

        down = false;
        Assert.Equal(Quota, await confirmations.ConfirmAsync(Upload("next")).WaitAsync(Soon));
    }

    [Fact]
    public async Task An_answer_that_refuses_the_request_and_a_closed_gate_are_not_asked_again()
    {
        var gone = Confirmations(_ => throw new HttpRequestException("no such route", null, HttpStatusCode.NotFound));
        await Assert.ThrowsAsync<HttpRequestException>(() => gone.ConfirmAsync(Upload("t")).WaitAsync(Soon));

        var offline = Confirmations(_ => throw new CloudOfflineException());
        await Assert.ThrowsAsync<CloudOfflineException>(() => offline.ConfirmAsync(Upload("t")).WaitAsync(Soon));

        Assert.Equal(2, _requests.Count);
    }

    [Fact]
    public async Task A_cancelled_run_cancels_the_tracks_that_wait_and_sends_nothing_more()
    {
        var confirmations = Confirmations(_ => throw new HttpRequestException("no answer"));
        var waiting = confirmations.ConfirmAsync(Upload("t"));
        while (_clock.Waiting == 0) await Task.Delay(1);
        var next = confirmations.ConfirmAsync(Upload("u"));

        await _run.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(Soon));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(Soon));
        Assert.Single(_requests);
    }
}
