using System.Net;
using RPM.Core.Net;
using RPM.Fingerprint.Net;

namespace RPM.Core.Tests;

/// <summary>
/// The marks the rpm API puts on an answer that is only part of one, and the one re-ask that follows.
/// </summary>
public class AnswerMarksTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 23, 0, 0, TimeSpan.Zero);

    private static HttpResponseMessage Response(string? partial, string? retryAfter)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        if (partial is not null) response.Headers.TryAddWithoutValidation(AnswerMarks.PartialHeader, partial);
        if (retryAfter is not null) response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return response;
    }

    [Theory]
    [InlineData("1")]
    [InlineData("")]
    [InlineData("true")]
    public void An_answer_with_the_header_is_partial(string value) =>
        Assert.True(AnswerMarks.Of(Response(value, null).Headers, Now).Partial);

    [Fact]
    public void An_answer_without_the_header_is_whole() =>
        Assert.False(AnswerMarks.Of(Response(null, "11").Headers, Now).Partial);

    [Theory]
    [InlineData("11", 11)]
    [InlineData("0", 1)]
    [InlineData("86400", 60)]
    [InlineData("soon", 5)]
    [InlineData(null, 5)]
    public void Retry_after_in_seconds_is_read_and_kept_between_one_and_sixty(string? header, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), AnswerMarks.Of(Response("1", header).Headers, Now).RetryAfter);

    [Fact]
    public void Retry_after_as_a_date_is_the_time_until_that_date() =>
        Assert.Equal(TimeSpan.FromSeconds(20),
                     AnswerMarks.Of(Response("1", Now.AddSeconds(20).ToString("R")).Headers, Now).RetryAfter);

    [Fact]
    public void Retry_after_as_a_date_in_the_past_is_the_shortest_wait() =>
        Assert.Equal(AnswerMarks.MinWait,
                     AnswerMarks.Of(Response("1", Now.AddSeconds(-30).ToString("R")).Headers, Now).RetryAfter);

    [Fact]
    public async Task The_second_ask_waits_then_asks_exactly_once()
    {
        var waited = new List<TimeSpan>();
        var asks = 0;
        var gate = new TaskCompletionSource();

        var later = SecondAsk.After(
            new AnswerMarks(Partial: true, RetryAfter: TimeSpan.FromSeconds(11)),
            _ => { asks++; return Task.FromResult(Asked.Answer(Reply.Whole("whole"))); },
            async wait => { waited.Add(wait); await gate.Task; });

        Assert.Equal(0, asks);
        gate.SetResult();
        var asked = await later;

        Assert.Equal([TimeSpan.FromSeconds(11)], waited);
        Assert.Equal(1, asks);
        Assert.True(asked.Answers(out var reply, out _));
        Assert.True(reply.Whole);
        Assert.Equal("whole", reply.Value);
    }

    [Fact]
    public async Task A_second_ask_that_throws_is_unanswered_not_an_exception()
    {
        var asked = await SecondAsk.After<string>(
            new AnswerMarks(true, TimeSpan.FromSeconds(1)),
            _ => throw new HttpRequestException("offline"),
            _ => Task.CompletedTask);

        Assert.False(asked.Answers(out _, out var why));
        Assert.Contains("offline", why);
    }

    [Fact]
    public void A_whole_reply_has_no_later_and_a_last_part_has_none_either()
    {
        Assert.Null(Reply.Whole(1).Later);
        Assert.True(Reply.Whole(1).Whole);

        var last = Reply.LastPart(2);
        Assert.False(last.Whole);
        Assert.Null(last.Later);

        var part = Reply.Part(3, Task.FromResult(Asked.Answer(Reply.Whole(4))));
        Assert.False(part.Whole);
        Assert.NotNull(part.Later);
    }
}
