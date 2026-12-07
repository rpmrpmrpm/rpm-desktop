using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Library;
using RPM.Core.Metadata.Providers;
using RPM.Desktop.Services.Art;
using Windows.Foundation;
using Windows.System;

namespace RPM.Desktop.Presentation.Pegasus;

/// <summary>
/// The search keys of the album wall and the artists list and, on the carousel, the search over it, as the
/// Android TV app draws them (Library.kt: WallSearch and SearchResults).
///
/// <para><b>The key.</b> A tool key with the magnifier that opens into the field to its left over
/// <see cref="FindSlideSeconds"/>, eased, and folds back the same way, drawn as a field until it is the key
/// again. On the grid the field stands beside the other keys, and the wall or the list is narrowed as the
/// words are typed (see PegasusChrome.LibraryTools and PegasusChrome.Artists). On the carousel the field
/// slides on over those keys, which fade out under it, because a search there does not narrow the
/// carousel.</para>
///
/// <para><b>The search over the carousel.</b> While the field is open the covers go under a blur and the
/// app's light veil, the card under the arc fades and the mini player goes away (see TickPlayerAway). Once
/// something is typed, a card of the light glass opens downwards under the field, as wide as the field. On
/// the wall it lists the records whose title or artist holds every word typed; on the artists it lists the
/// acts whose name holds every word. Case, accents and punctuation are folded, as the artists list's search
/// folds them. The rows are in the carousel's order, at most <see cref="FindMost"/>. A record's row is its
/// cover and its title over its artist, an act's row their photograph in a circle and their name over the
/// number of their albums. OK or a press opens the record's or the act's page, and Back from it comes back
/// to the row.</para>
///
/// <para><b>The remote.</b> Down from the field, or OK in it, goes to the first row; Up from the first
/// row goes back to the field. Back from the rows closes the search; Back in the field goes to the first
/// row when something was found, and otherwise closes the search. The focus leaving an empty field closes
/// it too, and so does leaving the screen. Closing it puts the focus back on the front cover.</para>
/// </summary>
public sealed partial class PegasusChrome
{
    /// <summary>How long the field takes to open or fold, the card to open, and the blur to come.</summary>
    private const double FindSlideSeconds = 0.24;

    /// <summary>The most rows the card lists. The rows are not virtualized, and a short word can match
    /// most of a collection.</summary>
    private const int FindMost = 50;

    /// <summary>A row's picture edge, the TV's 88.</summary>
    private const double FindPicture = 88;

    /// <summary>A screen's search key and field, and the keys the field slides over on the carousel.</summary>
    private sealed record FindField(TextBox Field, Border Box, TextBlock Mark, StackPanel Keys);

    private FindField? _wallField;
    private FindField? _artistsField;
    private FindField WallField => _wallField ??= new(LibrarySearch, LibrarySearchBox, LibrarySearchMark, LibraryToolKeys);
    private FindField ArtistsField => _artistsField ??= new(ArtistsSearch, ArtistsSearchBox, ArtistsSearchMark, ArtistsToolKeys);

    /// <summary>Whether the search over the carousel is open, and over which ring: the wall or the
    /// artists.</summary>
    private bool _findOpen;
    private CarouselRing _findRing;

    /// <summary>The field of the ring the search is open over, or was last open over.</summary>
    private FindField OpenField => _findRing == CarouselRing.Artists ? ArtistsField : WallField;

    /// <summary>The screen the search is open on.</summary>
    private CollectionScreen FindScreen => _findRing == CarouselRing.Artists ? CollectionScreen.Artists : CollectionScreen.Wall;

    /// <summary>How far each part has come, from 0 to 1 in even time, eased when it is drawn: the wall's
    /// field and the artists' field opening, the card opening, and the blur over the covers.</summary>
    private double _findUnfold;
    private double _artistsUnfold;
    private double _findCardAt;
    private double _findHushAt;

    /// <summary>The words the card's rows were found for, trimmed. Empty while nothing is typed.</summary>
    private string _findQuery = "";

    /// <summary>The number of the last build of the rows, so a picture that arrives for older rows is
    /// dropped.</summary>
    private int _findBuilt;

    private readonly List<SearchRow> _findRows = [];
    private readonly PictureQueue _findPictures = new(3);

    /// <summary>Whether the wall's field is open: on the carousel while the search is open over it, on the
    /// grid while the field has the keys or holds words.</summary>
    private bool WallSearchOpen => _carouselOn
        ? _findOpen && _findRing == CarouselRing.Wall
        : _librarySearchFocused || !string.IsNullOrEmpty(LibrarySearch.Text);

    /// <summary>The same for the artists' field.</summary>
    private bool ArtistsSearchOpen => _carouselOn
        ? _findOpen && _findRing == CarouselRing.Artists
        : _artistsSearchFocused || !string.IsNullOrEmpty(ArtistsSearch.Text);

    /// <summary>Whether the search covers the carousel in front, so the mini player stays away.</summary>
    private bool WallFindCovering => _findOpen && _carouselOn && FindInFront;

    /// <summary>Whether the screen the search is open on is in front.</summary>
    private bool FindInFront => _findRing == CarouselRing.Artists ? ArtistsInFront : WallInFront;

    // ── the key and the field ──

    /// <summary>The width the keys beside a field take, with the gap to the left of each.</summary>
    private static double FindKeysWide(FindField find, double scale)
    {
        var shown = find.Keys.Children.Count(c => c.Visibility == Visibility.Visible);
        return shown * ((ToolBoxWidth * scale) + find.Keys.Spacing);
    }

    /// <summary>The wall's search key or field as far open as the slide has come.</summary>
    private void ShapeWallSearch() => ShapeFindField(WallField, _findUnfold, WallSearchOpen);

    /// <summary>The artists' search key or field as far open as the slide has come.</summary>
    private void ShapeArtistsSearch() => ShapeFindField(ArtistsField, _artistsUnfold, ArtistsSearchOpen);

    private void ShapeFindField(FindField find, double unfold, bool open)
    {
        var scale = QueueScale;
        var eased = PaneGlide.EaseAt(unfold);
        var keys = FindKeysWide(find, scale);
        var covers = _carouselOn;

        var shut = ToolBoxWidth * scale;
        var wide = (SearchOpenWidth * scale) + (covers ? keys : 0);
        find.Box.Height = ToolBoxHeight * scale;
        find.Box.Width = shut + ((wide - shut) * eased);
        find.Box.Margin = new Thickness(0, 0, covers ? keys * (1 - eased) : keys, 0);
        find.Keys.Opacity = covers ? 1 - eased : 1;

        // Drawn as the field while it is open or still folding, as the key once it is shut.
        DressSearchKey(find.Box, find.Mark, find.Field, scale, eased > 0.001 || open);
    }

    /// <summary>The keys a field slides over: out of reach while the search is open over them.</summary>
    private static void ReachKeys(FindField find, bool reach)
    {
        find.Keys.IsHitTestVisible = reach;
        foreach (var key in find.Keys.Children.OfType<Border>().Select(b => b.Child).OfType<Control>())
            key.IsTabStop = reach;
    }

    // ── open and closed ──

    /// <summary>A field took the keys on the carousel: the search opens over the ring in front, if it is
    /// the wall's or the artists'.</summary>
    private void OpenWallFind()
    {
        if (_findOpen || !_carouselOn || !(_ringIsWall || _ringIsArtists))
            return;
        _findOpen = true;
        _findRing = _ring;
        CloseCarouselLetters();
        StopCarouselTurn();
        ReachKeys(OpenField, reach: false);
        BuildWallFind();
        RPM.Core.Diagnostics.Scope.Said("window", $"carousel: search opened over the {_findRing}");
    }

    /// <summary>Closes the search over the carousel and empties its field. The rows stay until the card
    /// has folded.</summary>
    /// <param name="giveFocus">Whether the focus goes back to the front cover.</param>
    private void CloseWallFind(bool giveFocus)
    {
        if (!_findOpen)
            return;
        _findOpen = false;

        // Before the field is emptied: an empty field losing the keys would close it a second time.
        if (giveFocus && CarouselFocusTarget() is { } front)
            RemoteSearch.Give(front);

        var find = OpenField;
        ReachKeys(find, reach: true);
        _findQuery = "";
        if (!string.IsNullOrEmpty(find.Field.Text))
            find.Field.Text = "";
        RPM.Core.Diagnostics.Scope.Said("window", $"carousel: search closed over the {_findRing}");
    }

    /// <summary>A screen came to the top of the trail (see ShowTrailTop). The search closes unless that is
    /// its screen, or a page opened from it with its screen still on the trail under it.</summary>
    private void FindMetTrailTop(CollectionScreen top)
    {
        if (_findOpen && top != FindScreen && !_trail.Any(stop => stop.Screen == FindScreen))
            CloseWallFind(giveFocus: false);
    }

    /// <summary>
    /// Back while the search is open over the carousel in front (see PegasusPlayer.TakeBack): the rule in the
    /// class summary. False when there is no search to take it.
    /// </summary>
    public bool WallFindTakesBack()
    {
        if (!_findOpen || !FindInFront)
            return false;

        var inRows = _findRows.Any(row => FocusWithin(row.Line));
        if (!inRows && !string.IsNullOrWhiteSpace(OpenField.Field.Text) && FirstFindRow() is { } first)
        {
            RemoteSearch.Give(first);
            return true;
        }

        CloseWallFind(giveFocus: true);
        return true;
    }

    // ── the rows ──

    /// <summary>What matches the words in the field, built into the card's rows.</summary>
    private void BuildWallFind()
    {
        var query = (OpenField.Field.Text ?? "").Trim();
        if (!_findOpen || query.Length == 0)
            return;   // the card folds with the rows it last showed
        _findQuery = query;

        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                         .Select(ArtistWall.SearchKey)
                         .Where(word => word.Length > 0)
                         .ToArray();
        bool Holds(params string[] texts)
        {
            var keys = texts.Select(ArtistWall.SearchKey).ToArray();
            return words.All(word => keys.Any(key => key.Contains(word, StringComparison.Ordinal)));
        }

        var built = ++_findBuilt;
        _findPictures.Clear();
        _findRows.Clear();
        WallFindList.Children.Clear();

        var count = 0;
        if (_findRing == CarouselRing.Artists)
        {
            foreach (var card in _artistsShown.Where(c => Holds(c.Name)).Take(FindMost))
            {
                var act = card.Act;
                var compilations = ArtistCredit.IsVariousArtists(act.Name);
                var (box, image) = RoundPicture(compilations ? "" : ArtistWall.Initial(act.Name).ToString(), compilations);
                var albums = act.Own.Count();
                var under = albums == 1 ? Loc.Get("Stats_AlbumsOne") : Loc.Format("Stats_Albums", albums);
                AddSearchRow(WallFindList, _findRows, act.Name, under, box, well: null,
                             press: self => OpenArtistPage(act, self), menu: null);
                if (!compilations)
                    QueueFindFace(card, image, count, built);
                count++;
            }
        }
        else
        {
            foreach (var card in _wallCards.Where(c => Holds(c.Name, c.Under ?? "")).Take(FindMost))
            {
                var (box, image) = SquarePicture();
                AddSearchRow(WallFindList, _findRows, card.Name, card.Under, box, well: null,
                             press: _ => ShowRecordAsync(card), menu: null);
                QueueFindCover(card.Folder, image, count, built);
                count++;
            }
        }

        WallFindNote.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        WallFindScroll.ChangeView(null, 0, null, disableAnimation: true);
        SizeWallFind();
    }

    /// <summary>A record's cover in a row, read at the row's size.</summary>
    private void QueueFindCover(string folder, Image image, int at, int built)
    {
        _findPictures.Add(new CardPlace(at, 0), async () =>
        {
            if (built != _findBuilt)
                return;
            var edge = CardDecodeEdgeFor(FindPicture * QueueScale);
            if (!(await AlbumCovers.LoadForSquareAsync(folder, CancellationToken.None, edge)).Answers(out var bytes, out _)
                || bytes is not { Length: > 0 } || built != _findBuilt)
                return;
            await ShowFindPictureAsync(image, bytes, edge, built);
        });
    }

    /// <summary>An act's photograph in a row, from the same places as the carousel's (see
    /// ActFaceBytesAsync).</summary>
    private void QueueFindFace(PegasusArtistCard card, Image image, int at, int built)
    {
        _findPictures.Add(new CardPlace(at, 0), async () =>
        {
            if (built != _findBuilt)
                return;
            var bytes = await ActFaceBytesAsync(card);
            if (bytes is not { Length: > 0 } || built != _findBuilt)
                return;
            await ShowFindPictureAsync(image, bytes, CardDecodeEdgeFor(FindPicture * QueueScale), built);
        });
    }

    private async Task ShowFindPictureAsync(Image image, byte[] bytes, int edge, int built)
    {
        var bitmap = await RemoteImage.DecodeArtAsync(bytes, edge);
        if (built == _findBuilt)
            image.Source = bitmap;
    }

    private Control? FirstFindRow() => _findRows.Count > 0 ? _findRows[0].Line : null;

    // ── the remote ──

    /// <summary>
    /// The remote in the search over the carousel (see AcrossCarousel): Down from the field to the first row,
    /// Up and Down along the rows, Up from the first to the field, and nowhere else. Null for a move that
    /// does not start in the field or a row.
    /// </summary>
    private Control? AcrossWallFind(FrameworkElement from, FocusNavigationDirection direction)
    {
        if (!_findOpen)
            return null;

        var field = OpenField;
        if (ReferenceEquals(from, field.Field) || Inside(from, field.Box))
            return direction == FocusNavigationDirection.Down ? FirstFindRow() ?? field.Field : field.Field;

        var at = _findRows.FindIndex(row => ReferenceEquals(row.Line, from) || Inside(from, row.Line));
        if (at < 0)
            return null;
        return direction switch
        {
            FocusNavigationDirection.Up => at == 0 ? field.Field : _findRows[at - 1].Line,
            FocusNavigationDirection.Down => _findRows[Math.Min(at + 1, _findRows.Count - 1)].Line,
            _ => _findRows[at].Line,
        };
    }

    /// <summary>OK in the field the search is open over goes to the first row.</summary>
    private void FindField_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Enter || !_findOpen || !ReferenceEquals(sender, OpenField.Field))
            return;
        e.Handled = true;
        if (FirstFindRow() is { } first)
            RemoteSearch.Give(first);
    }

    // ── a frame ──

    /// <summary>One frame: each part a step toward where it is going, and drawn there.</summary>
    private void TickWallFind(double dt)
    {
        var step = dt / FindSlideSeconds;
        var moved = Toward(ref _findUnfold, WallSearchOpen ? 1 : 0, step);
        moved |= Toward(ref _artistsUnfold, ArtistsSearchOpen ? 1 : 0, step);
        moved |= Toward(ref _findCardAt, _findOpen && _findQuery.Length > 0 ? 1 : 0, step);
        moved |= Toward(ref _findHushAt, _findOpen ? 1 : 0, step);

        // The card stands over the screens, so it is hidden while a page opened from it is in front.
        if (moved || (WallFindCard.Visibility == Visibility.Visible) != FindCardShown)
            ApplyWallFind();

        static bool Toward(ref double value, double to, double step)
        {
            if (value == to)
                return false;
            value = value < to ? Math.Min(to, value + step) : Math.Max(to, value - step);
            return true;
        }
    }

    /// <summary>Whether the card is in the tree: while it is open or folding, and its screen is in front.</summary>
    private bool FindCardShown => _findCardAt > 0 && FindInFront;

    /// <summary>The fields, the card and the blur as far as each has come.</summary>
    private void ApplyWallFind()
    {
        ShapeWallSearch();
        ShapeArtistsSearch();

        // The card opens downwards from under the field, fading in as it opens.
        var card = PaneGlide.EaseAt(_findCardAt);
        WallFindCard.Visibility = FindCardShown ? Visibility.Visible : Visibility.Collapsed;
        WallFindCard.Opacity = card;
        WallFindCard.Clip = card >= 1
            ? null
            : new RectangleGeometry { Rect = new Rect(0, 0, WallFindCard.ActualWidth, WallFindCard.ActualHeight * card) };

        // The blur on the ring the search was opened over. Its carousel is the one seated while it is open.
        var parts = _findRing == CarouselRing.Artists ? _artistsCarousel : _wallCarousel;
        if (parts is null)
            return;
        var hush = PaneGlide.EaseAt(_findHushAt);
        if (parts.View.Hush != hush)
        {
            parts.View.Hush = hush;
            parts.View.Redraw();
        }
        parts.Card.Opacity = 1 - hush;
    }

    /// <summary>The card at this scale: as wide as the open field, 12 under it and 34 above the foot, with
    /// the TV's corner of 12 and rows of a picture of 88, the title 17 over the line under it at 15.</summary>
    private void SizeWallFind()
    {
        var scale = QueueScale;
        WallFindCard.Width = (SearchOpenWidth * scale) + FindKeysWide(OpenField, scale);
        WallFindCard.Margin = new Thickness(0, WallSideInset + (ToolBoxHeight * scale) + (12 * scale), WallSideInset, 34 * scale);
        WallFindGlass.CornerRadius = new CornerRadius(12 * scale);
        WallFindScroll.Padding = new Thickness(12 * scale);
        WallFindList.Spacing = 4 * scale;
        WallFindNote.FontSize = 18 * scale;
        WallFindNote.Margin = new Thickness(24 * scale);

        var edge = FindPicture * scale;
        foreach (var row in _findRows)
        {
            row.Line.CornerRadius = new CornerRadius(8 * scale);
            row.Inside.CornerRadius = new CornerRadius(8 * scale);
            row.Inside.Padding = new Thickness(10 * scale);
            row.Words.Margin = new Thickness(16 * scale, 0, 0, 0);
            row.Words.Spacing = 4 * scale;
            row.Title.FontSize = 17 * scale;
            if (row.Under is { } under)
                under.FontSize = 15 * scale;
            switch (row.Picture)
            {
                case Border { Child: Grid round } box:   // an act: a circle, the stand-in letter at 22
                    box.Width = box.Height = edge;
                    box.CornerRadius = new CornerRadius(edge / 2);
                    foreach (var letter in round.Children.OfType<TextBlock>())
                        letter.FontSize = (letter.FontFamily == (FontFamily)Resources["PegasusFa"] ? 20 : 22) * scale;
                    break;
                case Border box:
                    box.Width = box.Height = edge;
                    box.CornerRadius = new CornerRadius(6 * scale);
                    break;
            }
        }
    }
}
