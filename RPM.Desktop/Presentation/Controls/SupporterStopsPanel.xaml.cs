using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Cloud;
using RPM.Desktop.Services.Account;
using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Controls;

/// <summary>
/// The supporter slider: four amounts, from the free 25 GB to Unlimited. Someone who does not pay
/// starts on Unlimited and pays for the stop chosen through a Stripe checkout. Someone who pays through
/// Stripe starts on the stop paid for, and changes it here without leaving the app.
/// </summary>
/// <remarks>
/// <para>It reads the account from <see cref="SupporterService.Current"/> and follows
/// <see cref="SupporterService.Changed"/>. It hides itself when <see cref="SupporterOffer.ShowsSlider"/>
/// says no: the standing is not known, or a store pays. <see cref="ShownChanged"/> tells the window
/// around it, so that window can offer something else.</para>
/// <para>The slider is placed once, on the first known standing. A later answer, such as the one read
/// after a change, does not move it under the user's hand.</para>
/// </remarks>
public sealed partial class SupporterStopsPanel : UserControl
{
    private static readonly Brush Lit = new SolidColorBrush(Microsoft.UI.Colors.White);
    private static readonly Brush Dim = new SolidColorBrush(Windows.UI.Color.FromArgb(0x88, 0xFF, 0xFF, 0xFF));

    private readonly SupporterService _supporter = App.Services.GetRequiredService<SupporterService>();
    private bool _placed;
    private bool _busy;
    private bool? _shown;

    // A change made from here: the stop changed to, and what to say about it while that stop is chosen.
    private (StorageStop Stop, string Line)? _done;

    // Why the last action did nothing. Cleared when the slider moves.
    private string? _problem;

    public SupporterStopsPanel() => InitializeComponent();

    /// <summary>Raised when a Stripe page opened in the browser, so a window around this can close.</summary>
    public event Action? BrowserOpened;

    /// <summary>Raised when the stop chosen on the slider changes.</summary>
    public event Action<StorageStop>? ChosenChanged;

    /// <summary>Raised when the panel shows or hides itself.</summary>
    public event Action<bool>? ShownChanged;

    /// <summary>The stop chosen on the slider.</summary>
    public StorageStop Chosen =>
        StorageStops.All[Math.Clamp((int)Math.Round(StopSlider.Value), 0, StorageStops.All.Count - 1)];

    private void Panel_Loaded(object sender, RoutedEventArgs e)
    {
        // A page that is kept and shown again can belong to another account by now: place the slider again
        // from the standing as it is, and drop what was said about an earlier change.
        _placed = false;
        _done = null;
        _problem = null;
        _supporter.Changed += OnSupporterChanged;
        Render();
    }

    private void Panel_Unloaded(object sender, RoutedEventArgs e) => _supporter.Changed -= OnSupporterChanged;

    private void OnSupporterChanged() => DispatcherQueue.TryEnqueue(Render);

    private void Stop_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        _problem = null;
        Render();
        ChosenChanged?.Invoke(Chosen);
    }

    private void Render()
    {
        var status = _supporter.Current;
        var shows = SupporterOffer.ShowsSlider(status);
        Visibility = shows ? Visibility.Visible : Visibility.Collapsed;
        if (_shown != shows)
        {
            _shown = shows;
            ShownChanged?.Invoke(shows);
        }
        if (!shows || status is null) return;

        if (!_placed)
        {
            _placed = true;
            StopSlider.Value = IndexOf(SupporterOffer.Opening(status));
        }

        var chosen = Chosen;
        StorageStop? paid = status.Stop is { } stop && StorageStops.IsPaid(stop) ? stop : null;
        StackPanel[] names = [Name0, Name1, Name2, Name3];
        for (var at = 0; at < names.Length; at++)
        {
            var here = StorageStops.All[at];
            ((TextBlock)names[at].Children[0]).Foreground = here == chosen ? Lit : Dim;
            names[at].Children[1].Visibility = here == paid ? Visibility.Visible : Visibility.Collapsed;
        }

        DetailText.Text = Loc.Get(DetailKey(chosen));

        string? note = null;
        if (_done is { } done && done.Stop == chosen)
        {
            ActionButton.Visibility = Visibility.Collapsed;
            note = done.Line;
        }
        else
        {
            var action = SupporterOffer.ActionFor(status, chosen);
            ActionButton.Visibility = action is SupporterOffer.Action.Nothing ? Visibility.Collapsed : Visibility.Visible;
            ActionIcon.Visibility = action is SupporterOffer.Action.Checkout ? Visibility.Visible : Visibility.Collapsed;
            ActionText.Text = action switch
            {
                SupporterOffer.Action.Checkout => Loc.Get("Cloud_BecomeSupporter"),
                SupporterOffer.Action.Change change => Loc.Format("Supporter_ChangeTo", Loc.Get(NameKey(change.Stop))),
                SupporterOffer.Action.Manage => Loc.Get("Supporter_Manage"),
                _ => "",
            };
            if (action is SupporterOffer.Action.Change { Up: var up })
                note = Loc.Get(up ? "Supporter_ChangeUpNote" : "Supporter_ChangeDownNote");
        }
        ActionButton.IsEnabled = !_busy;

        note = _problem ?? note;
        NoteText.Text = note ?? "";
        NoteText.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void Action_Click(object sender, RoutedEventArgs e) => _ = ActAsync();

    private async Task ActAsync()
    {
        if (_busy || _supporter.Current is not { } status) return;

        var action = SupporterOffer.ActionFor(status, Chosen);
        _busy = true;
        _problem = null;
        Render();
        try
        {
            switch (action)
            {
                case SupporterOffer.Action.Checkout checkout:
                    await SupporterLinks.OpenBecomeSupporterAsync(checkout.Stop);
                    BrowserOpened?.Invoke();
                    break;

                case SupporterOffer.Action.Change change:
                    Say(await _supporter.ChangeStopAsync(change.Stop, change.Up, CancellationToken.None), change.Stop);
                    break;

                case SupporterOffer.Action.Manage:
                    var page = await _supporter.ManageAsync();
                    if (page is SupporterService.PaymentPage.At at)
                    {
                        SupporterLinks.OpenPage(at);
                        BrowserOpened?.Invoke();
                    }
                    else
                    {
                        _problem = Loc.Get(SupporterLinks.ManageNoteKey(page));
                    }
                    break;
            }
        }
        finally
        {
            _busy = false;
            Render();
        }
    }

    private void Say(SupporterService.StopChange change, StorageStop stop)
    {
        switch (change)
        {
            case SupporterService.StopChange.Up:
                _done = (stop, Loc.Format("Supporter_ChangedUp", Loc.Get(NameKey(stop))));
                break;
            case SupporterService.StopChange.Down down:
                _done = (stop, Loc.Format("Supporter_ChangedDown", down.KeepsUntil.LocalDateTime.ToString("d"), Loc.Get(NameKey(stop))));
                break;
            case SupporterService.StopChange.Same:
                _done = (stop, Loc.Format("Supporter_ChangeAlready", Loc.Get(NameKey(stop))));
                break;
            case SupporterService.StopChange.Declined:
                _problem = Loc.Get("Supporter_ChangeDeclined");
                break;
            case SupporterService.StopChange.NoSubscription:
                _problem = Loc.Get("Supporter_NoSubscription");
                break;
            case SupporterService.StopChange.Failed:
                _problem = Loc.Get("Supporter_ChangeFailed");
                break;
        }
    }

    private static int IndexOf(StorageStop stop)
    {
        for (var at = 0; at < StorageStops.All.Count; at++)
            if (StorageStops.All[at] == stop) return at;
        throw new ArgumentOutOfRangeException(nameof(stop), stop, null);
    }

    /// <summary>The string key of a stop's name.</summary>
    public static string NameKey(StorageStop stop) => stop switch
    {
        StorageStop.Free => "Supporter_StopFree",
        StorageStop.Gb100 => "Supporter_StopGb100",
        StorageStop.Gb250 => "Supporter_StopGb250",
        StorageStop.Unlimited => "Supporter_StopUnlimited",
        _ => throw new ArgumentOutOfRangeException(nameof(stop), stop, null),
    };

    private static string DetailKey(StorageStop stop) => stop switch
    {
        StorageStop.Free => "Supporter_StopFreeDetail",
        StorageStop.Gb100 => "Supporter_StopGb100Detail",
        StorageStop.Gb250 => "Supporter_StopGb250Detail",
        StorageStop.Unlimited => "Supporter_StopUnlimitedDetail",
        _ => throw new ArgumentOutOfRangeException(nameof(stop), stop, null),
    };
}
