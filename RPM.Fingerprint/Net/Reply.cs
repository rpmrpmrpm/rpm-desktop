namespace RPM.Fingerprint.Net;

/// <summary>
/// An answer from the rpm API that may be only part of one.
///
/// <para>The API answers at once from its own records and marks the answer as partial while it still asks
/// other sources. <see cref="Later"/> is the one re-ask the app makes after the wait the API names. Show
/// <see cref="Value"/> at once. Keep it (in memory, on disk, in the library) only when <see cref="Whole"/>
/// is true: a partial answer kept as whole would hide the rest for as long as it is kept.</para>
/// </summary>
/// <param name="Value">What the API answered.</param>
/// <param name="Whole">True when nothing was still being asked.</param>
/// <param name="Later">The re-ask, when this is a first partial answer. Null for a whole answer and for the
/// answer of the re-ask itself: there is only one re-ask.</param>
public sealed record Reply<T>(T Value, bool Whole, Task<Asked<Reply<T>>>? Later)
{
    /// <summary>The value changed by <paramref name="map"/>, with the same marks and the re-ask mapped too.</summary>
    public Reply<TResult> Then<TResult>(Func<T, TResult> map) =>
        new(map(Value), Whole, Later?.ContinueWith(
            t => t.Result.Then(reply => reply.Then(map)),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default));
}

/// <summary>Shorthand for building a <see cref="Reply{T}"/>.</summary>
public static class Reply
{
    /// <summary>A whole answer: keep it.</summary>
    public static Reply<T> Whole<T>(T value) => new(value, true, null);

    /// <summary>A first partial answer, with the re-ask that brings the rest.</summary>
    public static Reply<T> Part<T>(T value, Task<Asked<Reply<T>>> later) => new(value, false, later);

    /// <summary>A partial answer with no re-ask left: show it, do not keep it.</summary>
    public static Reply<T> LastPart<T>(T value) => new(value, false, null);

    /// <summary>
    /// The last answer there will be: this one when it is whole or has no re-ask, else the re-ask's. For a
    /// caller that keeps what it gets and has nothing to show in between (a background pass). When the
    /// re-ask is not answered, the first answer stands, as a last part: still shown, still not kept.
    /// </summary>
    /// <param name="ct">Stops this caller's wait. The re-ask itself runs on.</param>
    public static async Task<Asked<Reply<T>>> LastAsync<T>(this Asked<Reply<T>> first, CancellationToken ct)
    {
        if (!first.Answers(out var reply, out _) || reply.Later is not { } later)
            return first;

        var second = await later.WaitAsync(ct).ConfigureAwait(false);
        return second.Answers(out _, out _) ? second : Asked.Answer(LastPart(reply.Value));
    }
}
