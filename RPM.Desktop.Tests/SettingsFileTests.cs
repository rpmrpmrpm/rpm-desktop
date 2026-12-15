using System.Text.Json;
using RPM.Desktop.Services.Shell;

namespace RPM.Desktop.Tests;

/// <summary>
/// settings.json is read by every later build, so a key that a build no longer knows must not stop the
/// file from loading. A failed read starts the app with no settings.
/// </summary>
public class SettingsFileTests
{
    [Fact]
    public void A_file_with_a_key_this_build_does_not_know_keeps_its_other_values()
    {
        // BetaWelcomed is in the files of closed beta testers.
        const string json = """
            {
              "LibraryPath": "/Music",
              "SupporterTester": true,
              "SupporterUntilUnix": 1900000000,
              "BetaWelcomed": ["account-a"]
            }
            """;

        var model = JsonSerializer.Deserialize(json, SettingsService.SettingsServiceJson.Default.Model);

        Assert.NotNull(model);
        Assert.Equal("/Music", model.LibraryPath);
        Assert.True(model.SupporterTester);
        Assert.Equal(1900000000, model.SupporterUntilUnix);
    }
}
