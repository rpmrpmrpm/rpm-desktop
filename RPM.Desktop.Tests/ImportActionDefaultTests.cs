using System.Xml.Linq;
using RPM.Desktop.Presentation.Setup.Steps;
using RPM.Desktop.Services.Shell;

namespace RPM.Desktop.Tests;

/// <summary>
/// A first run copies the person's files by default and does not move them. Two places set the
/// default: the radio that is checked when the setup wizard's import step opens, and the record default
/// in <c>SettingsService</c> for a settings file that has no ImportAction. Both are read as text,
/// because the record is private and the radio is markup.
/// </summary>
public class ImportActionDefaultTests
{
    private static readonly string Root = FindRoot();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "RPM.Desktop")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root not found from the test binary");
    }

    private static string Read(params string[] parts) =>
        File.ReadAllText(Path.Combine([Root, "RPM.Desktop", .. parts]));

    [Fact]
    public void TheWizardOpensWithCopyChecked()
    {
        var page = XDocument.Parse(Read("Presentation", "Setup", "Steps", "WizardImportStep.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var radios = page.Descendants()
            .Where(e => e.Name.LocalName == "RadioButton" && (string?)e.Attribute("GroupName") == "Originals")
            .ToList();
        Assert.Equal(3, radios.Count);

        var isChecked = radios.Where(r => (string?)r.Attribute("IsChecked") == "True").ToList();
        Assert.Single(isChecked);
        Assert.Equal("CopyOption", (string?)isChecked[0].Attribute(x + "Name"));
    }

    [Fact]
    public void TheSettingsDefaultIsCopy()
    {
        var code = Read("Services", "Shell", "SettingsService.cs");

        Assert.Contains("ImportAction ImportAction = ImportAction.Copy,", code);
    }

    /// <summary>With keep, the wizard's plan shows each file in the folder it is in now, under the name of
    /// the folder that was chosen.</summary>
    [Fact]
    public void TheKeepPlanShowsWhereEachFileIs()
    {
        var chosen = Path.Combine(Path.GetTempPath(), "Music");
        Assert.Equal("Music", Presentation.Setup.Steps.WizardImportStep.KeptFolderShown(chosen, chosen));
        Assert.Equal(Path.Combine("Music", "Band", "Record"),
            Presentation.Setup.Steps.WizardImportStep.KeptFolderShown(chosen, Path.Combine(chosen, "Band", "Record")));
        Assert.Equal(Path.Combine("Music", "Band"),
            Presentation.Setup.Steps.WizardImportStep.KeptFolderShown(chosen + Path.DirectorySeparatorChar, Path.Combine(chosen, "Band")));

        var elsewhere = Path.Combine(Path.GetTempPath(), "Other");
        Assert.Equal(elsewhere, Presentation.Setup.Steps.WizardImportStep.KeptFolderShown(chosen, elsewhere));
    }

    /// <summary>The starter tracks are unpacked into a temporary folder that is emptied after the import, so
    /// the keep choice is not offered for them.</summary>
    [Fact]
    public void TheStarterTracksAreNotKeptWhereTheyAre()
    {
        var code = Read("Presentation", "Setup", "Steps", "WizardImportStep.xaml.cs");
        Assert.Contains("KeepOption.Visibility = StarterChosen ? Visibility.Collapsed : Visibility.Visible;", code);
        Assert.Contains("if (StarterChosen && KeepOption.IsChecked == true)", code);
    }

    /// <summary>With keep, no file is renamed, so the wizard does not show the layout choice: the plan and
    /// the import use the stored default layout, and leaving the step does not store the hidden choice.
    /// With move or copy, the picked layout is used and stored.</summary>
    [Fact]
    public void KeepUsesTheStoredLayoutAndDoesNotShowTheChoice()
    {
        var picked = RPM.Core.Import.NamingTemplate.ArtistAlbumWorkMovement;
        var stored = RPM.Core.Import.NamingTemplate.ArtistAlbumNumberedTitle;
        Assert.NotEqual(picked.Name, stored.Name);

        Assert.Same(stored, WizardImportStep.LayoutFor(ImportAction.KeepWhereTheyAre, picked, stored));
        Assert.Same(picked, WizardImportStep.LayoutFor(ImportAction.Copy, picked, stored));
        Assert.Same(picked, WizardImportStep.LayoutFor(ImportAction.Move, picked, stored));

        Assert.Equal(stored.Name, WizardImportStep.LayoutToStore(ImportAction.KeepWhereTheyAre, picked, stored.Name));
        Assert.Null(WizardImportStep.LayoutToStore(ImportAction.KeepWhereTheyAre, picked, null));
        Assert.Equal(picked.Name, WizardImportStep.LayoutToStore(ImportAction.Copy, picked, stored.Name));

        var code = Read("Presentation", "Setup", "Steps", "WizardImportStep.xaml.cs");
        Assert.Contains("LayoutCard.Visibility = keep ? Visibility.Collapsed : Visibility.Visible;", code);
        Assert.Contains("x:Name=\"LayoutCard\"", Read("Presentation", "Setup", "Steps", "WizardImportStep.xaml"));
    }

    /// <summary>Nothing is written into files kept where they are unless the person turns it on in
    /// Settings. A settings file that does not say writes nothing. The wizard and the import from another
    /// app do not ask, so choosing keep there leaves the files as they are.</summary>
    [Fact]
    public void KeptFilesAreNotWrittenByDefault()
    {
        // A new SettingsService holds the record's defaults, which are also what Load gives a settings file
        // that has no value for this. Only getters are used, so the real settings file is not written.
        var settings = new SettingsService();
        Assert.False(settings.TagFilesLeftInPlace);
        Assert.Equal(RPM.Core.Models.OrganizeMode.LeaveUntagged,
            SettingsService.ModeFor(ImportAction.KeepWhereTheyAre, settings.TagFilesLeftInPlace));

        Assert.DoesNotContain("TagFilesLeftInPlace", Read("Presentation", "Setup", "Steps", "WizardImportStep.xaml.cs"));
        Assert.DoesNotContain("CheckBox", Read("Presentation", "Setup", "Steps", "WizardImportStep.xaml"));
    }
}
