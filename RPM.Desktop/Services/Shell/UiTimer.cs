using Microsoft.UI.Dispatching;
using Windows.Foundation;

namespace RPM.Desktop.Services.Shell;

/// <summary>
/// A timer on a dispatcher thread. It is the only way the app makes one: RPM019 refuses
/// <c>DispatcherQueue.CreateTimer</c> anywhere else. It has the members of <c>DispatcherQueueTimer</c>
/// and passes each call through to it.
///
/// <para><b>Why it exists.</b> On the WinUI head an exception that leaves a <see cref="Tick"/> handler ends
/// the process at once. Windows reports 0xc000027b in <c>CoreMessagingXP.dll</c>, inside
/// <c>DispatcherQueueTimer::TimerCallback</c>, with the handler's error code as the stowed exception.
/// <c>Application.UnhandledException</c> does not run, so the app writes no crash file, and the crash report
/// holds only the error code: no stack and no method. This type writes the exception to the crash file and
/// then rethrows it. The process still ends as it would without this type, but the report names the
/// handler. It is recorded as a crash.</para>
///
/// <para>On the Skia heads Uno's dispatcher writes an exception from a handler to its log and carries on.
/// The app keeps running, so the exception is recorded as an exception, not as a crash, and then rethrown
/// to Uno as before.</para>
///
/// <para><b>No tick after the main window closes.</b> Once <see cref="AppRun.Ended"/> is true, a tick
/// stops the timer and does not raise <see cref="Tick"/>. The dispatcher keeps running while the process
/// ends, and on the WinUI head a handler that reads a control then fails, because the controls are gone.
/// Work that must be done before the process ends goes in <c>App.EndRun</c>.</para>
///
/// <para><b>Hold it.</b> As with <c>DispatcherQueueTimer</c>, a started timer that nothing refers to is
/// collected on the WinUI head and stops ticking. Keep it in a field, or use <see cref="Ticker"/>, which
/// holds its timers until they are done.</para>
/// </summary>
internal sealed class UiTimer
{
    private readonly DispatcherQueueTimer _timer;

    private UiTimer(DispatcherQueueTimer timer)
    {
        _timer = timer;
        _timer.Tick += (_, args) => Raise(args);
    }

    /// <summary>A stopped timer on the thread of <paramref name="queue"/>.</summary>
    public static UiTimer On(DispatcherQueue queue)
    {
        ArgumentNullException.ThrowIfNull(queue);
        return new UiTimer(queue.CreateTimer());
    }

    /// <summary>Raised on the dispatcher's thread each time the timer is due. The sender is this timer.</summary>
    public event TypedEventHandler<UiTimer, object>? Tick;

    public TimeSpan Interval
    {
        get => _timer.Interval;
        set => _timer.Interval = value;
    }

    public bool IsRepeating
    {
        get => _timer.IsRepeating;
        set => _timer.IsRepeating = value;
    }

    public bool IsRunning => _timer.IsRunning;

    public void Start() => _timer.Start();

    public void Stop() => _timer.Stop();

    private void Raise(object args)
    {
        // A tick after the main window has closed is dropped and the timer is stopped. On the WinUI head the
        // controls a handler reads are gone by then, and the read would end the process. See AppRun.
        if (AppRun.Current.Ended)
        {
            _timer.Stop();
            return;
        }

        if (Tick is not { } tick)
            return;

        try
        {
            tick(this, args);
        }
        catch (Exception error)
        {
#if RPM_WINUI
            // The process ends when this rethrows. Written down first, because nothing else will be.
            try { App.Crashes.Record(error, "timer", RPM.Core.Crashes.FailureKind.Crash); } catch { }
#else
            // Uno's dispatcher logs the rethrown exception and the app keeps running.
            try { App.Crashes.Record(error, "timer", RPM.Core.Crashes.FailureKind.Exception); } catch { }
#endif
            try { RPM.Core.Diagnostics.Scope.Said("crash", $"timer handler threw {error.GetType().Name}: {error.Message}"); } catch { }
            throw;
        }
    }
}
