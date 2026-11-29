using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Cloud;

namespace RPM.Desktop.Presentation.Main.LeftPane;

/// <summary>
/// The @username, where the name is changed: the Feed's edit page (<see cref="FeedEdit"/>) and the profile
/// settings (<c>ProfileSettingsPage</c>). It is the phones' username card (<c>NameCard</c> in rpm-android).
///
/// <para>A username is chosen once. Until then this is a field with "@" in front. What is typed is kept to
/// the characters a username can hold, lower case, cut at 15 (<see cref="RpmUsername.Filter"/>), and asked
/// of the server 450 ms after the typing stops. One line under it says the rules, that it is checking, that
/// the name is free (in the developers' green) or taken (in red), or that it is not allowed; a second line
/// says it cannot be changed later. Once chosen, the name is shown with a lock and the field is gone.</para>
///
/// <para>Out of order: each question to the server cancels the one before, and an answer is used only
/// while its question is the newest (<see cref="_asking"/>).</para>
/// </summary>
internal sealed class UsernameField
{
    /// <summary>How long the typing must stop before the server is asked, as on the phones.</summary>
    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(450);

    private const string Lock = "";

    private static RpmCommunityClient Community => App.Services.GetRequiredService<RpmCommunityClient>();

    private readonly StackPanel _root = new() { Spacing = 6 };
    private readonly double _fieldSize;
    private readonly double _noteSize;
    private string _chosen;
    private TextBox? _box;
    private TextBlock? _said;
    private string? _lastNormal;
    private CancellationTokenSource? _asking;

    /// <param name="chosen">The username the person has; empty or null when they have none yet.</param>
    /// <param name="fieldSize">The size of the name and of the text typed.</param>
    /// <param name="noteSize">The size of the lines under it.</param>
    public UsernameField(string? chosen, double fieldSize, double noteSize)
    {
        _chosen = chosen ?? "";
        _fieldSize = fieldSize;
        _noteSize = noteSize;
        Build();
    }

    public FrameworkElement Root => _root;

    /// <summary>What is typed, as it would be stored (<see cref="RpmUsername.Normal"/>).</summary>
    public string Typed => RpmUsername.Normal(_box?.Text);

    /// <summary>What the field says of <see cref="Typed"/>.</summary>
    public RpmUsernameCheck Check { get; private set; } = RpmUsernameCheck.Unchecked;

    /// <summary>A username to save: the person has none yet and typed one.</summary>
    public bool HasNew => _chosen.Length == 0 && Typed.Length > 0;

    /// <summary>Whether the page may be saved as far as the username goes: it is optional, but something
    /// typed must be free, or not checked because the server could not be asked.</summary>
    public bool MaySave => RpmUsername.MaySave(_chosen, Typed, Check);

    /// <summary>What is typed changed, or the server answered.</summary>
    public event Action? Changed;

    /// <summary>The typed username was saved: it is shown with the lock from now on.</summary>
    public void MarkSaved()
    {
        if (!HasNew)
            return;
        _asking?.Cancel();
        _asking = null;
        _chosen = Typed;
        Build();
        Changed?.Invoke();
    }

    private void Build()
    {
        _root.Children.Clear();
        _box = null;
        _said = null;
        if (_chosen.Length > 0)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
            row.Children.Add(FeedCards.Glyph(Lock, _fieldSize, FeedCards.White(0x99)));
            row.Children.Add(new TextBlock
            {
                Text = "@" + _chosen,
                FontSize = _fieldSize,
                Foreground = FeedCards.White(0xFF),
                VerticalAlignment = VerticalAlignment.Center,
                IsTextSelectionEnabled = true,
            });
            _root.Children.Add(row);
            _root.Children.Add(Note(Loc.Get("Profile_UsernameLocked")));
            return;
        }

        var field = new Grid { ColumnSpacing = 6 };
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        field.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        field.Children.Add(new TextBlock
        {
            Text = "@",
            FontSize = _fieldSize,
            Foreground = FeedCards.White(0x99),
            VerticalAlignment = VerticalAlignment.Center,
        });
        // No MaxLength: a pasted "@name" would be cut before its "@" is taken off. The filter cuts at 15.
        _box = new TextBox
        {
            FontSize = _fieldSize,
            IsSpellCheckEnabled = false,
            IsTextPredictionEnabled = false,
        };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(_box, Loc.Get("Profile_Username"));
        _box.TextChanged += (_, _) => OnTyped();
        Grid.SetColumn(_box, 1);
        field.Children.Add(_box);
        _root.Children.Add(field);

        _said = Note("");
        _root.Children.Add(_said);
        _root.Children.Add(Note(Loc.Get("Profile_UsernameForGood")));
        Show();
    }

    /// <summary>Keeps what a username can hold, then asks about it. Putting the kept text back raises
    /// TextChanged again; the same name is not asked twice (<see cref="_lastNormal"/>).</summary>
    private void OnTyped()
    {
        if (_box is not { } box)
            return;
        var kept = RpmUsername.Filter(box.Text);
        if (kept != box.Text)
        {
            var caret = Math.Clamp(box.SelectionStart - (box.Text.Length - kept.Length), 0, kept.Length);
            box.Text = kept;
            box.SelectionStart = caret;
        }
        _ = AskAsync(RpmUsername.Normal(kept));
    }

    private async Task AskAsync(string normal)
    {
        if (normal == _lastNormal)
            return;
        _lastNormal = normal;
        _asking?.Cancel();
        _asking = null;

        Check = RpmUsername.Before(normal);
        Show();
        Changed?.Invoke();
        if (Check != RpmUsernameCheck.Checking)
            return;

        var asking = _asking = new CancellationTokenSource();
        RpmNameAvailability? said;
        try
        {
            await Task.Delay(Pause, asking.Token);
            said = await Community.GetUsernameAvailabilityAsync(normal, asking.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        if (asking != _asking)
            return;
        _asking = null;
        Check = RpmUsername.Of(said);
        Show();
        Changed?.Invoke();
    }

    /// <summary>The line under the field, for <see cref="Check"/>.</summary>
    private void Show()
    {
        if (_said is null)
            return;
        var name = Typed;
        var quiet = FeedCards.White(0x88);
        var red = (Brush)Application.Current.Resources["RpmRedBrush"];
        (_said.Text, _said.Foreground) = Check switch
        {
            RpmUsernameCheck.Invalid => (Loc.Get("Profile_UsernameRules"), red),
            RpmUsernameCheck.Checking => (Loc.Get("Profile_UsernameChecking"), quiet),
            RpmUsernameCheck.Free => (Loc.Format("Profile_UsernameFree", name), new SolidColorBrush(FeedCards.Developer)),
            RpmUsernameCheck.Taken => (Loc.Format("Profile_UsernameTaken", name), red),
            RpmUsernameCheck.Offensive => (Loc.Get("Profile_NameNotAllowed"), red),
            _ => (Loc.Get("Profile_UsernameRules"), (Brush)quiet),
        };
    }

    private TextBlock Note(string text) => new()
    {
        Text = text,
        FontSize = _noteSize,
        Foreground = FeedCards.White(0x88),
        TextWrapping = TextWrapping.Wrap,
    };
}
