using System.Text.Json;
using RPM.Core.Crashes;

namespace RPM.Core.Tests;

public class CrashConsentTests
{
    [Theory]
    [InlineData(CrashConsent.NotAsked, 0, 0, CrashStep.Nothing)]
    [InlineData(CrashConsent.Send, 0, 0, CrashStep.Nothing)]
    [InlineData(CrashConsent.DontSend, 0, 0, CrashStep.Nothing)]
    [InlineData(CrashConsent.NotAsked, 2, 0, CrashStep.Ask)]
    [InlineData(CrashConsent.Send, 2, 0, CrashStep.Send)]
    [InlineData(CrashConsent.DontSend, 2, 0, CrashStep.Discard)]
    [InlineData(CrashConsent.NotAsked, 1, 3, CrashStep.Ask)]
    [InlineData(CrashConsent.Send, 0, 3, CrashStep.Send)]
    [InlineData(CrashConsent.DontSend, 0, 3, CrashStep.Discard)]
    public void What_happens_at_launch(CrashConsent consent, int crashes, int exceptions, CrashStep expected)
    {
        Assert.Equal(expected, CrashConsentRule.Next(consent, crashes, exceptions));
    }

    /// <summary>The question's window says that rpm closed unexpectedly. Exceptions alone do not say that
    /// is true, so they wait for an answer given at a crash or in Settings.</summary>
    [Fact]
    public void Exceptions_alone_do_not_ask()
    {
        Assert.Equal(CrashStep.Nothing, CrashConsentRule.Next(CrashConsent.NotAsked, 0, 3));
    }

    [Fact]
    public void The_failure_kind_is_saved_by_name()
    {
        Assert.Equal("\"Exception\"", JsonSerializer.Serialize(FailureKind.Exception));
        Assert.Equal(FailureKind.Crash, JsonSerializer.Deserialize<FailureKind>("\"Crash\""));
    }

    /// <summary>The page fires Toggled when it draws the switch; that is not an answer.</summary>
    [Theory]
    [InlineData(false, CrashConsent.NotAsked, null)]
    [InlineData(false, CrashConsent.DontSend, null)]
    [InlineData(true, CrashConsent.Send, null)]
    [InlineData(true, CrashConsent.NotAsked, CrashConsent.Send)]
    [InlineData(true, CrashConsent.DontSend, CrashConsent.Send)]
    [InlineData(false, CrashConsent.Send, CrashConsent.DontSend)]
    public void The_switch_changes_the_setting_only_when_it_disagrees_with_it(bool isOn, CrashConsent current, CrashConsent? expected)
    {
        Assert.Equal(expected, CrashConsentRule.FromSwitch(isOn, current));
    }

    /// <summary>The answer is saved in settings.json by name, so adding a value cannot change what a
    /// saved answer means.</summary>
    [Fact]
    public void The_answer_is_saved_by_name()
    {
        Assert.Equal("\"DontSend\"", JsonSerializer.Serialize(CrashConsent.DontSend));
        Assert.Equal(CrashConsent.Send, JsonSerializer.Deserialize<CrashConsent>("\"Send\""));
    }
}
