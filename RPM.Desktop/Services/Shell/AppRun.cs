namespace RPM.Desktop.Services.Shell;

/// <summary>
/// Whether this run of the app has begun to end: the main window was closed, or, on the Mac, the app was
/// quit with Cmd+Q or the Dock menu. Once it is true it stays true.
///
/// <para><b>Why timers read it.</b> The process does not end when the main window closes. <c>App.EndRun</c>
/// does its work and then asks the app to exit, and the dispatcher keeps running until it does. A dispatcher
/// timer that is due in that time still ticks. On the WinUI head the controls are gone by then: reading one
/// fails with E_UNEXPECTED, or 0x800710DD ("the WinUI Desktop Window object has already been closed"), and an
/// exception that leaves a Tick handler ends the process. <see cref="UiTimer"/> reads <see cref="Ended"/> and
/// raises no Tick once the run has ended. The work that must be done on the way out is done in
/// <c>App.EndRun</c>, not on a timer.</para>
/// </summary>
internal sealed class AppRun
{
    /// <summary>The run of this process.</summary>
    public static AppRun Current { get; } = new();

    private int _ended;

    /// <summary>True once <see cref="End"/> has been called.</summary>
    public bool Ended => Volatile.Read(ref _ended) == 1;

    /// <summary>Marks the run as ended. Returns true for the first call only, so the caller that gets true
    /// is the one that does the work of ending.</summary>
    public bool End() => Interlocked.Exchange(ref _ended, 1) == 0;
}
