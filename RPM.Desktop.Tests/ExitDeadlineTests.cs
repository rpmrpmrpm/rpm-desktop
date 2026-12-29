using RPM.Desktop.Services.Shell;

namespace RPM.Desktop.Tests;

/// <summary>The two limits that keep a closed or second copy of rpm from causing trouble: the time an exit
/// may take, and how often the file pipe is tried again.</summary>
public class ExitDeadlineTests
{
    [Fact]
    public void It_ends_the_process_when_the_limit_has_passed()
    {
        using var ended = new ManualResetEventSlim();
        ExitDeadline.Start(TimeSpan.FromMilliseconds(20), ended.Set);
        Assert.True(ended.Wait(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void The_pipe_is_tried_again_less_and_less_often_up_to_a_limit()
    {
        var waits = new List<double>();
        for (var wait = MusicFileService.FirstRetry; waits.Count < 7; wait = MusicFileService.NextRetry(wait))
            waits.Add(wait.TotalSeconds);
        Assert.Equal([1, 2, 4, 8, 16, 30, 30], waits);
    }
}
