using Microsoft.UI.Xaml.Controls;
using RPM.Core.Cloud;

namespace RPM.Desktop.Presentation.Main.LeftPane;

/// <summary>
/// The person's description (bio), where the name is changed: the Feed's edit page (<see cref="FeedEdit"/>)
/// and the profile settings (<c>ProfileSettingsPage</c>). It is the phones' description card.
///
/// <para>A box of several lines, with a prompt in it while it is empty, and under it how many of the 160
/// characters are used. What is typed beyond 160 characters or 4 lines is cut
/// (<see cref="RpmBio.Fit"/>). The page sends it with its other changes, after the names, and only when it
/// differs from the stored one (<see cref="HasNew"/>).</para>
/// </summary>
internal sealed class BioField
{
    private readonly StackPanel _root = new() { Spacing = 6 };
    private readonly TextBox _box;
    private readonly TextBlock _count;
    private string _stored;

    /// <param name="stored">The description the person has; empty or null when they wrote none.</param>
    /// <param name="fieldSize">The size of the text typed.</param>
    /// <param name="noteSize">The size of the count under it.</param>
    public BioField(string? stored, double fieldSize, double noteSize)
    {
        _stored = stored ?? "";
        _box = new TextBox
        {
            Text = _stored,
            PlaceholderText = Loc.Get("Profile_BioPrompt"),
            FontSize = fieldSize,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            // Prose that other people read, so spell checking is on. The implicit style turns it off for the
            // name and path fields that make up the rest of the app.
            IsSpellCheckEnabled = true,
            MaxLength = RpmBio.Most,
            MinHeight = 76,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_box, Loc.Get("Profile_Bio"));
        _box.TextChanged += (_, _) => OnTyped();
        _root.Children.Add(_box);

        _count = new TextBlock
        {
            FontSize = noteSize,
            Foreground = FeedCards.White(0x88),
            HorizontalAlignment = HorizontalAlignment.Right,
        };
        _root.Children.Add(_count);
        ShowCount();
    }

    public FrameworkElement Root => _root;

    /// <summary>What is typed, as it is sent: cleaned as the server cleans it (<see cref="RpmBio.Clean"/>).</summary>
    public string Typed => RpmBio.Clean(_box.Text);

    /// <summary>A description to save: what is typed differs from the stored one.</summary>
    public bool HasNew => RpmBio.Differs(_box.Text, _stored);

    /// <summary>What is typed changed.</summary>
    public event Action? Changed;

    /// <summary>The description was saved as <paramref name="kept"/> (the server's cleaned text): it is the
    /// stored one from now on. The box keeps what was typed, so the caret does not move.</summary>
    public void MarkSaved(string kept) => _stored = kept;

    /// <summary>Cuts what goes past 4 lines or 160 characters. Putting the kept text back raises TextChanged
    /// again, which then finds nothing to cut.</summary>
    private void OnTyped()
    {
        var kept = RpmBio.Fit(_box.Text);
        if (kept != _box.Text)
        {
            var caret = Math.Clamp(_box.SelectionStart, 0, kept.Length);
            _box.Text = kept;
            _box.SelectionStart = caret;
            return;
        }
        ShowCount();
        Changed?.Invoke();
    }

    private void ShowCount() => _count.Text = Loc.Format("Profile_BioCount", RpmBio.Count(_box.Text));
}
