namespace RPM.Desktop.Services.Shell;

/// <summary>
/// Ends the process when a normal exit does not finish in time.
///
/// <para><b>Why it exists.</b> After the main window closes, WinUI takes its own parts down on the main
/// thread, and it waits there with no time limit for drawing work that is still running. When the graphics
/// driver does not return, that wait never ends. The process then has no window, but it keeps its memory and
/// the pipe that <see cref="MusicFileService"/> listens on, so a later copy of rpm cannot listen.</para>
///
/// <para><b>Start it after <c>App.EndRun</c>.</b> The process ends without any more clean-up, so everything
/// that must be saved has to be saved before this starts.</para>
/// </summary>
internal static class ExitDeadline
{
    /// <summary>How long a normal exit may take, counted from the end of <c>App.EndRun</c>.</summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    /// <summary>Starts the wait on a thread of its own. The thread is a background thread, so it does not keep
    /// a process alive that exits in time.</summary>
    public static void Start() => Start(Limit, End);

    internal static void Start(TimeSpan limit, Action end) =>
        new Thread(() =>
        {
            Thread.Sleep(limit);
            end();
        })
        { IsBackground = true, Name = "exit-deadline" }.Start();

    /// <summary>Kills the process. <see cref="Environment.Exit"/> is not used: it runs exit handlers and
    /// native clean-up, which can wait for the same thread that is stuck.</summary>
    private static void End()
    {
        try { RPM.Core.Diagnostics.Scope.Said("boot", "the exit did not finish in time, ending the process"); } catch { }
        using var self = System.Diagnostics.Process.GetCurrentProcess();
        self.Kill();
    }
}
