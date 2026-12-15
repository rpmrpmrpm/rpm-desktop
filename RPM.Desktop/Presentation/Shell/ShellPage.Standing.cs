namespace RPM.Desktop.Presentation.Shell;

public sealed partial class ShellPage
{
    /// <summary>
    /// Asks the server for the account's standing again. Called each time the library is shown: at
    /// launch, and when the setup wizard hands over.
    ///
    /// <para>Signing in asks too, but the standing can change after that: while the wizard is still open,
    /// or while the app is closed. Without this, a new supporter, an ended plan or a tester mark would wait
    /// for the next sign-in or a visit to the Cloud settings.</para>
    /// </summary>
    private static void AskStanding()
    {
        if (App.Services.GetService<SupporterService>() is { } supporter)
            RPM.Desktop.Services.Shell.Background.Run(() => supporter.GetAsync());
    }
}
