using RPM.Core.Library;
using RPM.Desktop.Services.Art;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace RPM.Desktop.Presentation.Pegasus;

/// <summary>
/// A list pressed on home, opened on the record screen: the same page a record gets, with the parts that
/// only a record has left out.
///
/// <para>The drawer has its own list screen (PegasusChrome.Album), which the Playlists tab opens.</para>
///
/// <para><b>What it shows.</b> The sleeve is the list's own cover, drawn through the same door its card on
/// home and the playlists tree draw through (<see cref="ListCoverDoor"/>), so the list opens wearing the
/// picture it was pressed on. The record behind it wears the same
/// picture on its label, and the room and the disc take their colours from the picture behind the
/// cover's frame. Then the name, the folder it sits in for a list of the listener's own, how many songs
/// and how long, and two keys: play, and the list's menu (Shuffle, Add to queue, Play next). The
/// running order on the right numbers its positions and says under each title who it is by and which
/// record it came off.</para>
///
/// <para><b>What it leaves out</b>, because each is a record's and a list has none: the stars, the heart,
/// the catalogues' words about it, and disc art out of a folder.</para>
///
/// <para><b>Order.</b> Everything that lands later (the tracks, the cover, the room's colours) is dropped
/// unless <see cref="_recordRead"/> is still the opening that asked for it and the screen is still up:
/// the same rule the record path keeps, on the same counter, so a list and a record opened one after the
/// other cannot land on each other's screen.</para>
/// </summary>
public sealed partial class PegasusChrome
{
    /// <summary>
    /// Where a list's cover comes from: the doors home's cards draw through (HomeView.ListCoverAsync), so
    /// the card, this page and the drawer's own list screen are one picture. Carried by the list's
    /// BrowseEntry, which states it at every row.
    /// </summary>
    private abstract record ListCoverDoor
    {
        /// <summary>A generated list: its cover is made from the list itself (see
        /// GeneratedCover).</summary>
        public sealed record Generated(SmartPlaylistId Id) : ListCoverDoor;

        /// <summary>A list somebody made and kept: drawn from its records, or the picture chosen for it
        /// (see PlaylistCovers). <paramref name="Shelf"/> is whose tree the node was read from.</summary>
        public sealed record Kept(long NodeId, string Name, PlaylistCover Cover, PlaylistShelf Shelf)
            : ListCoverDoor;
    }

    /// <summary>The list on the record screen, or null while a record is on it: what a play started from that
    /// screen's list menu or from one of its songs is counted as (<see cref="NoteListPlayed"/>).</summary>
    private ListCoverDoor? _recordList;

    /// <summary>
    /// Counts one play of a list started on these screens, through the app's one door for it
    /// (<see cref="ListPlayCounter"/>). Called only where a press starts the list (its play key, Shuffle, a song
    /// of it), never on opening it and never for Add to queue or Play next. A list read from a borrowed shelf is
    /// somebody else's, and is not counted.
    /// </summary>
    private static void NoteListPlayed(ListCoverDoor? door)
    {
        switch (door)
        {
            case ListCoverDoor.Generated g:
                ListPlayCounter.Generated(Library, g.Id);
                break;
            case ListCoverDoor.Kept { Shelf: PlaylistShelf.Own } k:
                ListPlayCounter.Kept(Library, k.NodeId);
                break;
        }
    }

    /// <summary>A stored list's cover for the record screen. A picture that could not be drawn is shown as
    /// none. The screen keeps nothing, so the next time it opens the list it asks again.</summary>
    private static async Task<PlaylistArt.Drawn> KeptCoverAsync(ListCoverDoor.Kept k)
        => (await PlaylistCovers.MadeAsync(k.NodeId, k.Name, k.Cover, k.Shelf, CancellationToken.None))
            .Answers(out var drawn, out _) ? drawn : PlaylistArt.Drawn.None;

    /// <summary>The cover and the picture behind its frame, through the door.</summary>
    private static Task<PlaylistArt.Drawn> DrawListCoverAsync(ListCoverDoor door) => door switch
    {
        ListCoverDoor.Generated g => GeneratedCover.PageAsync(g.Id, CancellationToken.None),
        ListCoverDoor.Kept k => KeptCoverAsync(k),
        _ => Task.FromResult(PlaylistArt.Drawn.None),
    };

    /// <summary>Opens one list on the record screen: its tracks read off the collection, the page built
    /// from them, the collection crossed away. A list's entry carries its cover's door; a record's has
    /// none and is not opened here (see ShowRecordAsync).</summary>
    private async void ShowListRecordAsync(BrowseEntry entry)
    {
        if (entry.Cover is not { } cover)
            return;

        NoteRecordOpener();   // where the focus goes back to when the page is left (see PegasusChrome.Remote)
        var read = ++_recordRead;
        var scale = QueueScale;

        var library = Library;
        if (!library.IsOpen || library.ShelfRoot is not { } root)
            return;

        List<LibraryTrack> rows;
        try
        {
            // One query off the thread that is driving the shader. A list is left in its own order: its
            // order IS the thing somebody made (see ShowDetailAsync).
            rows = await Task.Run(() => entry.Tracks().ToList());
        }
        catch
        {
            return;   // a collection that moved under the read; the screen stays where it is
        }

        // Dropped if another record or list was opened meanwhile, or the collection went down under the
        // read, exactly as a record's read is.
        if (read != _recordRead || !LibraryUp || rows.Count == 0)
            return;

        _recordCard = null;
        _recordList = cover;
        _recordTracks = rows.Select(t => t.ToTrackInfo(root)).ToList();

        BuildListRecord(entry, cover, rows, scale);
        RecordScroll.ChangeView(null, 0, null, disableAnimation: true);   // a new list starts at its top
        CrossToRecord();
        SlideRecordDisc(outward: true);
        FocusScreenLater(_recordPlayKey);   // with the remote in use: the page opens on its play key
    }

    /// <summary>Lays the record screen out for a list. The same pieces, sizes and places as
    /// <see cref="BuildRecord"/>, so the two pages read as one page.</summary>
    private void BuildListRecord(BrowseEntry entry, ListCoverDoor cover, List<LibraryTrack> rows, double scale)
    {
        ClearRecordWash();   // the list's own comes with its cover's colours (see PaintRoomFromList)
        RecordBody.Children.Clear();
        RecordInfoPanel.Children.Clear();
        RecordBody.Spacing = 0;
        var read = _recordRead;

        // A list's page opens on its play key: a list is mostly put on whole. No line of the last page
        // may be where Right from the keys goes back to.
        _recordFirstTrack = null;
        _recordLastTrack = null;

        // A list has no heart and no stars. What a record built for them is let go, so nothing that
        // repaints a heart or lands an average can reach the last record's controls through this page.
        _recordFavoriteKey = null;
        _recordFavoriteGlyph = null;
        _recordFavoriteFor = null;
        _recordAverageRow = null;
        _recordAverageStars = null;
        _recordAverageText = null;
        _recordStars = null;

        // ── the record, and the list's cover over it ──
        //
        // One picture: the list's own cover, as its card shows it. Until it lands the frame shows a
        // plain square, as a record's sleeve does before its picture is read.
        var art = new Image { Stretch = Stretch.UniformToFill };

        var sleeve = new Border
        {
            CornerRadius = new CornerRadius(6 * scale),
            Background = new SolidColorBrush(Color.FromArgb(0xFF, 0x0A, 0x0A, 0x0A)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Child = art,
        };
        _recordSleeve = sleeve;
        _recordSleeveArt = art;

        _recordDiscShift = new TranslateTransform();
        _recordDiscSlid = false;
        _recordDisc = new RecordDisc
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            RenderTransform = _recordDiscShift,
        };
        PressRecordDisc(null);   // black until the cover's colour is read (see ReadListCoverAsync)

        var info = RecordInfoPanel;
        var centre = new Grid { HorizontalAlignment = HorizontalAlignment.Center };
        centre.Children.Add(_recordDisc);
        centre.Children.Add(sleeve);
        info.Children.Add(centre);

        SizeRecord();
        ReadListCoverAsync(cover, art, read);

        // ── what it is ──
        info.Children.Add(new TextBlock
        {
            Text = entry.Name,
            FontSize = 24 * scale,
            FontWeight = Microsoft.UI.Text.FontWeights.Bold,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.Wrap,
            MaxLines = 3,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Margin = new Thickness(0, 22 * scale, 0, 0),
        });

        // The folders a list of the listener's own sits in. A generated list has none.
        if (!string.IsNullOrWhiteSpace(entry.Under))
            info.Children.Add(new TextBlock
            {
                Text = entry.Under,
                FontSize = RecordPageText * scale,
                Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 4 * scale, 0, 0),
            });

        // ── how much there is ──
        info.Children.Add(new TextBlock
        {
            Text = string.Format(Strings.Loc.Get("Rpm_Album_Tracks"), rows.Count)
                 + "  ·  " + Duration(rows.Sum(t => t.DurationSeconds)),
            FontSize = RecordPageText * scale,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0xFF, 0xFF, 0xFF)),
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 12 * scale, 0, 0),
        });

        // ── what it is and who is on it ──
        //
        // A mood's sentence, then "Featuring" and the artists, as the main window's playlist page and the
        // TV's list page say it (see ListAboutText). A list that names nobody and has no mood shows nothing.
        var blurb = cover is ListCoverDoor.Generated { Id: var id }
            ? Common.MoodBlurbText.For(id, rows.Select(t => t.Genre))
            : null;
        if (Common.ListAboutText.Of(blurb, rows.Select(t => t.Artist), ListAboutNamed) is { } about)
            info.Children.Add(new TextBlock
            {
                Text = about,
                FontSize = RecordPageText * scale,
                Foreground = new SolidColorBrush(Color.FromArgb(0xD9, 0xFF, 0xFF, 0xFF)),
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 4,
                TextTrimming = TextTrimming.CharacterEllipsis,
                Margin = new Thickness(0, 14 * scale, 0, 0),
            });

        // ── the three keys ──
        //
        // The record page's round keys, as on the TV's list page: Shuffle, Play, and the list's menu (Shuffle,
        // Add to queue and Play next, see ShowRecordMenu). Every start of the list from here counts as one.
        var name = entry.Name;
        info.Children.Add(RecordRoundKeys(
            scale,
            shuffle: () =>
            {
                if (PlayShuffledList(_recordTracks, RecordSleeve()))
                    NoteListPlayed(cover);
            },
            play: () =>
            {
                if (PlayFromDrawer(_recordTracks, 0, RecordSleeve()))
                    NoteListPlayed(cover);
            },
            menu: at => ShowRecordMenu(at, card: null, name, borrowed: false)));

        // ── and everything on it ──
        var list = RecordBody;
        list.Spacing = 4 * scale;

        var titles = new List<TextBlock>(rows.Count);
        for (var i = 0; i < rows.Count; i++)
            list.Children.Add(RecordTrack(rows[i], _recordTracks, i, scale, titles, inList: true));

        // Capped off the column they stand in, as the record's titles are (see BuildRecord).
        list.SizeChanged += (_, e) => CapRecordTitles(titles, e.NewSize.Width, scale);
    }

    /// <summary>How many artists the list's description names before it counts the rest, as the TV's
    /// (PlaylistFeatures.NAMED) and the main window's playlist page do.</summary>
    private const int ListAboutNamed = 3;

    /// <summary>
    /// The list's cover, through its door, onto the sleeve and onto the disc's label; and the room and the
    /// disc in the colours of the picture behind the cover's frame.
    ///
    /// <para>The colours come off that picture (the wash) rather than off the cover, for the reason home's
    /// plate gives (HomeView.LoadListFaceAsync): the cover carries the app's drawing, a border and the
    /// list's name inked in colours that are not the picture's. A cover with no wash is read as it is.
    /// Every landing asks whether this opening is still the one on screen.</para>
    /// </summary>
    private async void ReadListCoverAsync(ListCoverDoor door, Image art, int read)
    {
        var edge = (int)Math.Ceiling((_recordSleeve?.Width ?? 320)
                                   * (XamlRoot?.RasterizationScale is > 0 and var s ? s : 1));
        edge = Math.Clamp(edge, ArtScaler.TinyEdge, ArtScaler.TileEdge);

        try
        {
            var drawn = await DrawListCoverAsync(door);
            if (read != _recordRead || !RecordUp)
                return;
            if (drawn.Cover is not { Length: > 0 } cover)
                return;   // no picture anywhere for this list; the frame's plain square stays

            var bitmap = await DecodeArtAsync(cover, edge);
            if (read != _recordRead || !RecordUp)
                return;

            art.Source = bitmap;
            if (_recordDisc is not null)
                _recordDisc.Stand.Label.Source = bitmap;

            PaintRoomFromList(drawn.Wash is { Length: > 0 } wash ? wash : cover, read);
        }
        catch
        {
            // A cover that would not draw or decode. The plain square stays, as for a record.
        }
    }

    /// <summary>The room, the disc's pressing and the page's wash (<see cref="WashPage"/>), in the colours
    /// of the list's picture: the record path's reader (VinylPressing.PaletteFromArt) on the pool, landed
    /// only on the opening that asked.</summary>
    private async void PaintRoomFromList(byte[] cover, int read)
    {
        RoomColours colours;
        try
        {
            var (_, tint, glow, shade) = await Task.Run(() => VinylPressing.PaletteFromArt(cover));
            colours = new RoomColours(tint, glow, shade);
        }
        catch
        {
            return;   // not a picture the reader knows; the room is left as it was
        }

        if (read != _recordRead || !RecordUp)
            return;

        WashPage(colours, cover, read);
        RoomPalette?.Invoke(colours);
        PressRecordDisc(colours.Tint);
    }
}
