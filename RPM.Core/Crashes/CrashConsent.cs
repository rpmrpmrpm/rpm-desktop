using System.Text.Json.Serialization;

namespace RPM.Core.Crashes;

/// <summary>Whether crash reports are sent. The person is asked once, at the first crash, and the answer
/// is remembered. It is saved by name, so adding a value in the middle cannot change a saved
/// answer.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CrashConsent>))]
public enum CrashConsent
{
    NotAsked,
    Send,
    DontSend,
}

/// <summary>What the launch does about pending crash reports.</summary>
public enum CrashStep
{
    Nothing,
    Ask,
    Send,
    Discard,
}

public static class CrashConsentRule
{
    /// <summary>
    /// What to do about the waiting reports.
    ///
    /// <para>The question is asked only when a crash is waiting. Its window says that rpm closed
    /// unexpectedly, which is not true of an exception. Exceptions wait, unsent, until the user has
    /// answered at a crash or in Settings, and then follow the answer.</para>
    /// </summary>
    public static CrashStep Next(CrashConsent consent, int crashes, int exceptions) =>
        crashes + exceptions == 0 ? CrashStep.Nothing : consent switch
        {
            CrashConsent.Send => CrashStep.Send,
            CrashConsent.DontSend => CrashStep.Discard,
            _ => crashes > 0 ? CrashStep.Ask : CrashStep.Nothing,
        };

    /// <summary>The setting that the Settings switch asks for, or null when the switch only shows what
    /// is already set. Setting <c>IsOn</c> while the page draws also fires <c>Toggled</c>. This check
    /// tells that apart from the user. So drawing the switch off for <see cref="CrashConsent.NotAsked"/>
    /// does not record an answer that nobody gave.
    /// </summary>
    public static CrashConsent? FromSwitch(bool isOn, CrashConsent current) =>
        isOn == (current == CrashConsent.Send) ? null
        : isOn ? CrashConsent.Send
        : CrashConsent.DontSend;
}
