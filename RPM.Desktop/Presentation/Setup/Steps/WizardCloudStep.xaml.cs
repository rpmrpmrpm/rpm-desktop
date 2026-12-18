using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

using RPM.Core.Cloud;

namespace RPM.Desktop.Presentation.Setup.Steps;

/// <summary>
/// The cloud step: the sync mode, and the linked storage accounts. The mode is written when a choice is
/// made, as in the cloud settings, so Next only moves on.
/// </summary>
public sealed partial class WizardCloudStep : UserControl
{
    /// <summary>Next was pressed.</summary>
    public event EventHandler? Finished;

    private readonly SettingsService _settings = App.Services.GetRequiredService<SettingsService>();

    /// <summary>Set while the radio buttons are filled in from the settings, so that doing so does not
    /// count as a choice.</summary>
    private bool _dressing;

    public WizardCloudStep()
    {
        InitializeComponent();
        Kicker.Text = WizardSteps.Kicker(5);

        // The wizard can close while this step is up: a new language rebuilds the whole page.
        Unloaded += (_, _) => LinkedCard.Stop();
    }

    /// <summary>Called by the host when this step comes up: the mode is read from the settings, and the
    /// linked storage card reads its list.</summary>
    public void Arrived()
    {
        _dressing = true;
        try
        {
            (_settings.CloudMode switch
            {
                CloudSyncMode.All => ModeAll,
                CloudSyncMode.Selected => ModeSelected,
                _ => ModeNone,
            }).IsChecked = true;
        }
        finally
        {
            _dressing = false;
        }
        LinkedCard.Start();
    }

    /// <summary>Called by the host when another step comes up. The card stops reading.</summary>
    public void Left() => LinkedCard.Stop();

    private void Mode_Checked(object sender, RoutedEventArgs e)
    {
        if (_dressing || sender is not RadioButton { Tag: string tag })
            return;
        _settings.ChooseCloudMode(tag switch
        {
            "All" => CloudSyncMode.All,
            "Selected" => CloudSyncMode.Selected,
            _ => CloudSyncMode.None,
        });
    }

    private void Next_Click(object sender, RoutedEventArgs e) => Finished?.Invoke(this, EventArgs.Empty);
}
