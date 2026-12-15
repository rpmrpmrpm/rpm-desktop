using RPM.Core.Crashes;

namespace RPM.Core.Cloud;

/// <summary>
/// Whether a crash report carries the person who sent it.
///
/// <para>A full report carries the recent log, and the server keeps the account. An anonymous report
/// carries the stack, the version, the OS, the architecture and the install id, and nothing else. The
/// server applies the same rule to the <c>scope</c> field, so a report that arrives without "full" is
/// stored anonymously whatever it carries.</para>
///
/// <para>The desktop decides it from the account: full for a closed beta tester, anonymous for
/// everyone else, signed out included. This type is the only way to make a <see cref="CrashReport"/>.
/// Feedback is not scoped: it is always full (<see cref="FeedbackReport.Full"/>).</para>
/// </summary>
public sealed class ReportScope
{
    public static readonly ReportScope Full = new("full");
    public static readonly ReportScope Anonymous = new(null);

    private ReportScope(string? wire) => Wire = wire;

    /// <summary>The value of the request's <c>scope</c> field: "full", or null.</summary>
    public string? Wire { get; }

    public bool IsFull => Wire is not null;

    /// <param name="isTester">Whether the signed-in account has the closed beta tester mark. False
    /// when nobody is signed in.</param>
    public static ReportScope ForTester(bool isTester) => isTester ? Full : Anonymous;

    public CrashReport Crash(
        string crashId, string head, string appVersion, string platform, string architecture,
        long crashedAtUtcTicks, string installId, string? exception, string? systemReport,
        string? systemReportKind, string? recent, FailureKind kind) => new(
        crashId, head, appVersion, platform, architecture, crashedAtUtcTicks, installId,
        exception, systemReport, systemReportKind, IsFull ? recent : null, Wire, kind);
}
