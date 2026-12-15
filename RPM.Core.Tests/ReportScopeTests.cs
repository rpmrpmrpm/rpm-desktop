using RPM.Core.Cloud;
using RPM.Core.Crashes;

namespace RPM.Core.Tests;

/// <summary>What an anonymous crash report leaves out, what a tester's keeps, and that feedback is
/// always full.</summary>
public class ReportScopeTests
{
    private static readonly PendingCrash Pending = new(
        "crash_0123456789abcdef01234567", "mac", "0.1.17", "macOS 26.5", "arm64", 1,
        "System.Exception: boom", null, null, "said boot: app ctor", FailureKind.Exception);

    /// <summary>Feedback asks for an answer, so every report keeps the log, the picture and the
    /// reply address, whoever sends it.</summary>
    [Fact]
    public void Feedback_is_full_for_everyone()
    {
        var report = FeedbackReport.Full(
            "question", "cloud", "Can I upload FLAC files?", "mac", "0.1.17", "macOS 26.5", "arm64",
            "install-1", "said boot: app ctor", "iVBORw0KGgo=", 638_000_000_000_000_000, "jan@example.com");

        Assert.Equal("question", report.Kind);
        Assert.Equal("Can I upload FLAC files?", report.Message);
        Assert.Equal("said boot: app ctor", report.Recent);
        Assert.Equal("iVBORw0KGgo=", report.ScreenshotPng);
        Assert.Equal("jan@example.com", report.ReplyTo);
        Assert.Equal("full", report.Scope);
    }

    [Fact]
    public void Crash_for_non_tester_stays_anonymous()
    {
        var report = Pending.ToReport("install-1", ReportScope.ForTester(false));

        Assert.Null(report.Recent);
        Assert.Null(report.Scope);
        Assert.Equal("System.Exception: boom", report.Exception);
    }

    [Fact]
    public void Anonymous_crash_keeps_the_stack_but_not_the_log()
    {
        var report = Pending.ToReport("install-1", ReportScope.Anonymous);

        Assert.Null(report.Recent);
        Assert.Null(report.Scope);
        Assert.Equal("System.Exception: boom", report.Exception);
        Assert.Equal("install-1", report.InstallId);
    }

    [Fact]
    public void Full_crash_keeps_the_log()
    {
        var report = Pending.ToReport("install-1", ReportScope.Full);

        Assert.Equal("said boot: app ctor", report.Recent);
        Assert.Equal("full", report.Scope);
    }

    [Fact]
    public void A_pending_report_keeps_its_kind_in_every_scope()
    {
        Assert.Equal(FailureKind.Exception, Pending.ToReport("install-1", ReportScope.Anonymous).Kind);
        Assert.Equal(FailureKind.Exception, Pending.ToReport("install-1", ReportScope.Full).Kind);
    }

    /// <summary>The desktop has one binary for testers and everyone else, so the account decides.</summary>
    [Fact]
    public void Only_a_tester_account_is_full()
    {
        Assert.Same(ReportScope.Full, ReportScope.ForTester(true));
        Assert.Same(ReportScope.Anonymous, ReportScope.ForTester(false));
        Assert.Equal("full", ReportScope.Full.Wire);
        Assert.Null(ReportScope.Anonymous.Wire);
    }
}
