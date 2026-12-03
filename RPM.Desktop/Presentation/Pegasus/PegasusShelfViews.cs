using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Library;
using RPM.Desktop.Presentation.Controls;
using RPM.Desktop.Presentation.Main.Genres;
using Windows.UI;

namespace RPM.Desktop.Presentation.Pegasus;

/// <summary>
/// The sizes every card on the artists screen binds to, written once for the whole screen (see
/// PegasusChrome.SizeArtists). Shared by every card, as the wall's <see cref="PegasusTileMetrics"/> is,
/// so a resize is one write and one notification per property rather than one per artist.
/// </summary>
[RpmBindable]
public sealed partial class PegasusFaceMetrics : INotifyPropertyChanged
{
    private double _edge = 168;
    private double _scale = 1;

    /// <summary>The photograph's side. The photograph is a circle of this diameter.</summary>
    public double Edge
    {
        get => _edge;
        set
        {
            if (Math.Abs(_edge - value) < 0.5)
                return;
            _edge = value;
            Raise(nameof(Edge), nameof(Round), nameof(InitialSize), nameof(HolderMargin), nameof(PhotoMargin));
        }
    }

    /// <summary>The scale that the text sizes below are multiplied by.</summary>
    public double Scale
    {
        get => _scale;
        set
        {
            if (value <= 0 || Math.Abs(_scale - value) < 0.001)
                return;
            _scale = value;
            Raise(nameof(Title), nameof(TitleBox));
        }
    }

    /// <summary>The corner that makes the photograph's frame a circle.</summary>
    public CornerRadius Round => new(_edge / 2);

    /// <summary>The letter drawn where there is no photograph: two fifths of the circle.</summary>
    public double InitialSize => _edge * 0.4;

    /// <summary>The margin of the photograph's holder. It gives the photograph room (see
    /// <see cref="FocusLift"/>).</summary>
    public Thickness HolderMargin => FocusLift.HolderMargin(_edge);

    /// <summary>The photograph's margin inside its holder.</summary>
    public Thickness PhotoMargin => FocusLift.PhotoMargin(_edge);

    /// <summary>The name, at the TV's couch size for a card's name (CARD_TITLE_TEXT, 17 before the
    /// scale), as on the album wall.</summary>
    public double Title => 17 * _scale;

    /// <summary>The height of the name's line. It is kept whether or not there is a name, so every row has
    /// the same height (see PegasusCardTemplate).</summary>
    public double TitleBox => 22 * _scale;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Raise(params string[] names)
    {
        foreach (var name in names)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}

/// <summary>How far an artist card's photograph has got. A failed request is not the same as a missing
/// photograph, so it is asked again on the next visit to the screen.</summary>
internal enum FaceState
{
    NotAsked,
    Asking,
    Shown,

    /// <summary>The catalogues answered with no photograph, or the act is the compilations shelf. The
    /// letter stands in for good.</summary>
    None,

    /// <summary>The request got no answer. It is asked again on the next visit.</summary>
    Failed,
}

/// <summary>
/// One act on the artists screen: the name, and the photograph once it has been fetched. No count of
/// records: the Android TV app leaves it out, and the act's page says it. The photograph is requested while
/// the card's row is realized (see PegasusChrome.PumpArtistFaces).
/// </summary>
[RpmBindable]
public sealed partial class PegasusArtistCard : INotifyPropertyChanged
{
    // Each property is init-only and has a default, not required. Uno's bindable metadata generator creates
    // an instance with no arguments to describe the type. A required member would stop it from doing that.
    public string Name { get; init; } = "";

    /// <summary>The first letter of the name, drawn where there is no photograph. Empty for the
    /// compilations shelf, which wears <see cref="Glyph"/> instead.</summary>
    public string Letter { get; init; } = "";

    /// <summary>The people glyph, for the compilations shelf. Empty for every act with a name.</summary>
    public string Glyph { get; init; } = "";

    public PegasusFaceMetrics Metrics { get; init; } = new();

    private ImageSource? _picture;

    public ImageSource? Picture
    {
        get => _picture;
        set
        {
            _picture = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Picture)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Bare)));
        }
    }

    /// <summary>Whether the card has no photograph, so its letter or glyph is drawn. The letter is taken away
    /// once the photograph is in, not left under it: a card that is not focused is dimmed by its opacity,
    /// which is applied to each layer on its own, and the letter showed through the photograph.</summary>
    public bool Bare => _picture is null;

    /// <summary>The act on the card.</summary>
    internal ArtistWallItem Act { get; init; } = new("", [], [], [], 0);

    /// <summary>The card's place in the list on screen. It puts the focus back on this card after its page is
    /// left.</summary>
    internal int Index { get; set; }

    /// <summary>One of the act's own records, by name. It tells two acts with the same name apart when the
    /// photograph is chosen. Null if none of the act's records has a name.</summary>
    internal string? FirstRecord { get; init; }

    internal FaceState Face { get; set; }

    /// <summary>The photograph's bytes. They are kept for lighting the room when the act's page opens.</summary>
    internal byte[]? PictureBytes { get; set; }

    /// <summary>
    /// Changes the photograph while the card is on screen. The photograph shown now is moved to the leaving
    /// layer, over the card, the new one is put under it, and the leaving layer fades out.
    /// </summary>
    /// <param name="picture">The new photograph, decoded. Null: the card shows its letter.</param>
    /// <remarks>A change that arrives during a fade is put on the card when the fade lands (see
    /// <see cref="Common.CrossFades{T}"/>), unless the card's row has scrolled away by then and given back
    /// its picture: the card then decodes its newest bytes when it comes back.</remarks>
    internal void Cross(ImageSource? picture)
    {
        if (_crossings.Start(picture))
            BeginCross(picture);
    }

    private readonly Common.CrossFades<ImageSource?> _crossings = new();

    private void BeginCross(ImageSource? picture)
    {
        LeavingPicture = _picture;
        LeavingFade.Set(1);
        Picture = picture;
        LeavingFade.To(0, TimeSpan.FromMilliseconds(Common.FullerAnswer.Ms), CrossLanded);
    }

    private void CrossLanded()
    {
        LeavingPicture = null;
        if (!_crossings.Landed(out var next))
            return;
        if (_picture is null)
            _crossings.Clear();
        else
            BeginCross(next);
    }

    private Common.Dissolve? _leavingFade;

    private Common.Dissolve LeavingFade =>
        _leavingFade ??= new Common.Dissolve(() => LeavingOpacity, value => LeavingOpacity = value, "pegasus artists");

    private ImageSource? _leavingPicture;

    /// <summary>The photograph the card showed before a new one, over it while it fades out. Null at all
    /// other times. See <see cref="Cross"/>.</summary>
    public ImageSource? LeavingPicture
    {
        get => _leavingPicture;
        private set
        {
            _leavingPicture = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LeavingPicture)));
        }
    }

    private double _leavingOpacity;

    /// <summary>The strength of the leaving photograph, written once per frame while it fades out.</summary>
    public double LeavingOpacity
    {
        get => _leavingOpacity;
        private set
        {
            _leavingOpacity = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LeavingOpacity)));
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>One row of the artists screen. Rows are used rather than a flow of cards, for the same reason as
/// the wall (see PegasusAlbumRow): the row is what the virtualizing repeater realizes and recycles.</summary>
[RpmBindable]
public sealed partial class PegasusArtistRow
{
    public Common.PegasusArtistCardList Cards { get; init; } = [];
}

/// <summary>The shape of a card's picture: a record's square sleeve or an act's round photograph.</summary>
internal enum CardShape
{
    Square,
    Round,
}

/// <summary>
/// The transparent room that every card has on each side. It is set in points before the scale, using home's
/// card padding. The remote's focus grows a card by a scale on its own element. The Skia head cuts that growth
/// off at the edge of the card's parent panel. Inside this room the picture and the words can grow without
/// reaching that edge. The rows are inset by this much less, and spaced by twice this much less, so the
/// pictures stand where they would stand without it.
/// </summary>
internal static class CardRoomAround
{
    public const double Points = 8;
}

/// <summary>
/// One card on a shelf of an artist's or a genre's page: a picture, a name, and a line under it. It can be a
/// record, an act, a song or a playlist. It is built in code at the collection's scale, like radio's row
/// cards. The page that builds it fetches the picture and hands it over (see <see cref="Show"/>).
/// </summary>
internal sealed class ShelfCard
{
    private readonly Border _frame;
    private readonly Image _art = new() { Stretch = Stretch.UniformToFill };
    private readonly TextBlock _stand;
    private readonly TextBlock _title;
    private readonly TextBlock? _line;
    private readonly ExplicitBadge? _badge;
    private readonly StackPanel _stack = new();
    private readonly CardShape _shape;

    /// <summary>The round photograph's holder, which gives it room on every side (see <see cref="FocusLift"/>).
    /// It is null on a square card.</summary>
    private readonly Grid? _holder;

    /// <param name="stand">What is drawn in the frame until a picture arrives. It stays for good where no
    /// picture is found: an act's first letter, or a glyph.</param>
    /// <param name="standFont">The font that <paramref name="stand"/> is drawn in.</param>
    /// <param name="press">What OK and a click do.</param>
    /// <param name="menu">Builds the card's menu for a held OK or the Menu key, such as a popular song's
    /// track menu. The card then stands in a RemoteLine (see <see cref="Root"/>). Null for a card with no
    /// menu, which stays a plain button.</param>
    public ShelfCard(
        string title, string? line, CardShape shape, bool isExplicit, string stand, FontFamily? standFont,
        Style plain, Action press, Func<MenuFlyout?>? menu = null)
    {
        _shape = shape;

        _stand = new TextBlock
        {
            Text = stand,
            Foreground = new SolidColorBrush(Color.FromArgb(0x8C, 0xFF, 0xFF, 0xFF)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
        };
        if (standFont is not null)
            _stand.FontFamily = standFont;

        var inside = new Grid();
        inside.Children.Add(_stand);
        inside.Children.Add(_art);
        _frame = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x22, 0xFF, 0xFF, 0xFF)),
            Child = inside,
        };

        _title = new TextBlock
        {
            Text = title,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };

        // The title and its explicit badge (E) are on one line, with the badge right after the last letter,
        // as in the rest of Pegasus.
        var titleRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = shape == CardShape.Round ? HorizontalAlignment.Center : HorizontalAlignment.Left,
        };
        titleRow.Children.Add(_title);
        if (isExplicit)
        {
            _badge = new ExplicitBadge
            {
                IsExplicit = true,
                VerticalAlignment = VerticalAlignment.Center,
                LetterBrush = new SolidColorBrush(Color.FromArgb(0xFF, 0x08, 0x08, 0x08)),
            };
            ToolTipService.SetToolTip(_badge, Strings.Loc.Get("Library_Explicit"));
            titleRow.Children.Add(_badge);
        }

        // A round card is an artist. Its photograph sits in a holder with room round it (see FocusLift).
        if (shape == CardShape.Round)
        {
            _holder = new Grid();
            _holder.Children.Add(_frame);
            _stack.Children.Add(_holder);
        }
        else
        {
            _stack.Children.Add(_frame);
        }
        _stack.Children.Add(titleRow);
        if (!string.IsNullOrWhiteSpace(line))
        {
            _line = new TextBlock
            {
                Text = line,
                Foreground = new SolidColorBrush(Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)),
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextAlignment = shape == CardShape.Round ? TextAlignment.Center : TextAlignment.Left,
            };
            _stack.Children.Add(_line);
        }

        _key = new Button
        {
            Style = plain,
            Content = _stack,
            VerticalAlignment = VerticalAlignment.Top,
        };
        _key.Click += (_, _) => press();
        AutomationProperties.SetName(_key, title);

        // A card for the remote's focus, whatever its shape: it grows by 8% and the cards round it dim (see
        // FocusLift), as the TV's cards do.
        FocusLift.SetPart(_key, LiftPart.Card);
        Root = menu is null ? _key : RemoteLine.Around(_key, press, menu);
    }

    /// <summary>The card's button: what the mouse presses, and what the remote stands on where the card has
    /// no menu.</summary>
    private readonly Button _key;

    /// <summary>What goes in the shelf and takes the remote's focus: the button itself, or the line around it
    /// for a card with a menu.</summary>
    public Control Root { get; }

    /// <summary>The picture's side in points, as last sized. The page decodes the picture at this size.</summary>
    public double Edge { get; private set; }

    /// <summary>The card's width and its writing.</summary>
    public void Size(double width, double scale)
    {
        Edge = width;
        _frame.Width = _frame.Height = width;
        _frame.CornerRadius = _shape == CardShape.Round ? new CornerRadius(width / 2) : new CornerRadius(6 * scale);
        _stack.Width = width;
        _stack.Spacing = 7 * scale;
        _key.Padding = new Thickness(CardRoomAround.Points * scale);
        // A round card uses a square corner, as it did for the photograph zoom an act's card had before the
        // TV's grow (see FocusLift). The line around a card with a menu takes the same corner.
        _key.CornerRadius = _holder is null ? new CornerRadius(8 * scale) : new CornerRadius(0);
        Root.CornerRadius = _key.CornerRadius;
        if (_holder is not null)
        {
            _holder.Margin = FocusLift.HolderMargin(width);
            _frame.Margin = FocusLift.PhotoMargin(width);
        }

        _stand.FontSize = width * 0.36;
        // The TV's couch sizes for a card's two lines and its E (CARD_TITLE_TEXT, CARD_LINE_TEXT), as on
        // the album wall, up from 14 and 12.
        _title.FontSize = 17 * scale;
        if (_line is not null)
            _line.FontSize = 15 * scale;

        var badge = 16 * scale;
        if (_badge is not null)
        {
            _badge.Width = _badge.Height = badge;
            _badge.Margin = new Thickness(5 * scale, 0, 0, 0);
        }

        // A horizontal stack measures its children with no width limit. So the title's width is capped here,
        // or it would never be trimmed.
        _title.MaxWidth = Math.Max(0, width - (_badge is null ? 0 : badge + (5 * scale)));
    }

    /// <summary>The picture the frame shows, and which ask for it is the newest. An act's card is asked again
    /// when the act is chosen again from the whole artwork answer.</summary>
    internal Common.ShownPicture Shown { get; } = new();

    /// <summary>Puts the picture in the frame, over the stand-in. A frame that shows a picture already fades
    /// from it to this one (see <see cref="Common.PictureCross"/>).</summary>
    /// <param name="fade">Whether the picture fades in (<see cref="Common.PictureFade"/>), as a playlist
    /// folder's cover does. Every other picture is put in at once.</param>
    public void Show(ImageSource picture, bool fade = false)
    {
        _stand.Visibility = Visibility.Collapsed;
        if (_art.Source is not null && !fade)
        {
            Common.PictureCross.Image(_art, picture);
            return;
        }

        _art.Source = picture;
        if (fade)
            Common.PictureFade.In(_art);
    }
}

/// <summary>
/// One genre as Pegasus draws it, as the Android TV app does: a 16 by 9 card with the genre's photograph
/// (<see cref="GenrePhotos"/>, the desktop genres wall's own) under a veil of the genre's colour, and its
/// wordmark across it (<see cref="GenreWordmarks.Lettering(GenreWordmark, GenreAccent, GenreFlush, int, int)"/>).
/// A genre with no photograph has its colour as a still room instead (<see cref="GenreWordmarks.Room"/>), as
/// radio's row cards have a room with the station's mark on it. Nothing is written under the card: the card
/// already spells the genre out, and how many records it holds is on its page.
/// </summary>
internal sealed class GenreCard
{
    private readonly Grid _art = new();
    private readonly Image _lettering = new()
    {
        Stretch = Stretch.Fill,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
        IsHitTestVisible = false,
    };

    /// <summary>The name in plain text, for a genre that the wordmark table has no drawing for ("Other").</summary>
    private readonly TextBlock? _plainName;

    private readonly GenreWordmark? _mark;
    private readonly GenreAccent _accent;

    /// <summary>The photograph, between the colour under it and the veil over it. Null for a genre with no
    /// photograph, whose card is the room.</summary>
    private readonly Image? _photo;

    /// <summary>The colour under the photograph, which is all that shows until it is decoded and which holds
    /// the picture, and the same colour over it at <see cref="PhotoVeil"/>.</summary>
    private readonly Border? _under, _veil;

    /// <summary>The photograph's file, read once. The picture is decoded again from it when the card
    /// grows.</summary>
    private byte[]? _photoBytes;

    /// <summary>The pixel height the photograph was last decoded at, and whether a decode is under way.</summary>
    private int _photoEdge;
    private bool _photoAsking;

    /// <summary>The pixel box the lettering was last drawn at. A resize that does not change it does not draw
    /// the lettering again.</summary>
    private (int W, int H) _drawnAt;

    /// <summary>How much of the genre's colour lies over its photograph: enough that a white wordmark reads on
    /// any part of the picture. The Android TV app's figure.</summary>
    private const double PhotoVeil = 0.55;

    /// <param name="open">What OK and a click do. It is given the card, so the caller knows where the focus
    /// comes back to.</param>
    public GenreCard(GenreWallItem genre, Style plain, Action<GenreCard> open)
    {
        Genre = genre;
        _mark = GenreWordmarks.For(genre.Name);

        // A genre that is not in the table has no colour. In that case the room uses the app's blue.
        _accent = _mark is { } mark ? GenreAccent.Of(mark) : new GenreAccent(default, GenreFinish.Frost);
        var palette = GenreWordmarks.Room(_accent);
        Room.Palette = palette;

        if (GenrePhotos.For(genre.Name) is not null)
        {
            // The room's darkest tone under the picture and over it, so the white wordmark reads. A pale genre
            // (House, Classical), whose wordmark is dark, takes the room's light tone instead.
            var pale = _mark is not null && GenreWordmarks.InkOn(_accent) != Microsoft.UI.Colors.White;
            var shade = Opaque(pale ? palette.Tint : palette.Ground);
            // The colour is the frame, and its rounded corner clips the picture and the veil inside it, as a
            // shelf card's frame clips its sleeve.
            _photo = new Image { Stretch = Stretch.UniformToFill, IsHitTestVisible = false };
            _veil = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * PhotoVeil), shade.R, shade.G, shade.B)),
                IsHitTestVisible = false,
            };
            var inside = new Grid();
            inside.Children.Add(_photo);
            inside.Children.Add(_veil);
            _under = new Border { Background = new SolidColorBrush(shade), Child = inside, IsHitTestVisible = false };
            _art.Children.Add(_under);
        }
        else
        {
            _art.Children.Add(Room);
        }

        if (_mark is not null)
        {
            _art.Children.Add(_lettering);
        }
        else
        {
            _plainName = new TextBlock
            {
                Text = genre.Name,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold,
                Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            _art.Children.Add(_plainName);
        }

        Root = new Button
        {
            Style = plain,
            Content = _art,
            VerticalAlignment = VerticalAlignment.Top,
        };
        Root.Click += (_, _) => open(this);
        AutomationProperties.SetName(Root, genre.Name);
        FocusLift.SetPart(Root, LiftPart.Card);   // grows and dims as a card (see FocusLift)
    }

    public Button Root { get; }

    public GenreWallItem Genre { get; }

    /// <summary>A still room, drawn once in the genre's colours, for a genre with no photograph. Forty
    /// drifting rooms on one screen would cost the drawing thread several milliseconds a frame each (see
    /// CardRoom). On a card with a photograph it is not in the tree, and draws nothing whatever
    /// <see cref="CardRoom.Shown"/> says.</summary>
    public CardRoom Room { get; } = new() { Drift = false, Fewest = 32 };

    /// <summary>
    /// The card's width. The card is 16 by 9. The lettering is sized so that every name's letters stand the
    /// same height on every card. That size is the one at which the widest name in the whole table fills four
    /// fifths of the card (the genres wall's rule, see GenreTile.NameBoxHeight). The photograph is decoded at
    /// the card's height the first time, and again when the card grows.
    /// </summary>
    /// <param name="rasterScale">Physical pixels per point. The lettering and the photograph are drawn at
    /// this density.</param>
    public void Size(double width, double scale, double rasterScale)
    {
        var height = width * 9 / 16;
        _art.Width = width;
        _art.Height = height;

        var corner = new CornerRadius(10 * scale);
        Root.CornerRadius = corner;
        Root.Padding = new Thickness(CardRoomAround.Points * scale);
        Room.CornerRadius = corner;
        if (_under is not null)
            _under.CornerRadius = corner;
        if (_photo is not null)
        {
            var edge = (int)Math.Ceiling(height * rasterScale);
            if (edge > _photoEdge && !_photoAsking)
                ShowPhotoAsync(edge);
        }
        if (_plainName is not null)
        {
            _plainName.FontSize = height * 0.22;
            _plainName.MaxWidth = width * 0.85;
        }

        if (_mark is not { } mark)
            return;

        var letters = width * 0.8 / GenreWordmarks.WidestName;
        var boxHeight = letters / mark.Base;
        var boxWidth = boxHeight * mark.Aspect;
        _lettering.Width = boxWidth;
        _lettering.Height = boxHeight;

        var pixels = ((int)Math.Round(boxWidth * rasterScale), (int)Math.Round(boxHeight * rasterScale));
        if (pixels == _drawnAt)
            return;
        _drawnAt = pixels;
        _lettering.Source = GenreWordmarks.Lettering(mark, _accent, GenreFlush.Left, pixels.Item1, pixels.Item2);
    }

    /// <summary>Reads the photograph (a file the app ships, no network) and decodes it with its short side at
    /// <paramref name="edge"/> pixels. A photograph that cannot be read gives the card its room instead.</summary>
    private async void ShowPhotoAsync(int edge)
    {
        if (_photo is null)
            return;
        _photoAsking = true;
        try
        {
            _photoBytes ??= await GenrePhotos.BytesAsync(Genre.Name, CancellationToken.None);
            if (_photoBytes is not { Length: > 0 } bytes)
            {
                ShowRoomInstead();
                return;
            }

            var picture = await RemoteImage.DecodeAsync(bytes, edge);
            _photo.Source = picture;
            _photoEdge = edge;
        }
        catch (Exception ex)
        {
            RPM.Core.Diagnostics.Faults.Note("pegasus", "a genre card's photograph", ex);
            ShowRoomInstead();
        }
        finally
        {
            _photoAsking = false;
        }
    }

    /// <summary>The photograph's file is not there (an install whose assets were pruned) or is not a picture:
    /// the card is drawn as a genre with no photograph is.</summary>
    private void ShowRoomInstead()
    {
        if (_photo is null || _art.Children.Contains(Room))
            return;
        _photoEdge = int.MaxValue;   // asked once; a resize does not read the file again
        _art.Children.Remove(_under);
        _art.Children.Insert(0, Room);
    }

    /// <summary>A room colour (0 to 1 a channel) as a colour to paint with.</summary>
    private static Color Opaque(System.Numerics.Vector3 colour) => Color.FromArgb(
        0xFF,
        (byte)Math.Round(Math.Clamp(colour.X, 0, 1) * 255),
        (byte)Math.Round(Math.Clamp(colour.Y, 0, 1) * 255),
        (byte)Math.Round(Math.Clamp(colour.Z, 0, 1) * 255));
}

/// <summary>
/// One shelf on a page: a heading, and a row of cards under it that scrolls sideways. The remote moves along
/// the row with Left and Right, and RemoteScroll keeps the focused card in view.
/// </summary>
internal sealed class ShelfRow
{
    private readonly TextBlock _heading;
    private readonly ScrollViewer _scroll;

    public ShelfRow(string heading)
    {
        _heading = new TextBlock
        {
            Text = heading,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF)),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _scroll = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            BringIntoViewOnFocusChange = false,
            Content = Cards,
        };
        Root.Children.Add(_heading);
        Root.Children.Add(_scroll);
    }

    public StackPanel Root { get; } = new();

    /// <summary>What the cards stand in.</summary>
    public StackPanel Cards { get; } = new() { Orientation = Orientation.Horizontal };

    /// <summary>
    /// The heading at radio's heading size and spacing (22 before the scale, 30 above it and 12 below it),
    /// and the gap between cards.
    /// </summary>
    /// <param name="bleed">How far the page is inset from the screen's sides. The row's scroller reaches out by
    /// that much on both sides, and the cards are padded back in by the same amount. So the cards line up with
    /// the heading, scroll under the screen's edge, and the focused card's grow is not cut off at the inset. The
    /// padding is set on the cards' panel, not on the scroller. A scroller clips at its content's bounds, and
    /// the grow is a scale on the card that reaches past them.</param>
    public void Size(double scale, double bleed)
    {
        var room = CardRoomAround.Points * scale;
        _heading.FontSize = 22 * scale;
        _heading.Margin = new Thickness(0, 30 * scale, 0, 12 * scale - room);
        Cards.Spacing = (22 * scale) - (2 * room);

        var lift = 6 * scale;
        _scroll.Margin = new Thickness(-bleed, -lift, -bleed, -lift);
        Cards.Padding = new Thickness(bleed - room, lift, bleed - room, lift);
    }
}

/// <summary>Where a card stands on its page: the index of its row among the page's own children, top first,
/// and its place along the row.</summary>
internal readonly record struct CardPlace(int Row, int Column);

/// <summary>
/// The pictures for one page's cards, fetched a few at a time. They start in the order the cards stand on the
/// page: the top row first, then along each row. This holds whatever order the cards were added in. UI thread
/// only.
///
/// <para><b>By place, not by arrival.</b> A row filled after the page is built (a genre's popular songs and
/// generated lists, read from the collection afterwards) stands above rows queued at build time. If the
/// pictures were started in order of arrival, they would wait behind every record further down. For example,
/// with 281 rock albums on Windows, the popular songs stayed grey for nine seconds after the page opened. The
/// place is required of every caller, so no card can be queued without saying where it is.</para>
///
/// <para><see cref="Clear"/> drops the jobs that have not started. The jobs already running finish. Each one
/// checks after its awaits whether the page it was fetching for is still up, so a picture for a page that was
/// left lands nowhere. A job that throws is recorded in the faults log, and the next job starts.</para>
/// </summary>
internal sealed class PictureQueue(int atOnce)
{
    private readonly PriorityQueue<Func<Task>, (int Row, int Column, long Added)> _waiting = new();
    private int _running;
    private long _added;

    /// <summary>Queues one card's picture. It starts after every card that stands above it, and after the cards
    /// before it in its row. It starts before every card after it. Cards at the same place start in the order
    /// they were added.</summary>
    public void Add(CardPlace place, Func<Task> job)
    {
        _waiting.Enqueue(job, (place.Row, place.Column, _added++));
        Pump();
    }

    public void Clear() => _waiting.Clear();

    private void Pump()
    {
        while (_running < atOnce && _waiting.Count > 0)
            Start(_waiting.Dequeue());
    }

    private async void Start(Func<Task> job)
    {
        _running++;
        try
        {
            await job();
        }
        catch (Exception ex)
        {
            RPM.Core.Diagnostics.Faults.Note("pegasus", "a card's picture", ex);
        }
        finally
        {
            _running--;
            Pump();
        }
    }
}
