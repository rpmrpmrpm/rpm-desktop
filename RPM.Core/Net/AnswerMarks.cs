using System.Net.Http.Headers;
using RPM.Fingerprint.Net;

namespace RPM.Core.Net;

/// <summary>
/// What the rpm API says about an answer: whether it is only part of one, and how long to wait before
/// asking again. A partial answer carries <c>X-RPM-Partial</c> and <c>Retry-After</c>; a whole answer
/// carries neither. The API also lists the pending parts in the body (<c>pending</c>). It sets that list
/// exactly when it sets the header, so the header alone is read.
/// </summary>
public readonly record struct AnswerMarks(bool Partial, TimeSpan RetryAfter)
{
    public const string PartialHeader = "X-RPM-Partial";

    /// <summary>The wait when the API names none, or names one that cannot be read.</summary>
    public static readonly TimeSpan DefaultWait = TimeSpan.FromSeconds(5);

    /// <summary>The shortest wait: a zero or a date in the past must not make a loop of requests.</summary>
    public static readonly TimeSpan MinWait = TimeSpan.FromSeconds(1);

    /// <summary>The longest wait. Play counts say 31 seconds; nothing the API asks takes longer.</summary>
    public static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(60);

    public static readonly AnswerMarks WholeAnswer = new(false, DefaultWait);

    public static AnswerMarks Of(HttpResponseMessage response) => Of(response.Headers, DateTimeOffset.UtcNow);

    public static AnswerMarks Of(HttpResponseHeaders headers, DateTimeOffset now) =>
        new(headers.Contains(PartialHeader), WaitOf(headers, now));

    /// <summary>The Retry-After header as a wait: seconds, or a date. Kept between
    /// <see cref="MinWait"/> and <see cref="MaxWait"/>.</summary>
    public static TimeSpan WaitOf(HttpResponseHeaders headers, DateTimeOffset now)
    {
        TimeSpan? named = null;
        if (headers.TryGetValues("Retry-After", out var values) && values.FirstOrDefault() is { } raw)
        {
            if (RetryConditionHeaderValue.TryParse(raw, out var parsed))
                named = parsed.Delta ?? (parsed.Date is { } date ? date - now : null);
        }

        var wait = named ?? DefaultWait;
        return wait < MinWait ? MinWait : wait > MaxWait ? MaxWait : wait;
    }
}

/// <summary>
/// The one re-ask after a partial answer.
///
/// <para>It is not tied to the screen that caused it: the caller's cancellation is not passed in, so a
/// screen that closes during the wait does not stop it, and the whole answer it brings is kept for the next
/// screen. A caller that stops caring stops awaiting it. A failure comes back as an unanswered result, never
/// as an exception, because nobody may be awaiting it.</para>
/// </summary>
public static class SecondAsk
{
    /// <summary>The real wait.</summary>
    public static readonly Func<TimeSpan, Task> Delay = wait => Task.Delay(wait);

    /// <param name="ask">Sends the request once more, past every cache and hold of the app. It must not
    /// start another re-ask: its answer is the last one.</param>
    /// <param name="wait">How the wait is made. <see cref="Delay"/>, or a test's own.</param>
    public static async Task<Asked<Reply<T>>> After<T>(
        AnswerMarks marks, Func<CancellationToken, Task<Asked<Reply<T>>>> ask, Func<TimeSpan, Task> wait)
    {
        try
        {
            await wait(marks.RetryAfter).ConfigureAwait(false);
            return await ask(CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return Asked.Failed<Reply<T>>($"second ask: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
