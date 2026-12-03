namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// The cross-fades of one place on screen, one at a time. A place copies its picture to a leaving layer and
/// fades the copy out over the new picture. The copy holds one picture, so a second change that started
/// during the fade would copy the half-mixed result as if it were whole, and the screen would jump in one
/// frame. Here a change asked for during a fade waits until the fade lands, and only the newest one waits.
///
/// <para>Use: <c>if (fades.Start(change)) Begin(change);</c>, and in the fade's completion
/// <c>if (fades.Landed(out var next)) Begin(next);</c>. <see cref="Clear"/> when the place shows something
/// else. Called on the UI thread only.</para>
/// </summary>
/// <typeparam name="T">What one change carries: the new picture, and anything put on screen with it.</typeparam>
internal sealed class CrossFades<T>
{
    private bool _running;
    private bool _waiting;
    private T? _next;

    /// <summary>Asks for a change. True: no fade runs, so it starts now and runs until <see cref="Landed"/>.
    /// False: it waits for the running fade, in place of any change that was waiting.</summary>
    public bool Start(T change)
    {
        if (_running)
        {
            _next = change;
            _waiting = true;
            return false;
        }

        _running = true;
        return true;
    }

    /// <summary>The running fade has landed. True: a change was waiting; it is running now and is given in
    /// <paramref name="next"/>. False: nothing runs any more.</summary>
    public bool Landed(out T next)
    {
        if (_waiting)
        {
            next = _next!;
            _next = default;
            _waiting = false;
            return true;
        }

        next = default!;
        _running = false;
        return false;
    }

    /// <summary>Drops the waiting change, and forgets the running fade.</summary>
    public void Clear()
    {
        _running = false;
        _waiting = false;
        _next = default;
    }
}
