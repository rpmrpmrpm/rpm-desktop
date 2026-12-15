using RPM.Desktop.Services.Shell;

namespace RPM.Desktop.Tests;

/// <summary>
/// <see cref="AppRun"/> is what <see cref="UiTimer"/> reads to stop raising ticks after the main window has
/// closed, and what makes <c>App.EndRun</c> run once when both the window's Closed event and the Mac's quit
/// call it.
/// </summary>
public class AppRunTests
{
    [Fact]
    public void A_new_run_has_not_ended()
    {
        Assert.False(new AppRun().Ended);
    }

    [Fact]
    public void Only_the_first_End_is_told_to_do_the_work_of_ending()
    {
        var run = new AppRun();

        Assert.True(run.End());
        Assert.False(run.End());
        Assert.False(run.End());
    }

    [Fact]
    public void An_ended_run_stays_ended()
    {
        var run = new AppRun();
        run.End();
        run.End();

        Assert.True(run.Ended);
    }

    [Fact]
    public void End_from_many_threads_at_once_is_won_by_one_caller()
    {
        var run = new AppRun();
        var winners = 0;

        Parallel.For(0, 64, _ =>
        {
            if (run.End())
                Interlocked.Increment(ref winners);
        });

        Assert.Equal(1, winners);
        Assert.True(run.Ended);
    }
}
