using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Cloud;
using RPM.Core.Library;
using RPM.Core.Models;
using RPM.Desktop.Services.Art;
using RPM.Desktop.Services.Shell;
using SkiaSharp;
using Windows.Foundation;
using Windows.UI;

namespace RPM.Desktop.Presentation.Pegasus;

/// <summary>
/// The album wall as a carousel, the other way to show it, chosen in the settings (Album view: Grid or
/// Carousel, see <see cref="ApplyAlbumView"/>). The Android TV app's AlbumCarousel.kt is the model, figure for
/// figure.
///
/// <para><b>What it shows.</b> The covers stand along an arc on a black ground under a soft light, on a curved
/// floor: the one in front faces the reader and is the largest, and the rest are turned toward it and tilted
/// along the arc as it falls away to both sides (see <see cref="AlbumCarouselView"/>, which draws them). Under
/// the arc a card names the record in front: its title, its artist, and its year, track count, length and
/// format. It never ends: after the last record comes the first again.</para>
///
/// <para><b>The keys.</b> The remote's one stop is an empty box over the front cover (<see cref="_carouselKey"/>),
/// marked as a zoomed card so the host draws no glow round it: the front cover at full light, among covers at
/// home's card light, is what shows where the remote is.</para>
/// <list type="bullet">
/// <item>Left and Right move it one record, over <see cref="TickSeconds"/>; a press while it moves adds a step to
/// where it is going. A held key turns it at an even <see cref="HoldRate"/> records a second, reached in
/// <see cref="HoldRampSeconds"/>, and letting go glides it to rest on the next record at the speed it had (see
/// <see cref="CarouselTurn"/>). A step per key repeat would start each step from standing, so the arc would fall
/// further and further behind the key, and then race through the gap when the key came up.</item>
/// <item>OK opens the record in front (see PegasusChrome.Record); Back from it comes back to the same record,
/// which is kept for as long as the wall's records are. A held OK, the Menu key or Down opens the record's
/// menu: Play, then the record page's own entries (see <see cref="RecordMenuOf(PegasusAlbumCard)"/>).</item>
/// <item>Up opens the letter wheel where the wall is sorted by album or by artist name, or a wheel of decades
/// where it is sorted by date (see <see cref="AlbumLetters"/>). Left and Right turn it, and OK or Down jumps the
/// covers to the first record of the stop in front, by the shorter way round. Up from the wheel goes on to the
/// sort key, and Back closes it. Where the order has no wheel, Up goes to the sort key.</item>
/// </list>
///
/// <para><b>The pictures.</b> The covers within <see cref="Ahead"/> records of where the carousel is going are
/// read and decoded at the front cover's size, nearest first, so a cover coming round is drawn whole on its
/// first frame; one that falls out of reach is let go. The wall's own tiles are much smaller than the front
/// cover, so their pictures are not used.</para>
///
/// <para>The mouse works too: the wheel turns it a record a notch, a press on the front cover opens it, and a
/// press on another cover turns that cover to the front.</para>
///
/// <para><b>The playlists too.</b> With the carousel chosen, the playlists screen turns the same way, through
/// the lists and folders where it stands (see <see cref="PlaylistsRingChanged"/>). The two screens share one
/// driver: where it stands, the turn and the covers read. Each screen has its own picture, card and stops in
/// its own host (see <see cref="CarouselParts"/>), and <see cref="SeatCarousel"/> points the driver at the
/// screen in front. On the playlists there is no letter wheel and no menu, and the card has no line of facts:
/// OK opens the list's page, or opens the folder in place, and Back goes up again.</para>
///
/// <para><b>And the artists.</b> The artists list turns the same way through its acts as searched and ordered
/// (see <see cref="ArtistsRingChanged"/>), each a round photograph, or the act's initial while it has none.
/// The card names the act, and OK opens the artist's page. In name order Up opens the wheel of the ladder's
/// letters. The sort key, the heart and the search narrow and order it as they do the list.</para>
/// </summary>
public sealed partial class PegasusChrome
{
    /// <summary>How long one step takes: a slow tick (the TV's TICK_MS).</summary>
    private const double TickSeconds = 0.52;

    /// <summary>How fast a held key turns the carousel, in records a second, and how long it takes to reach
    /// that from standing.</summary>
    private const double HoldRate = 7;
    private const double HoldRampSeconds = 0.35;

    /// <summary>How far past where it stands a let-go turn runs on, in seconds at the speed it had, before the
    /// record it rests on.</summary>
    private const double RunOutSeconds = 0.12;

    /// <summary>How many records to each side of the front one have their covers read ahead: those on show and
    /// eight more.</summary>
    private const int Ahead = AlbumCarouselView.Slots + 8;

    /// <summary>How many covers are read at once.</summary>
    private const int CoversAtOnce = 3;

    /// <summary>How long the front record must stay in front before its tracks are read for the card's line
    /// of facts. A held key passes seven records a second, and none of those is read.</summary>
    private static readonly TimeSpan FactsSettle = TimeSpan.FromMilliseconds(180);

    /// <summary>One screen's carousel: its host, the picture, the card under the arc and the remote's two
    /// stops. Built once for each screen that shows one (see <see cref="SeatCarousel"/>).</summary>
    private sealed record CarouselParts(
        Grid Host, AlbumCarouselView View, Border Card, StackPanel CardLines, TextBlock Title, TextBlock Artist,
        TextBlock Facts, RemoteLine Stop, FrameworkElement StopBox, RemoteLine LettersStop, FrameworkElement LettersStopBox);

    private CarouselParts? _wallCarousel;
    private CarouselParts? _playlistsCarousel;
    private CarouselParts? _artistsCarousel;

    /// <summary>The screens a carousel stands on.</summary>
    private enum CarouselRing { Wall, Playlists, Artists }

    /// <summary>Which screen's carousel the driver turns. The fields below are that screen's parts.</summary>
    private CarouselRing _ring;

    private bool _ringIsWall => _ring == CarouselRing.Wall;
    private bool _ringIsPlaylists => _ring == CarouselRing.Playlists;
    private bool _ringIsArtists => _ring == CarouselRing.Artists;

    /// <summary>The act last in front on the artists' carousel, by <see cref="RingKey"/>, and the wheel's
    /// letters there: the ladder's.</summary>
    private string? _artistsFrontKey;
    private IReadOnlyList<WallLetter> _artistLetters = [];

    private Grid _carouselHost = null!;
    private AlbumCarouselView? _carouselView;
    private RemoteLine? _carouselKey;
    private FrameworkElement? _carouselKeyBox;
    private RemoteLine? _lettersKey;
    private FrameworkElement? _lettersKeyBox;
    private Border? _carouselCard;
    private StackPanel? _carouselCardLines;
    private TextBlock? _carouselTitle;
    private TextBlock? _carouselArtist;
    private TextBlock? _carouselFacts;

    /// <summary>Whether the settings ask for the carousel (see <see cref="ApplyAlbumView"/>).</summary>
    private bool _carouselOn;

    /// <summary>Whether a carousel is the screen in front now.</summary>
    private bool CarouselInFront => _carouselOn && RingCount > 0 && _ring switch
    {
        CarouselRing.Playlists => PlaylistsInFront,
        CarouselRing.Artists => ArtistsInFront,
        _ => WallInFront,
    };

    /// <summary>Whether the playlists screen is in front.</summary>
    private bool PlaylistsInFront => LibraryUp && !RecordUp && _collection == CollectionScreen.Playlists;

    // ── what it turns through ──

    /// <summary>The lists and folders where the playlists screen stands, in the order of its shelves, and
    /// that place, by <see cref="_playlistsAt"/>.</summary>
    private List<PlaylistsCard> _playlistRing = [];
    private string? _playlistRingWhere;

    /// <summary>The list or folder last in front on the playlists screen, by <see cref="RingKeyOf"/>.</summary>
    private string? _playlistsFrontKey;

    /// <summary>How many things the carousel seated turns through.</summary>
    private int RingCount => _ring switch
    {
        CarouselRing.Playlists => _playlistRing.Count,
        CarouselRing.Artists => _artistsShown.Count,
        _ => _wallCards.Count,
    };

    /// <summary>What the thing at an endless place is known by: a record's folder, or a list's or folder's
    /// own key. Its cover is kept under it.</summary>
    private string RingKey(int slot)
    {
        var at = AlbumLetters.Wrap(slot, RingCount);
        return _ring switch
        {
            CarouselRing.Playlists => RingKeyOf(_playlistRing[at]),
            CarouselRing.Artists => "act:" + _artistsShown[at].Name,
            _ => _wallCards[at].Folder,
        };
    }

    private static string RingKeyOf(PlaylistsCard card) => card switch
    {
        FolderCard folder => "folder:" + folder.Place,
        ListCard { Door: ListCoverDoor.Generated generated } => "generated:" + generated.Id,
        ListCard { Door: ListCoverDoor.Kept kept } => "list:" + kept.NodeId.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ListCard list => "named:" + list.Entry.Name,
        _ => "",
    };

    /// <summary>The letters of the wheel on the carousel seated. The playlists have none.</summary>
    private IReadOnlyList<WallLetter> RingLetters => _ring switch
    {
        CarouselRing.Wall => _letters,
        CarouselRing.Artists => _artistLetters,
        _ => [],
    };

    /// <summary>What stands in for a missing picture at an endless place: an act's initial on the artists'
    /// carousel, nothing elsewhere.</summary>
    private string? RingStandIn(int slot) =>
        _ringIsArtists && _artistsShown.Count > 0 ? _artistsShown[AlbumLetters.Wrap(slot, _artistsShown.Count)].Letter : null;

    // ── where it stands ──

    /// <summary>Where the carousel stands, in records, counted without end, and the record it is going to:
    /// the presses so far, which a press during a move adds to.</summary>
    private double _carouselAt;
    private int _carouselGoing;

    /// <summary>The move under way: from where, to where, how far through it (0 to 1, and 1 when there is
    /// none), how long it takes, and whether it slows evenly (a let-go turn) or eases as a step does.</summary>
    private double _turnFrom;
    private double _turnTo;
    private double _turnT = 1;
    private double _turnSeconds = TickSeconds;
    private bool _turnSlowsEvenly;

    /// <summary>The carousel's speed in records a second over the last frame, which a hold starts from.</summary>
    private double _carouselSpeed;

    /// <summary>The way a held key turns it (-1 or 1), and the speed it has reached; 0 while no key is held
    /// down past its first press.</summary>
    private int _holdWay;
    private double _holdSpeed;

    /// <summary>The way of the Left or Right that is down on the carousel, from its first press until it
    /// comes up; 0 while none is. A press of the same way before the key came up is that key's repeat,
    /// whatever the platform says: on the Skia head a held key's repeats do not carry the repeat flag.</summary>
    private int _carouselKeyDown;

    /// <summary>When the last press or repeat of that key came, and how long the key may stay silent before it
    /// is taken as let go. A release that never reaches the view (the window lost the keyboard while the key
    /// was down) must not leave the carousel turning; the keyboard repeats far more often than this.</summary>
    private long _carouselKeyAt;
    private const int KeySilentMs = 600;

    // ── the letter wheel ──

    private IReadOnlyList<WallLetter> _letters = [];

    /// <summary>Whether the letter wheel is open.</summary>
    public bool CarouselLettersOpen { get; private set; }

    private double _lettersAt;
    private int _lettersGoing;
    private double _lettersFrom;
    private double _lettersT = 1;

    // ── the pictures and the facts ──

    /// <summary>The covers decoded at <see cref="_carouselCoverEdge"/>, by folder, and the reads in flight.
    /// A folder whose read found nothing is held as null, so it is not asked again.</summary>
    private readonly Dictionary<string, SKImage?> _carouselCovers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, CancellationTokenSource> _carouselReads = new(StringComparer.OrdinalIgnoreCase);
    private int _carouselCoverEdge;
    private string? _carouselCoversRoot;

    /// <summary>The front record's tracks once read, for the card's line of facts, and which folder they are
    /// of.</summary>
    private RecordRead? _frontRead;
    private string? _frontReadFolder;
    private int _frontReadAsk;
    private DispatcherQueueTimer? _factsTimer;

    /// <summary>The record, list or folder the card under the arc names now, so it is written only when that
    /// changes.</summary>
    private object? _cardShown;

    // ── the view: grid or carousel ──

    /// <summary>
    /// Puts the wall in the view and the order the settings ask for: the grid or the carousel (Album view),
    /// and the default order, which is also the one the sort key last chose (see
    /// <see cref="SavedLibraryOrdering"/>). Read whenever the wall comes up, and after a change made in the
    /// settings panel while the wall is behind it, so the wall never shows a view the settings no longer say.
    /// </summary>
    private void ApplyAlbumView()
    {
        var carousel = App.Services.GetRequiredService<SettingsService>().PegasusAlbumCarousel;
        var changed = carousel != _carouselOn;

        // A screen comes up with its search shut (see PegasusChrome.WallFind), except the screen the search
        // is open on, coming back from a page opened from its card. A field holding words typed for the other
        // view is emptied.
        if (changed || !(_findOpen && _collection == FindScreen))
            CloseWallFind(giveFocus: false);
        if (changed && !string.IsNullOrEmpty(LibrarySearch.Text))
            LibrarySearch.Text = "";
        if (changed && !string.IsNullOrEmpty(ArtistsSearch.Text))
            ArtistsSearch.Text = "";

        if (changed)
        {
            _carouselOn = carousel;
            if (!carousel)
                CloseCarouselLetters();
        }

        if (carousel)
        {
            SeatCarousel(_collection switch
            {
                CollectionScreen.Playlists => CarouselRing.Playlists,
                CollectionScreen.Artists => CarouselRing.Artists,
                _ => CarouselRing.Wall,
            });
        }

        // The grid's scroller is out of the tree while the carousel is shown: collapsed, its repeater realizes
        // nothing, and it is seated again when it comes back (see LibraryScroll_SizeChanged). The playlists'
        // shelves are hidden in the same way, and their covers are read only while they show.
        LibraryScreen.Visibility = carousel ? Visibility.Collapsed : Visibility.Visible;
        LibraryBottomFade.Visibility = carousel ? Visibility.Collapsed : Visibility.Visible;
        PlaylistsScroll.Visibility = carousel ? Visibility.Collapsed : Visibility.Visible;
        ArtistsScroll.Visibility = carousel ? Visibility.Collapsed : Visibility.Visible;
        ArtistsLadderHost.Visibility = !carousel && _ladderLetters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (changed && !carousel && _playlistShelves.Count > 0)
            QueuePlaylistCovers();
        ShowCarouselHost();
        ShapeLibraryBack();

        var ordering = SavedLibraryOrdering();
        if (ordering != _libraryOrdering)
        {
            _libraryOrdering = ordering;
            if (_libraryRows.Count > 0)
                RefillLibrary();
        }

        if (carousel)
        {
            SizeCarousel();
            SyncCarouselView();
        }
    }

    /// <summary>Hands the picture what it draws from: the wall's size, where it stands and the letters; then
    /// asks for the covers around the front and writes the card under the arc.</summary>
    private void SyncCarouselView()
    {
        if (_carouselView is null)
            return;

        _carouselView.Count = RingCount;
        _carouselView.Position = _carouselAt;
        _carouselView.Letters = [.. RingLetters.Select(l => l.Letter)];
        AskCarouselCovers();
        FrontChanged();
        _carouselView.Redraw();
    }

    /// <summary>Each screen's carousel is in the tree while it is the view chosen and the screen has
    /// something to turn through; otherwise the screen's line saying it is empty shows in its place.</summary>
    private void ShowCarouselHost()
    {
        CarouselHost.Visibility = _carouselOn && _wallCards.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PlaylistsCarouselHost.Visibility = _carouselOn && _playlistRing.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ArtistsCarouselHost.Visibility = _carouselOn && _artistsShown.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>
    /// Points the driver at one screen's carousel, building that one on first use. Where the others stood
    /// is kept by key, so each comes back on what was in front of it.
    /// </summary>
    private void SeatCarousel(CarouselRing ring)
    {
        if (_carouselView is not null && _ring == ring)
            return;

        CloseCarouselLetters();
        StopCarouselTurn();
        _ring = ring;
        var parts = ring switch
        {
            CarouselRing.Playlists => _playlistsCarousel ??= BuildCarousel(PlaylistsCarouselHost, withFacts: false, withLine: true, round: false),
            CarouselRing.Artists => _artistsCarousel ??= BuildCarousel(ArtistsCarouselHost, withFacts: false, withLine: false, round: true),
            _ => _wallCarousel ??= BuildCarousel(CarouselHost, withFacts: true, withLine: true, round: false),
        };

        _carouselHost = parts.Host;
        _carouselView = parts.View;
        _carouselCard = parts.Card;
        _carouselCardLines = parts.CardLines;
        _carouselTitle = parts.Title;
        _carouselArtist = parts.Artist;
        _carouselFacts = parts.Facts;
        (_carouselKey, _carouselKeyBox) = (parts.Stop, parts.StopBox);
        (_lettersKey, _lettersKeyBox) = (parts.LettersStop, parts.LettersStopBox);

        // The covers in hand are the other screen's.
        ForgetCarouselCovers();
        PlaceRingFront(ring switch
        {
            CarouselRing.Playlists => _playlistsFrontKey,
            CarouselRing.Artists => _artistsFrontKey,
            _ => _carouselFrontFolder,
        });
    }

    /// <summary>The carousel stands on the thing with this key, or on the first where it is gone.</summary>
    private void PlaceRingFront(string? key)
    {
        var at = -1;
        for (var i = 0; key is not null && i < RingCount; i++)
        {
            if (string.Equals(RingKey(i), key, StringComparison.OrdinalIgnoreCase))
            {
                at = i;
                break;
            }
        }
        _carouselAt = _carouselGoing = Math.Max(at, 0);
        _cardShown = null;
    }

    /// <summary>Builds one screen's carousel into its host: the picture, the ground the mouse presses on, the
    /// card under the arc, and the remote's two stops.</summary>
    /// <param name="withLine">Whether the card has its second line.</param>
    /// <param name="withFacts">Whether the card has its third line, the record's facts.</param>
    /// <param name="round">Whether the pictures are round: an act's photograph.</param>
    private CarouselParts BuildCarousel(Grid host, bool withFacts, bool withLine, bool round)
    {
        var view = new AlbumCarouselView { Round = round };
        view.CoverAt = slot => ReferenceEquals(view, _carouselView) ? CarouselCoverAt(slot) : null;
        view.StandInAt = slot => ReferenceEquals(view, _carouselView) ? RingStandIn(slot) : null;
        host.Children.Add(view);

        // A canvas takes no pointer on either head (see SkiaSurface), so a transparent ground over it does.
        var ground = new Border { Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)) };
        ground.Tapped += CarouselGround_Tapped;
        ground.PointerWheelChanged += CarouselGround_PointerWheelChanged;
        host.Children.Add(ground);

        var title = CardLine(FontWeights.SemiBold, Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
        var artist = CardLine(FontWeights.Normal, Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF));
        var facts = CardLine(FontWeights.Normal, Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF));
        facts.Visibility = withFacts ? Visibility.Visible : Visibility.Collapsed;
        artist.Visibility = withLine ? Visibility.Visible : Visibility.Collapsed;
        var lines = new StackPanel { Children = { title, artist, facts } };

        // The app's pale glass: #1FFFFFFF with a #26FFFFFF edge.
        var card = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(0x1F, 0xFF, 0xFF, 0xFF)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x26, 0xFF, 0xFF, 0xFF)),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,
            Child = lines,
        };
        host.Children.Add(card);

        var (key, keyBox) = CarouselStop(
            press: OpenFrontRecord,
            menu: FrontRecordMenu);
        var (lettersKey, lettersKeyBox) = CarouselStop(
            press: JumpToLetter,
            menu: null);
        lettersKey.IsTabStop = false;   // a stop only while the wheel is open
        lettersKey.LostFocus += (_, _) =>
        {
            // The focus going anywhere else (the sort key, a press of the mouse) closes the wheel, as on the TV.
            if (CarouselLettersOpen && !ReferenceEquals(FocusedWithin(host), lettersKey))
                CloseCarouselLetters();
        };
        host.Children.Add(key);
        host.Children.Add(lettersKey);

        return new CarouselParts(host, view, card, lines, title, artist, facts, key, keyBox, lettersKey, lettersKeyBox);

        static TextBlock CardLine(Windows.UI.Text.FontWeight weight, Color ink) => new()
        {
            FontWeight = weight,
            Foreground = new SolidColorBrush(ink),
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            MaxLines = 1,
        };
    }

    /// <summary>
    /// One of the remote's two stops on the carousel: an empty box laid over the front cover or the front
    /// letter tile. Marked as a stop that draws its own focus (see FocusLift), so the host neither grows nor
    /// dims it: the front cover itself is what shows the focus, at full brightness among the dimmed covers
    /// round it, as on the TV. Left and Right on it turn the carousel or the wheel (see
    /// <see cref="CarouselTurn"/>), not the line.
    /// </summary>
    private static (RemoteLine Key, FrameworkElement Box) CarouselStop(Action press, Func<MenuFlyout?>? menu)
    {
        var photo = new Border { Background = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0)) };
        var key = new RemoteLine(photo, press, menu, turn: null)
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            IsHitTestVisible = false,   // the ground under it takes the mouse
        };
        FocusLift.SetPart(key, LiftPart.Own);
        return (key, key);
    }

    /// <summary>The carousel's figures at the host's size and the collection's text scale: the stops over the
    /// front cover and tile, and the card under the arc (the TV's sizes: a 26 title, a 19 artist and a 17 line,
    /// on a card 520 to 900 of the TV's pixels wide, 110 under the front cover's foot).</summary>
    private void SizeCarousel()
    {
        if (_carouselView is null || _carouselCard is null || _carouselCardLines is null
            || _carouselKeyBox is null || _lettersKeyBox is null)
            return;

        var size = new Size(_carouselHost.ActualWidth, _carouselHost.ActualHeight);
        if (size.Width <= 0 || size.Height <= 0)
            return;

        var scale = QueueScale;
        var px = size.Height / 1080;
        _carouselView.Sizing = scale;

        Place(_carouselKeyBox, AlbumCarouselView.FrontRect(size));
        Place(_lettersKeyBox, AlbumCarouselView.FrontLetterRect(size));

        var front = AlbumCarouselView.FrontRect(size);
        _carouselCard.Margin = new Thickness(0, front.Bottom + (110 * px), 0, 0);
        _carouselCard.MinWidth = 520 * px;
        _carouselCard.MaxWidth = Math.Min(900 * px, size.Width - 32);
        _carouselCard.CornerRadius = new CornerRadius(12 * px);
        _carouselCard.Padding = new Thickness(32 * px, 16 * px, 32 * px, 16 * px);
        _carouselCardLines.Spacing = 4 * px;
        if (_carouselTitle is not null)
            _carouselTitle.FontSize = 26 * scale;
        if (_carouselArtist is not null)
            _carouselArtist.FontSize = 19 * scale;
        if (_carouselFacts is not null)
            _carouselFacts.FontSize = 17 * scale;

        // The covers are wanted at the front cover's size on the display, in steps, so a small drag of the
        // window's edge does not read every cover again.
        var raster = XamlRoot?.RasterizationScale ?? 1;
        var edge = (int)Math.Ceiling(AlbumCarouselView.CoverEdge(size) * raster / EdgeQuantum) * EdgeQuantum;
        if (edge != _carouselCoverEdge)
        {
            _carouselCoverEdge = edge;
            ForgetCarouselCovers();
            AskCarouselCovers();
        }

        _carouselView.Redraw();

        static void Place(FrameworkElement box, Rect at)
        {
            box.Margin = new Thickness(at.X, at.Y, 0, 0);
            box.Width = at.Width;
            box.Height = at.Height;
        }
    }

    private void CarouselHost_SizeChanged(object sender, SizeChangedEventArgs e) => SizeCarousel();

    /// <summary>
    /// The wall was filled again (a new collection, a search, an order, the heart, a read of the collection
    /// after it changed): the record that was in front stays in front where the wall still holds it, as the
    /// TV keeps its front record for as long as the wall is, and otherwise the carousel starts at the wall's
    /// first record. The letters are the new order's.
    /// </summary>
    private void CarouselWallChanged()
    {
        _letters = AlbumLetters.For(
            _wallCards, _libraryOrdering, c => new AlbumFacts(c.Name, c.Under ?? "", c.AddedAt, c.Year, c.Plays));
        _frontRead = null;
        _frontReadFolder = null;
        ShowCarouselHost();

        // Another screen's carousel is seated: the wall's front record is found again when the wall comes
        // back (see SeatCarousel), and the covers in hand are that screen's.
        if (!_ringIsWall)
            return;

        CloseCarouselLetters();
        StopCarouselTurn();
        PlaceRingFront(_carouselFrontFolder);

        var root = Library.ShelfRoot ?? "";
        if (!string.Equals(root, _carouselCoversRoot, StringComparison.OrdinalIgnoreCase))
        {
            _carouselCoversRoot = root;
            ForgetCarouselCovers();
        }

        if (_carouselOn)
            SyncCarouselView();
    }

    /// <summary>
    /// The playlists screen was built again where it stands (see <see cref="FillPlaylists"/>): the carousel
    /// turns through its lists and folders, every shelf in order. A read of the same place keeps the one in
    /// front; a folder opened starts on its first; Back out of a folder stands on the folder that was left.
    /// </summary>
    /// <param name="focusKey">The folder that was left, by <see cref="FolderCard.Place"/>, or null.</param>
    private void PlaylistsRingChanged(IReadOnlyList<PlaylistsShelf> here, string? focusKey)
    {
        var where = string.Join("\u0003", _playlistsAt);
        var front = focusKey is not null ? "folder:" + focusKey
            : where == _playlistRingWhere ? _playlistsFrontKey
            : null;
        _playlistRingWhere = where;
        _playlistRing = [.. here.SelectMany(s => s.Cards).Where(c => c is FolderCard or ListCard)];
        _playlistsFrontKey = front;
        ShowCarouselHost();

        if (!_ringIsPlaylists || _carouselView is null)
            return;
        StopCarouselTurn();
        PlaceRingFront(front);
        if (_carouselOn)
            SyncCarouselView();
    }

    /// <summary>
    /// The artists list was searched or ordered again (see RefillArtists): the carousel turns through the
    /// acts as now shown, the one in front staying in front while it is still shown, and the wheel holds the
    /// ladder's letters (none outside name order).
    /// </summary>
    private void ArtistsRingChanged()
    {
        _artistLetters = [.. _ladderLetters.Select(l => new WallLetter(l.Letter.ToString(), l.First))];
        ShowCarouselHost();
        if (!_ringIsArtists || _carouselView is null)
            return;
        CloseCarouselLetters();
        StopCarouselTurn();
        PlaceRingFront(_artistsFrontKey);
        if (_carouselOn)
            SyncCarouselView();
    }

    // ── a frame ──

    /// <summary>One frame: the move under way, the hold, the letter wheel turning, and the card under the arc
    /// when another record has come to the front. Nothing at all while the carousel stands still.</summary>
    private void TickCarousel(double dt)
    {
        if (_carouselView is null || !_carouselOn)
            return;

        var was = _carouselAt;
        var moved = false;

        if (_holdWay != 0 && Environment.TickCount64 - _carouselKeyAt > KeySilentMs)
            CarouselKeyUp();

        if (_holdWay != 0)
        {
            _holdSpeed = Math.Min(_holdSpeed + (HoldRate / HoldRampSeconds * dt), HoldRate);
            _carouselAt += _holdWay * _holdSpeed * dt;

            // The record coming to the front, so its cover is asked for ahead, as on a press.
            var next = _holdWay > 0 ? (int)Math.Ceiling(_carouselAt) : (int)Math.Floor(_carouselAt);
            if (next != _carouselGoing)
            {
                _carouselGoing = next;
                AskCarouselCovers();
            }
            moved = true;
        }
        else if (_turnT < 1)
        {
            _turnT = Math.Min(1, _turnT + (dt / _turnSeconds));
            var eased = _turnSlowsEvenly ? EvenSlowing(_turnT) : PaneGlide.EaseAt(_turnT);
            _carouselAt = _turnFrom + ((_turnTo - _turnFrom) * eased);
            moved = true;
        }

        _carouselSpeed = dt > 0 ? (_carouselAt - was) / dt : 0;

        if (_lettersT < 1)
        {
            _lettersT = Math.Min(1, _lettersT + (dt / TickSeconds));
            _lettersAt = _lettersFrom + ((_lettersGoing - _lettersFrom) * PaneGlide.EaseAt(_lettersT));
            moved = true;
        }

        if (!moved)
        {
            SayCarouselPace();
            return;
        }

        CountCarouselFrame();
        _carouselView.Position = _carouselAt;
        _carouselView.LettersAt = _lettersAt;
        _carouselView.Redraw();
        FrontChanged();
    }

    // ── the pace, for the diagnostic ring ──

    /// <summary>The frames of the move under way: how many, when it started and when the last one came, the
    /// longest wait between two, and the time the UI thread spent drawing them.</summary>
    private int _paceFrames;
    private long _paceStarted;
    private long _paceLast;
    private double _paceWorstGapMs;
    private double _paceDrawMs;

    /// <summary>One frame of a move. The time the carousel took to draw is read from the frame before, which
    /// is the last one drawn.</summary>
    private void CountCarouselFrame()
    {
        var now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_paceFrames == 0)
            _paceStarted = now;
        else
        {
            _paceWorstGapMs = Math.Max(_paceWorstGapMs, System.Diagnostics.Stopwatch.GetElapsedTime(_paceLast, now).TotalMilliseconds);
            _paceDrawMs += _carouselView?.LastFrameMs ?? 0;
        }
        _paceLast = now;
        _paceFrames++;
    }

    /// <summary>A move has ended: one line on the ring with its frame rate, its longest gap and the average
    /// drawing time, so a slow carousel can be measured in a Release build.</summary>
    private void SayCarouselPace()
    {
        if (_paceFrames == 0)
            return;
        var seconds = System.Diagnostics.Stopwatch.GetElapsedTime(_paceStarted, _paceLast).TotalSeconds;
        if (_paceFrames > 2 && seconds > 0)
        {
            RPM.Core.Diagnostics.Scope.Said("window",
                $"album carousel: turn of {_paceFrames} frames in {seconds:0.00} s, {(_paceFrames - 1) / seconds:0} fps, "
                + $"longest gap {_paceWorstGapMs:0} ms, drawing {_paceDrawMs / (_paceFrames - 1):0.0} ms a frame");
        }
        _paceFrames = 0;
        _paceWorstGapMs = 0;
        _paceDrawMs = 0;
    }

    /// <summary>Slows evenly to a stop: the curve's slope starts at 2 and falls in a straight line to 0. A
    /// let-go turn starts at the speed the hold had, so it takes twice the distance over that speed.</summary>
    private static double EvenSlowing(double t) => 1 - ((1 - t) * (1 - t));

    // ── the keys ──

    /// <summary>One step toward <paramref name="by"/> records on: from where it stands, to where the steps so
    /// far were going and one further.</summary>
    private void StepCarousel(int by)
    {
        _holdWay = 0;
        _carouselGoing += by;
        StartTurn(_carouselGoing, TickSeconds, slowsEvenly: false);
        AskCarouselCovers();
    }

    private void StartTurn(double to, double seconds, bool slowsEvenly)
    {
        _turnFrom = _carouselAt;
        _turnTo = to;
        _turnT = 0;
        _turnSeconds = Math.Max(0.001, seconds);
        _turnSlowsEvenly = slowsEvenly;
    }

    private void StopCarouselTurn()
    {
        _holdWay = 0;
        _turnT = 1;
        _carouselKeyDown = 0;
    }

    /// <summary>A held key: one turn at an even speed, from the speed it is already moving at. The key's
    /// repeats only keep it going.</summary>
    private void HoldCarousel(int way)
    {
        if (_holdWay == way)
            return;
        _holdWay = way;
        _holdSpeed = Math.Abs(_carouselSpeed);
        _turnT = 1;
    }

    /// <summary>The held key came up: on to the next record past a short run-out, slowing evenly from the speed
    /// it was turning at.</summary>
    private void ReleaseCarousel()
    {
        if (_holdWay == 0)
            return;
        var way = _holdWay;
        _holdWay = 0;

        var speed = Math.Max(_holdSpeed, 1);
        var from = _carouselAt;
        _carouselGoing = way > 0
            ? (int)Math.Ceiling(from + (speed * RunOutSeconds))
            : (int)Math.Floor(from - (speed * RunOutSeconds));

        // An ease that slows evenly starts at twice its mean speed, so it takes twice the distance over the speed.
        StartTurn(_carouselGoing, 2 * Math.Abs(_carouselGoing - from) / speed, slowsEvenly: true);
        AskCarouselCovers();
    }

    /// <summary>
    /// Left or Right on one of the carousel's stops (see PegasusChrome.Adjust); null for anything else. On the
    /// covers the first press steps one record and the repeats hold the turn (a press of the same way before
    /// its key came up counts as a repeat). On the letter wheel every press and repeat steps one letter, as on
    /// the TV.
    /// </summary>
    private KeyTurn? CarouselTurn(object? focused, int way, bool repeat)
    {
        if (focused is null)
            return null;

        if (ReferenceEquals(focused, _lettersKey))
        {
            if (CarouselLettersOpen)
                TurnLetters(way);
            return KeyTurn.Turned;
        }

        if (!ReferenceEquals(focused, _carouselKey))
            return null;

        var now = Environment.TickCount64;
        var held = _carouselKeyDown == way && now - _carouselKeyAt <= KeySilentMs;
        _carouselKeyAt = now;
        if (repeat || held)
        {
            _carouselKeyDown = way;
            HoldCarousel(way);
        }
        else
        {
            _carouselKeyDown = way;
            StepCarousel(way);
        }
        return KeyTurn.Turned;
    }

    /// <summary>Left or Right came up (see PegasusChrome.AdjustDone): a held turn glides to rest.</summary>
    private void CarouselKeyUp()
    {
        _carouselKeyDown = 0;
        ReleaseCarousel();
    }

    /// <summary>
    /// Up and Down on the carousel, and Down from the tools above it (see PegasusChrome.NextFocus): the rule
    /// in the class summary. <paramref name="next"/> is where the search by layout would go, kept for every
    /// other move.
    /// </summary>
    private Control? AcrossCarousel(FrameworkElement from, FocusNavigationDirection direction, Control? next)
    {
        if (_carouselKey is null || _lettersKey is null)
            return next;

        // The search over the carousel keeps the remote in its field and rows.
        if (AcrossWallFind(from, direction) is { } found)
            return found;

        if (ReferenceEquals(from, _carouselKey))
        {
            switch (direction)
            {
                case FocusNavigationDirection.Up when RingLetters.Count > 0:
                    OpenCarouselLetters();
                    return _lettersKey;
                case FocusNavigationDirection.Up or FocusNavigationDirection.Down when _ringIsPlaylists:
                    return _carouselKey;   // no wheel, no tools and no menu on the playlists
                case FocusNavigationDirection.Up:
                    return CanTakeFocus(RingSortKey) ? RingSortKey : next;
                case FocusNavigationDirection.Down:
                    OpenFrontMenuByKey();
                    return _carouselKey;   // the focus stays; the menu takes it as it opens
                default:
                    return next;
            }
        }

        if (ReferenceEquals(from, _lettersKey))
        {
            switch (direction)
            {
                case FocusNavigationDirection.Down:
                    JumpToLetter();
                    return _carouselKey;
                case FocusNavigationDirection.Up:
                    CloseCarouselLetters();
                    return CanTakeFocus(RingSortKey) ? RingSortKey : next;
                default:
                    return next;
            }
        }

        // Down from the search, the sort key or the heart: the covers, whatever lies under the key pressed.
        if (direction == FocusNavigationDirection.Down && (Inside(from, LibraryTools) || Inside(from, ArtistsTools)))
            return _carouselKey;

        return next;
    }

    /// <summary>The sort key over the carousel seated: the wall's or the artists list's.</summary>
    private Control RingSortKey => _ringIsArtists ? ArtistsSortButton : LibrarySortButton;

    /// <summary>Where the focus belongs on the carousel: its stop over the front cover, once the wall has
    /// records.</summary>
    private Control? CarouselFocusTarget() =>
        _carouselKey is not null && RingCount > 0 ? _carouselKey : null;

    // ── the record in front ──

    /// <summary>The wall's record in front; null on the playlists.</summary>
    private PegasusAlbumCard? FrontCard() =>
        !_ringIsWall || _wallCards.Count == 0 ? null : _wallCards[AlbumLetters.Wrap((int)Math.Round(_carouselAt), _wallCards.Count)];

    /// <summary>The folder of the record last in front, so a wall filled again keeps it in front (see
    /// <see cref="CarouselWallChanged"/>).</summary>
    private string? _carouselFrontFolder;

    /// <summary>The record that OK opens and the menu is about: the one the carousel is going to, which is the
    /// one in front once it stands.</summary>
    private PegasusAlbumCard? GoingCard() =>
        !_ringIsWall || _wallCards.Count == 0 ? null : _wallCards[AlbumLetters.Wrap(_carouselGoing, _wallCards.Count)];

    /// <summary>OK on the front cover (or a press on it): its page, as a press on a tile of the grid opens
    /// it. On the playlists: a list's page, or a folder opened in place.</summary>
    private void OpenFrontRecord()
    {
        if (_ringIsArtists)
        {
            // The act's page, with the front cover's stop as the place the focus comes back to.
            if (_artistsShown.Count > 0)
                OpenArtistPage(_artistsShown[AlbumLetters.Wrap(_carouselGoing, _artistsShown.Count)].Act, _carouselKey);
            return;
        }

        if (_ringIsPlaylists)
        {
            switch (_playlistRing.Count == 0 ? null : _playlistRing[AlbumLetters.Wrap(_carouselGoing, _playlistRing.Count)])
            {
                case FolderCard folder:
                    OpenPlaylistFolder(folder.Place);
                    break;
                case ListCard list:
                    ShowListRecordAsync(list.Entry);
                    break;
            }
            return;
        }

        if (GoingCard() is { } card)
            ShowRecordAsync(card);
    }

    /// <summary>Writes the card under the arc when another record has come to the front, and starts the wait
    /// before its tracks are read. On the playlists the card names the list or folder and says what it
    /// is.</summary>
    private void FrontChanged()
    {
        if (_ringIsArtists)
        {
            if (_artistsShown.Count == 0)
                return;
            var act = _artistsShown[AlbumLetters.Wrap((int)Math.Round(_carouselAt), _artistsShown.Count)];
            if (ReferenceEquals(act, _cardShown))
                return;
            _cardShown = act;
            _artistsFrontKey = "act:" + act.Name;
            if (_carouselTitle is not null)
                _carouselTitle.Text = act.Name;
            return;
        }

        if (_ringIsPlaylists)
        {
            if (_playlistRing.Count == 0)
                return;
            var item = _playlistRing[AlbumLetters.Wrap((int)Math.Round(_carouselAt), _playlistRing.Count)];
            if (ReferenceEquals(item, _cardShown))
                return;
            _cardShown = item;
            _playlistsFrontKey = RingKeyOf(item);
            var (name, line) = item switch
            {
                FolderCard folder => (folder.Name, Strings.Loc.Get("Playlists_RowFolder")),
                ListCard list => (list.Entry.Name, list.Line),
                _ => ("", ""),
            };
            if (_carouselTitle is not null)
                _carouselTitle.Text = name;
            if (_carouselArtist is not null)
                _carouselArtist.Text = line;
            return;
        }

        if (FrontCard() is not { } card || ReferenceEquals(card, _cardShown))
            return;
        _cardShown = card;
        _carouselFrontFolder = card.Folder;

        if (_carouselTitle is not null)
            _carouselTitle.Text = card.Name;
        if (_carouselArtist is not null)
            _carouselArtist.Text = card.Under ?? "";
        if (_carouselFacts is not null)
            _carouselFacts.Text = string.Equals(_frontReadFolder, card.Folder, StringComparison.OrdinalIgnoreCase)
                                  && _frontRead is { } read
                ? FactsOf(read)
                : "";

        _factsTimer ??= CreateFactsTimer();
        _factsTimer.Stop();
        _factsTimer.Start();
    }

    private DispatcherQueueTimer CreateFactsTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = FactsSettle;
        timer.IsRepeating = false;
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            ReadFrontAsync();
        };
        return timer;
    }

    /// <summary>Reads the front record's tracks, for the card's line of facts. Dropped if
    /// another record has come to the front meanwhile.</summary>
    private async void ReadFrontAsync()
    {
        if (FrontCard() is not { } card)
            return;
        if (string.Equals(_frontReadFolder, card.Folder, StringComparison.OrdinalIgnoreCase) && _frontRead is not null)
            return;

        var ask = ++_frontReadAsk;
        var read = await ReadRecordAsync(card.Folder);
        if (ask != _frontReadAsk || read is null)
            return;

        _frontRead = read;
        _frontReadFolder = card.Folder;
        if (ReferenceEquals(FrontCard(), card) && _carouselFacts is not null)
            _carouselFacts.Text = FactsOf(read);
    }

    /// <summary>The card's third line: the year most of the tracks give, the count, the length and what the
    /// files are, as the record's page writes them (see PegasusChrome.Record).</summary>
    private static string FactsOf(RecordRead read)
    {
        var rows = read.Rows;
        if (rows.Count == 0)
            return "";

        var parts = new List<string>(6);
        if (RecordYear(rows) is { } year)
            parts.Add(year.ToString(System.Globalization.CultureInfo.CurrentCulture));
        parts.Add(string.Format(Strings.Loc.Get("Rpm_Album_Tracks"), rows.Count));
        parts.Add(Duration(rows.Sum(t => t.DurationSeconds)));
        var first = rows[0];
        parts.AddRange(RPM.Core.Metadata.AudioFormat.Describe(
            first.Extension, first.Channels, first.CodecDescription,
            first.BitsPerSample, first.SampleRate, first.BitrateKbps));
        return string.Join("  ·  ", parts);
    }

    /// <summary>
    /// The front record's menu for a held OK or the Menu key (see RemoteLine): the record's menu away from its
    /// page, the one a held OK opens on a card of the grid (see <see cref="RecordMenuOf(PegasusAlbumCard)"/>).
    /// It opens at once; its songs are read when an entry needs them.
    /// </summary>
    private MenuFlyout? FrontRecordMenu() => GoingCard() is { } card ? FrontMenu(card) : null;

    /// <summary>Down on the covers: the front record's menu, opened under the front cover.</summary>
    private void OpenFrontMenuByKey()
    {
        if (GoingCard() is not { } card || _carouselKey is not { } key)
            return;

        // After the focus has been given back to the stop (see AcrossCarousel), so the menu takes it last.
        var menu = FrontMenu(card);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (CarouselInFront && !CarouselLettersOpen)
                ShowMenu(menu, key);
        });
    }

    private MenuFlyout FrontMenu(PegasusAlbumCard card)
    {
        var menu = RecordMenuOf(card);
        menu.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom;
        return menu;
    }

    // ── the letter wheel ──

    /// <summary>Up on the covers: the wheel opens on the stop of the record in front.</summary>
    private void OpenCarouselLetters()
    {
        if (_carouselView is null || _lettersKey is null || RingLetters.Count == 0 || RingCount == 0)
            return;

        string letter;
        if (_ringIsArtists)
            letter = _artistsShown[AlbumLetters.Wrap(_carouselGoing, _artistsShown.Count)].Act.Initial.ToString();
        else if (GoingCard() is { } front)
            letter = AlbumLetters.Of(new AlbumFacts(front.Name, front.Under ?? "", front.AddedAt, front.Year, front.Plays),
                                     _libraryOrdering);
        else
            return;

        StopCarouselTurn();
        var at = Math.Max(0, RingLetters.ToList().FindIndex(l => l.Letter == letter));
        _lettersGoing = at;
        _lettersAt = _lettersFrom = at;
        _lettersT = 1;

        CarouselLettersOpen = true;
        _lettersKey.IsTabStop = true;
        if (_carouselCard is not null)
            _carouselCard.Visibility = Visibility.Collapsed;   // under the blur on the TV; gone here

        _carouselView.LettersOpen = true;
        _carouselView.LettersAt = at;
        _carouselView.Redraw();
        RPM.Core.Diagnostics.Scope.Said("window", $"album carousel: letters opened on {letter}");
    }

    /// <summary>Closes the letter wheel, leaving the covers where they are. True if it was open. Back while it
    /// is open comes here (see PegasusPlayer.TakeBack), and the focus goes back to the covers.</summary>
    public bool CloseCarouselLetters()
    {
        if (!CarouselLettersOpen)
            return false;

        CarouselLettersOpen = false;
        if (_lettersKey is not null)
        {
            var hadFocus = ReferenceEquals(FocusedWithin(_carouselHost), _lettersKey);
            _lettersKey.IsTabStop = false;
            if (hadFocus && _carouselKey is not null)
                RemoteSearch.Give(_carouselKey);
        }
        if (_carouselCard is not null)
            _carouselCard.Visibility = Visibility.Visible;
        if (_carouselView is not null)
        {
            _carouselView.LettersOpen = false;
            _carouselView.Redraw();
        }
        return true;
    }

    private void TurnLetters(int by)
    {
        _lettersGoing += by;
        _lettersFrom = _lettersAt;
        _lettersT = 0;
    }

    /// <summary>OK or Down on the wheel: the covers jump, without a slide, to the first record of the stop in
    /// front, by the shorter way round, and the wheel closes.</summary>
    private void JumpToLetter()
    {
        var letters = RingLetters;
        if (!CarouselLettersOpen || letters.Count == 0 || RingCount == 0)
            return;

        var first = letters[AlbumLetters.Wrap(_lettersGoing, letters.Count)].First;
        StopCarouselTurn();
        _carouselGoing += AlbumLetters.ShorterWay(_carouselGoing, first, RingCount);
        _carouselAt = _carouselGoing;
        if (_carouselView is not null)
            _carouselView.Position = _carouselAt;
        AskCarouselCovers();
        CloseCarouselLetters();
        FrontChanged();
    }

    // ── the mouse ──

    /// <summary>A press: on the front cover it opens the record, on another cover it turns that one to the
    /// front, and anywhere while the letters are open it closes them.</summary>
    private void CarouselGround_Tapped(object sender, TappedRoutedEventArgs e)
    {
        e.Handled = true;
        if (CloseCarouselLetters())
            return;
        if (_findOpen)
        {
            CloseWallFind(giveFocus: true);
            return;
        }

        var size = new Size(_carouselHost.ActualWidth, _carouselHost.ActualHeight);
        var at = e.GetPosition(_carouselHost);
        if (AlbumCarouselView.FrontRect(size).Contains(at))
        {
            OpenFrontRecord();
            return;
        }

        var slot = AlbumCarouselView.SlotAt(size, at.X);
        if (slot != 0)
            StepCarousel(slot);
    }

    /// <summary>The mouse wheel: a record a notch, the letters while they are open.</summary>
    private void CarouselGround_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        e.Handled = true;
        var delta = e.GetCurrentPoint(_carouselHost).Properties.MouseWheelDelta;
        if (delta == 0 || _findOpen)
            return;
        var way = delta > 0 ? -1 : 1;
        if (CarouselLettersOpen)
            TurnLetters(way);
        else
            StepCarousel(way);
    }

    // ── the pictures ──

    /// <summary>The decoded cover of the thing at an endless place, or null while it is not in.</summary>
    private SKImage? CarouselCoverAt(int slot) =>
        RingCount == 0 ? null : _carouselCovers.GetValueOrDefault(RingKey(slot));

    /// <summary>
    /// The covers within <see cref="Ahead"/> records of where the carousel is going, nearest first: the ones not
    /// in hand are read, <see cref="CoversAtOnce"/> at a time, and the ones that fell out of reach are let go, a
    /// read still in flight for one cancelled.
    /// </summary>
    private void AskCarouselCovers()
    {
        if (!_carouselOn || _carouselCoverEdge <= 0 || RingCount == 0)
            return;

        var count = RingCount;
        var wanted = new List<(string Key, int Slot)>((Ahead * 2) + 1);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var d = 0; d <= Ahead && seen.Count < count; d++)
        {
            foreach (var slot in d == 0 ? new[] { _carouselGoing } : new[] { _carouselGoing + d, _carouselGoing - d })
            {
                var key = RingKey(slot);
                if (seen.Add(key))
                    wanted.Add((key, slot));
            }
        }

        foreach (var folder in _carouselReads.Keys.Where(f => !seen.Contains(f)).ToList())
        {
            _carouselReads[folder].Cancel();
            _carouselReads.Remove(folder);
        }
        foreach (var folder in _carouselCovers.Keys.Where(f => !seen.Contains(f)).ToList())
        {
            _carouselCovers[folder]?.Dispose();
            _carouselCovers.Remove(folder);
        }

        foreach (var (key, slot) in wanted)
        {
            if (_carouselReads.Count >= CoversAtOnce)
                break;
            if (_carouselCovers.ContainsKey(key) || _carouselReads.ContainsKey(key))
                continue;
            ReadCarouselCoverAsync(key, CoverReadAt(slot, _carouselCoverEdge), _carouselCoverEdge);
        }
    }

    /// <summary>
    /// How the cover of the thing at an endless place is read: a record's from its folder, on a worker; a
    /// list's or a folder's through the doors its card on the shelves draws through (see
    /// <see cref="QueuePlaylistCovers"/>).
    /// </summary>
    private Func<CancellationToken, Task<byte[]?>> CoverReadAt(int slot, int edge)
    {
        if (_ringIsArtists)
        {
            var act = _artistsShown[AlbumLetters.Wrap(slot, _artistsShown.Count)];
            return _ => ActFaceBytesAsync(act);
        }

        if (_ringIsWall)
        {
            var folder = _wallCards[AlbumLetters.Wrap(slot, _wallCards.Count)].Folder;
            return stop => Task.Run(async () =>
                (await AlbumCovers.LoadForSquareAsync(folder, stop, edge)).Answers(out var bytes, out _) ? bytes : null, stop);
        }

        return _playlistRing[AlbumLetters.Wrap(slot, _playlistRing.Count)] switch
        {
            FolderCard folder => _ => FolderCoverAsync(folder),
            ListCard { Door: ListCoverDoor.Generated g } => stop => GeneratedCover.SquareAsync(g.Id, stop),
            ListCard { Door: ListCoverDoor.Kept k } => async stop =>
                (await PlaylistCovers.MadeAsync(k.NodeId, k.Name, k.Cover, k.Shelf, stop)).Answers(out var drawn, out _)
                    ? drawn.Cover
                    : null,
            _ => _ => Task.FromResult<byte[]?>(null),
        };
    }

    /// <summary>
    /// An act's photograph for the carousel: the bytes the list already holds, or chosen and cut as the list
    /// does (see LoadArtistFaceAsync). Null where the act has none, as the compilations shelf never does.
    /// </summary>
    private async Task<byte[]?> ActFaceBytesAsync(PegasusArtistCard act)
    {
        if (act.Face == FaceState.None)
            return null;
        if (act.PictureBytes is { Length: > 0 } held)
            return held;
        if (_artistFaces.TryGet(act.Name, out var kept))
            return kept;

        try
        {
            if (!(await ArtistPortraits.SquareAsync(act.Name, act.FirstRecord)).Answers(out var url, out _) || url is null)
                return null;
            return (await ArtistPortraits.PictureAsync(url)).Answers(out var portrait, out _) ? portrait?.Thumb : null;
        }
        catch (Exception ex)
        {
            // Both answer through Asked and are not expected to throw; the act keeps its initial.
            RPM.Core.Diagnostics.Faults.Note("pegasus", "an artist's photograph on the carousel", ex);
            return null;
        }
    }

    /// <summary>One cover, read at <paramref name="edge"/> pixels and decoded off the drawing thread, cut square
    /// from its middle. Lands only if it is still wanted at that size; then the next one is asked for.</summary>
    private async void ReadCarouselCoverAsync(string key, Func<CancellationToken, Task<byte[]?>> read, int edge)
    {
        var stop = new CancellationTokenSource();
        _carouselReads[key] = stop;
        SKImage? image = null;
        try
        {
            var bytes = await read(stop.Token);
            stop.Token.ThrowIfCancellationRequested();
            image = bytes is { Length: > 0 }
                ? await Task.Run(() => DecodeSquare(bytes, edge), stop.Token)
                : null;
        }
        catch (OperationCanceledException)
        {
            image?.Dispose();
            return;
        }
        catch
        {
            // Not a picture the decoder knows: the record keeps its plain ground.
        }

        if (stop.IsCancellationRequested || edge != _carouselCoverEdge
            || !_carouselReads.TryGetValue(key, out var mine) || !ReferenceEquals(mine, stop))
        {
            image?.Dispose();
            return;
        }

        _carouselReads.Remove(key);
        _carouselCovers[key] = image;
        _carouselView?.Redraw();
        AskCarouselCovers();
    }

    /// <summary>A picture's square middle at <paramref name="edge"/> pixels at most, ready to draw.</summary>
    private static SKImage? DecodeSquare(byte[] bytes, int edge)
    {
        using var source = SKBitmap.Decode(bytes);
        if (source is null || source.Width <= 0 || source.Height <= 0)
            return null;

        var side = Math.Min(source.Width, source.Height);
        var to = Math.Min(side, edge);
        var info = new SKImageInfo(to, to, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var square = new SKBitmap(info);
        using (var canvas = new SKCanvas(square))
        {
            var from = SKRect.Create((source.Width - side) / 2f, (source.Height - side) / 2f, side, side);
            source.SetImmutable();   // so the picture below shares its pixels rather than copying them
            using var image = SKImage.FromBitmap(source);
            canvas.DrawImage(image, from, SKRect.Create(to, to), ArtScaler.SamplingFor(side, to));
        }
        square.SetImmutable();
        return SKImage.FromBitmap(square);
    }

    private void ForgetCarouselCovers()
    {
        foreach (var stop in _carouselReads.Values)
            stop.Cancel();
        _carouselReads.Clear();
        foreach (var image in _carouselCovers.Values)
            image?.Dispose();
        _carouselCovers.Clear();
    }
}
