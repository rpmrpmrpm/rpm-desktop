using Microsoft.Data.Sqlite;
using RPM.Core.Crashes;
using RPM.Desktop.Services.Platform;

namespace RPM.Desktop.Tests;

/// <summary>
/// The WinUI head's interface-thread context, which stops a database refusal already on screen before
/// it reaches the dispatcher queue. On WinUI, an exception rethrown there ends the process with a stowed
/// exception, and no managed handler runs. After the main window has closed, the app is already ending,
/// so any exception is stopped and recorded as an exception instead of a crash.
/// </summary>
public class RefusalGuardContextTests
{
    /// <summary>Runs every callback where it is posted, the way a single interface thread does.</summary>
    private sealed class InlineContext : SynchronizationContext
    {
        public int Started;
        public int Completed;

        public override void Post(SendOrPostCallback d, object? state) => d(state);
        public override void Send(SendOrPostCallback d, object? state) => d(state);
        public override void OperationStarted() => Started++;
        public override void OperationCompleted() => Completed++;
    }

    private static readonly SqliteException OnScreen = new("no such table: pl_node", 1);

    private readonly List<Exception> _crashes = [];
    private readonly List<Exception> _exceptions = [];

    private RefusalGuardContext Guard(InlineContext inner, bool ended = false) =>
        new(inner, error => ReferenceEquals(error, OnScreen), () => ended,
            (error, kind) => (kind == FailureKind.Crash ? _crashes : _exceptions).Add(error));

    [Fact]
    public void A_refusal_already_on_screen_is_stopped_at_the_context()
    {
        var guard = Guard(new InlineContext());

        guard.Post(_ => throw OnScreen, null);

        Assert.Empty(_crashes);
    }

    [Fact]
    public void Anything_else_is_recorded_and_still_thrown()
    {
        var guard = Guard(new InlineContext());
        var defect = new InvalidOperationException("a defect");

        var thrown = Assert.Throws<InvalidOperationException>(() => guard.Post(_ => throw defect, null));

        Assert.Same(defect, thrown);
        Assert.Equal([defect], _crashes);
        Assert.Empty(_exceptions);
    }

    [Fact]
    public void After_the_main_window_closed_an_exception_is_stopped_and_recorded_as_an_exception()
    {
        var guard = Guard(new InlineContext(), ended: true);
        var defect = new InvalidOperationException("after close");

        guard.Post(_ => throw defect, null);

        Assert.Empty(_crashes);
        Assert.Equal([defect], _exceptions);
    }

    /// <summary>A refusal already on screen is stopped by its own rule first, and is not recorded.</summary>
    [Fact]
    public void After_close_a_refusal_already_on_screen_is_still_not_recorded()
    {
        var guard = Guard(new InlineContext(), ended: true);

        guard.Post(_ => throw OnScreen, null);

        Assert.Empty(_crashes);
        Assert.Empty(_exceptions);
    }

    /// <summary>The path the Windows run took: an async void handler that throws after an await. Its
    /// builder posts the exception back to the context it started on, and that post is what reaches the
    /// dispatcher queue on WinUI. Under the guard it stops there.</summary>
    [Fact]
    public void An_async_void_handler_that_throws_a_refusal_after_an_await_is_stopped()
    {
        var inner = new InlineContext();
        var guard = Guard(inner);
        var before = SynchronizationContext.Current;
        try
        {
            SynchronizationContext.SetSynchronizationContext(guard);
            Handler();
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }

        Assert.Empty(_crashes);
        Assert.Equal(1, inner.Started);
        Assert.Equal(1, inner.Completed);

        static async void Handler()
        {
            await Task.Yield();
            throw OnScreen;
        }
    }

    [Fact]
    public void A_copy_guards_the_same_way()
    {
        var copy = Guard(new InlineContext()).CreateCopy();

        copy.Post(_ => throw OnScreen, null);

        Assert.Empty(_crashes);
    }

    /// <summary>A copy is what an await captures, so it must keep the after-close rule too. The copy wraps
    /// the base context's copy, whose Post runs on the thread pool, so this sends, which runs inline.</summary>
    [Fact]
    public void A_copy_keeps_the_after_close_rule()
    {
        var copy = Guard(new InlineContext(), ended: true).CreateCopy();
        var defect = new InvalidOperationException("after close");

        copy.Send(_ => throw defect, null);

        Assert.Equal([defect], _exceptions);
    }
}
