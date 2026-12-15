using System.Text.Json.Serialization;

namespace RPM.Core.Crashes;

/// <summary>
/// What a recorded failure did to the app.
///
/// <para><see cref="Crash"/>: the process ended because of the failure. <see cref="Exception"/>: anything
/// else. The app kept running, or the app was already ending for another reason, such as the user closing
/// it. The server files the two in separate lists, so a crash report always means that the app went down
/// because of an error.</para>
///
/// <para><see cref="Crash"/> is the zero value on purpose. Crash files and pending reports written before
/// this field existed have no value for it, and every one of them was a crash.</para>
///
/// <para>Saved by name, so adding a value cannot change a saved one.</para>
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter<FailureKind>))]
public enum FailureKind
{
    Crash,
    Exception,
}

/// <summary>Decides whether a run is reported as a crash or as an exception, from what the run left
/// behind.</summary>
public static class FailureVerdict
{
    /// <summary>A crash when the operating system wrote a crash report for the run, or when the run
    /// recorded a failure that ended the process. Otherwise an exception.</summary>
    /// <param name="systemReport">Whether the operating system wrote a crash report for the run. It writes
    /// one only for a process that it ended.</param>
    /// <param name="failures">The failures in the run's crash file, or none.</param>
    public static FailureKind Of(bool systemReport, IEnumerable<CrashFailure> failures) =>
        systemReport || failures.Any(f => f.Kind == FailureKind.Crash) ? FailureKind.Crash : FailureKind.Exception;
}
