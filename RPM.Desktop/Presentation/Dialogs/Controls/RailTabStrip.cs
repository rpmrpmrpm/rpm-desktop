using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RPM.Desktop.Presentation.Common;
using RPM.Desktop.Strings;
using Windows.UI;

namespace RPM.Desktop.Presentation.Dialogs.Controls;

/// <summary>The left pane's function rail, laid on its side. It is a frosted strip of buttons, each
/// with a glyph and a label. One of them is washed azure.
///
/// <para>It works like the rail: the user picks one of these. It is the same object, including the
/// wash. The wash comes from <see cref="SelectedSegment"/>, so it has the same colour as the library's
/// list, wall and table switch. Only the layout differs. The rail is an 82 px column, and it stacks the
/// glyph over the label. A dialog's tab strip has no height to spare, so it sets them side by
/// side.</para>
///
/// <para>The strip also owns the panels, not only the buttons. A tab strip that only reported clicks
/// would make every window repeat the same show-one-and-hide-the-rest loop, and those loops could drift
/// apart.</para>
/// </summary>
internal sealed partial class RailTabStrip : BorderBase
{
    /// <summary>One tab. It has the key that a panel is registered under, the <see cref="Loc"/> key
    /// for its label, and a Font Awesome code point such as "\uf02b". The label is translated, so it is
    /// a key and never a caption.
    /// </summary>
    /// <remarks>This is a plain struct, not a record. Uno's KeyEquality generator treats any record
    /// with a Key or Id member as needing its whole nest to be partial. Nothing here compares tabs for
    /// equality, so a record would add that cost for no gain.
    /// </remarks>
    internal readonly struct Tab
    {
        public Tab(string id, string labelKey, string glyph)
            => (Id, LabelKey, Glyph) = (id, labelKey, glyph);

        public string Id { get; }
        public string LabelKey { get; }
        public string Glyph { get; }
    }

    private readonly Dictionary<string, Button> _buttons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TextBlock> _labels = new(StringComparer.Ordinal);
    private readonly Dictionary<string, FrameworkElement> _panels = new(StringComparer.Ordinal);
    private bool _compact;

    /// <summary>
    /// Shows the label on the chosen tab only, and the glyph alone on the others, as the phones' tab rows
    /// do. Every tab then names itself in a tooltip and to a screen reader. For a strip with more tabs than
    /// a narrow column has room to label: a person's page in the left pane has five, and "Recommendations"
    /// alone is about 95 px.
    /// </summary>
    public bool Compact
    {
        get => _compact;
        set
        {
            _compact = value;
            foreach (var (key, button) in _buttons)
            {
                var name = _labels[key].Text;
                ToolTipService.SetToolTip(button, value ? name : null);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, name);
            }
            ShowLabels();
        }
    }

    /// <summary>
    /// Makes the strip as wide as the space it is given, with the tabs sharing that width. In compact mode the
    /// chosen tab takes the width of its label and the other tabs share the rest equally. For a strip that sits
    /// over a column of cards and lines up with their edges, as on a person's page in the left pane.
    /// </summary>
    public bool Fills
    {
        get => _grid is not null;
        set
        {
            if (!value || _grid is not null)
                return;

            _grid = new Grid();
            var buttons = _row.Children.OfType<Button>().ToList();
            _row.Children.Clear();
            for (var i = 0; i < buttons.Count; i++)
            {
                _grid.ColumnDefinitions.Add(new ColumnDefinition());
                buttons[i].HorizontalAlignment = HorizontalAlignment.Stretch;
                buttons[i].HorizontalContentAlignment = HorizontalAlignment.Center;
                Grid.SetColumn(buttons[i], i);
                _grid.Children.Add(buttons[i]);
            }
            Child = _grid;
            HorizontalAlignment = HorizontalAlignment.Stretch;
            SizeColumns();
        }
    }

    private Grid? _grid;

    /// <summary>The tabs in their order, in whichever panel holds them.</summary>
    private IEnumerable<Button> Tabs => ((Panel?)_grid ?? _row).Children.OfType<Button>();

    /// <summary>
    /// Gives each tab of a filling strip its column width: none for a hidden tab, the label's width for the
    /// chosen tab in compact mode, and an equal share of the rest for every other tab.
    /// </summary>
    private void SizeColumns()
    {
        if (_grid is null)
            return;

        foreach (var (key, button) in _buttons)
        {
            var column = _grid.ColumnDefinitions[Grid.GetColumn(button)];
            column.Width = button.Visibility != Visibility.Visible
                ? new GridLength(0)
                : _compact && string.Equals(key, Current, StringComparison.Ordinal)
                    ? GridLength.Auto
                    : new GridLength(1, GridUnitType.Star);
        }
    }

    /// <summary>In compact mode, the chosen tab's label is shown and the others' are not. The glyph keeps
    /// its place, so the strip grows only by the one label.</summary>
    private void ShowLabels()
    {
        foreach (var (key, label) in _labels)
        {
            var shown = !_compact || string.Equals(key, Current, StringComparison.Ordinal);
            label.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
            if (_buttons[key].Content is StackPanel content)
                content.Spacing = shown ? 8 : 0;
            _buttons[key].Padding = shown ? new Thickness(14, 0, 14, 0) : new Thickness(12, 0, 12, 0);
        }
        SizeColumns();
    }

    /// <summary>Which tab is up. Empty until the first <see cref="Select"/>.</summary>
    public string Current { get; private set; } = "";

    /// <summary>Raised after the shown panel has changed. Use it when a window has to do more than swap
    /// panels, such as loading a picture the first time its tab opens.</summary>
    public event Action<string>? SelectionChanged;

    public RailTabStrip(params Tab[] tabs)
    {
        ArgumentNullException.ThrowIfNull(tabs);

        Background = new SolidColorBrush(Color.FromArgb(0x22, 0x00, 0x00, 0x00));
        BorderBrush = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        // The tabs sit edge to edge, with no inset. A selected tab's wash then runs into the strip's
        // own border, and does not float inside it. The two end tabs round the strip's corners
        // themselves (see RoundEnds).
        Padding = new Thickness(0);
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;

        // Use the rail's own hover and pressed colours, so a tab lights up the same way as a rail
        // button.
        Resources["ButtonBackgroundPointerOver"] = new SolidColorBrush(Color.FromArgb(0x18, 0xFF, 0xFF, 0xFF));
        Resources["ButtonBackgroundPressed"] = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF));
        Resources["ButtonForegroundPointerOver"] = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));
        Resources["ButtonForegroundPressed"] = new SolidColorBrush(Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF));

        _row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 0 };
        foreach (var tab in tabs)
        {
            var button = Build(tab, out var label);
            var key = tab.Id;
            _labels[key] = label;
            button.Click += (_, _) => Select(key);
            _buttons[key] = button;
            _row.Children.Add(button);
        }
        Child = _row;
        RoundEnds();
    }

    private readonly StackPanel _row;

    /// <summary>The strip's own corner. The tabs on each end carry it. The other tabs have square
    /// corners, because the tabs touch, and an inner corner would cut a notch out of the neighbouring
    /// wash.</summary>
    private void RoundEnds()
    {
        const double r = 7;   // The strip's radius is 8, less its 1 px border

        var shown = Tabs
            .Where(b => b.Visibility == Visibility.Visible)
            .ToList();

        for (var i = 0; i < shown.Count; i++)
        {
            var first = i == 0;
            var last = i == shown.Count - 1;
            shown[i].CornerRadius = new CornerRadius(
                first ? r : 0, last ? r : 0, last ? r : 0, first ? r : 0);
        }
    }

    private static Button Build(Tab tab, out TextBlock label)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new FontIcon
        {
            Glyph = tab.Glyph,
            Style = DenseForm.Res<Style>("FaIcon"),
            FontSize = 13,
        });
        label = new TextBlock
        {
            Text = Loc.Get(tab.LabelKey),
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center,
        };
        content.Children.Add(label);

        return new Button
        {
            Content = content,
            Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)),
            BorderThickness = new Thickness(0),
            CornerRadius = new CornerRadius(0),   // Set on the end tabs by RoundEnds
            Height = 36,
            MinHeight = 36,
            MinWidth = 0,
            Padding = new Thickness(14, 0, 14, 0),
            Foreground = new SolidColorBrush(Color.FromArgb(0xCC, 0xFF, 0xFF, 0xFF)),
        };
    }

    /// <summary>Ties a panel to a tab. The strip shows exactly one of them from then on.</summary>
    public void Register(string key, FrameworkElement panel)
    {
        ArgumentNullException.ThrowIfNull(panel);
        _panels[key] = panel;
        panel.Visibility = string.Equals(key, Current, StringComparison.Ordinal)
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    /// <summary>Shows one tab and paints the strip for it. An unknown key is ignored, so a window that
    /// hides a tab does not need to check each call that names that tab.</summary>
    public void Select(string key)
    {
        if (!_buttons.ContainsKey(key))
            return;

        Current = key;
        foreach (var (name, button) in _buttons)
            SelectedSegment.Paint(button, string.Equals(name, key, StringComparison.Ordinal));
        foreach (var (name, panel) in _panels)
            panel.Visibility = string.Equals(name, key, StringComparison.Ordinal)
                ? Visibility.Visible
                : Visibility.Collapsed;
        if (_compact)
            ShowLabels();

        SelectionChanged?.Invoke(key);
    }

    /// <summary>Removes a tab from the strip, for a caller that has nothing to show under it.</summary>
    public void Hide(string key)
    {
        if (_buttons.TryGetValue(key, out var button))
            button.Visibility = Visibility.Collapsed;
        if (_panels.TryGetValue(key, out var panel))
            panel.Visibility = Visibility.Collapsed;

        // Hiding an end tab removes the corner it carried. RoundEnds moves the corner to the tab that
        // is now at the end.
        RoundEnds();
        SizeColumns();
    }
}
