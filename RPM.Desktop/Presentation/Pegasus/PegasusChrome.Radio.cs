using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Radio;
using RPM.Core.Threading;
using RPM.Core.Viz;
using RPM.Desktop.Presentation.Main.Home;
using RPM.Desktop.Presentation.Main.LeftPane.Models;
using RPM.Desktop.Services.Audio;
using RPM.Desktop.Services.Catalog;
using Loc = RPM.Desktop.Strings.Loc;

namespace RPM.Desktop.Presentation.Pegasus;

/// <summary>
/// Radio in Pegasus: the collection's third screen, opened by the side menu's Internet Radio. It has a
/// banner of stations at the top, a row headed "Essential stations in &lt;country&gt;" under it, and a
/// row of favourite stations under that.
///
/// <list type="bullet">
/// <item><b>The banner</b> holds the stations listened to most, then the favourites, then the essential
/// stations, seven at most. Each card is drawn the way home's radio card is (see RadioBannerHost), and the
/// banner is laid out and stepped the way home's banner is (HomeBanner): a plate in front with the cards
/// before and after it peeking out at the strip's ends, chevrons at the ends and a row of dots under it.
/// The card in front is the remote's one stop over it, Left and Right step it, and OK tunes it.</item>
/// <item><b>Essential stations</b> are the directory's most played stations in the listener's country (the
/// system's region), or everywhere where that is not known or lists nothing.</item>
/// <item><b>Favourite stations</b> are the ones saved with the heart, in the tuner or in the main window's
/// radio pane, or with a station's menu here.</item>
/// </list>
///
/// <para>A held OK or the Menu key on any station card, the banner's included, opens the station's menu:
/// Play, and Add to or Remove from favourites (see StationMenu).</para>
///
/// <para>Left held for two seconds opens the side menu, as on home; Right held for two seconds opens
/// radio's wheel (see PegasusChrome.RadioWheel), which leads to the tuner and the search. Back goes to
/// home. The mini player is over it and goes and comes back by home's rules (see
/// PegasusChrome.PlayerAway).</para>
///
/// <para><b>Built in code at the collection's scale</b>, like the side menu and the record page. What is on
/// it is read once a visit and again only when the directory's answer is old (<see cref="RadioGoodForMs"/>)
/// or the favourites change. Everything learnt about a station afterwards (its mark, its colours, what
/// it is and what it is playing) is written to its <see cref="StationFace"/> and read by whatever is
/// drawing it. Several readings can be in flight at once. The newest one wins: an older reading that
/// lands late drops what it found, and a face is written only while its host is still the one it was
/// made for.</para>
/// </summary>
public sealed partial class PegasusChrome
{
    /// <summary>How long the directory's answer stands before a visit asks again: the radio pane's own
    /// figure (RadioModel.ResultsGoodFor), for the same reason.</summary>
    private const long RadioGoodForMs = 30 * 60 * 1000;

    /// <summary>The most stations on the banner, and how many of them may be the ones heard most.</summary>
    private const int RadioBannerMost = 7;
    private const int RadioBannerHeard = 5;

    /// <summary>How many essential stations stand in their row.</summary>
    private const int RadioEssentialCount = 12;

    /// <summary>How long one step of the banner takes, and how far the strip slides in on it, before the
    /// view's scale: home's banner's figures (HomeBanner.SlideMs, MostSlide), as the TV's radio has them.</summary>
    private const int RadioBannerSlideMs = HomeBanner.SlideMs;
    private const double RadioBannerSlide = HomeBanner.MostSlide;

    /// <summary>The three banner hosts, each with a place of its own: the card peeking at the left, the
    /// plate in front, and the card peeking at the right. A step hands each the face at its place and
    /// slides the three together (see StepRadioBanner).</summary>
    private readonly RadioBannerHost[] _bannerHosts = new RadioBannerHost[3];

    /// <summary>The host in front, among <see cref="_bannerHosts"/>.</summary>
    private const int BannerFrontHost = 1;

    /// <summary>The banner's chevrons at the strip's two ends, saying Left and Right step it.</summary>
    private TextBlock _bannerBefore = null!, _bannerAfter = null!;

    /// <summary>The remote's one stop over the card in front: OK tunes it, Left and Right step the banner,
    /// and a held OK or the Menu key opens the station's menu (see StationMenu). It takes no pointer input;
    /// a press on a card is its own (see BannerHost_Tapped).</summary>
    private RemoteLine? _radioBannerKey;

    /// <summary>The stations on the banner, in order, and which of them is in front.</summary>
    private readonly List<StationFace> _radioBanner = [];
    private int _radioFront;

    /// <summary>The cards in the two rows, held so a resize can size them and a rebuild can let go of
    /// them.</summary>
    private readonly List<RadioRowCard> _radioEssentialCards = [];
    private readonly List<RadioRowCard> _radioFavoriteCards = [];

    /// <summary>Every face on the screen, by station, so a station on the banner and in a row is one face
    /// and asks the network once.</summary>
    private readonly Dictionary<string, StationFace> _radioFaces = new(StringComparer.Ordinal);

    /// <summary>The reading that filled the screen. A reading that comes back to find a newer one started
    /// drops what it found.</summary>
    private int _radioRead;

    /// <summary>When the directory last answered, on the monotonic clock. Zero until it has, and again
    /// after it failed, so the next visit asks again.</summary>
    private long _radioAnsweredAt;

    /// <summary>Whether radio has opened: a reading has landed, answered or not, and the page has been shown
    /// (see the opening, in ReadRadioAsync). What the view's opening cover waits on when it opens onto
    /// radio (see CollectionIsReady).</summary>
    private bool RadioIsReady { get; set; }

    /// <summary>Whether the page has been shown once. Until then only the background shows, and the record
    /// turning after <see cref="RadioSpinnerWaitMs"/> (see <see cref="ReadRadioAsync"/>). Kept for the life
    /// of the chrome, so coming back to radio, or a later reading, does not open it again; a later reading
    /// builds the page in place, as before.</summary>
    private bool _radioOpened;

    /// <summary>The page's own fade for the opening: radio's scroller, inside the screen's fade.</summary>
    private Fader _radioOpenFade = null!;

    /// <summary>The faces' errands of the last build: their colours, marks, lines and card pictures. The
    /// opening waits on them, capped, so the page comes up whole (see <see cref="WarmRadioAsync"/>).</summary>
    private readonly List<Task> _radioWarming = [];

    /// <summary>The TV's opening (Radio.kt, OPEN_READ_MS, OPEN_WARM_MS, OPEN_FADE_MS, SPINNER_WAIT_MS): the
    /// most the opening waits for the essential stations, and then for their pictures, colours and lines;
    /// how long the page takes to fade in; and how long before the turning record shows at all, so a quick
    /// opening shows none.</summary>
    private const int RadioOpenReadMs = 2500;
    private const int RadioOpenWarmMs = 2500;
    private const int RadioOpenFadeMs = 360;
    private const int RadioSpinnerWaitMs = 150;

    /// <summary>How many favourites' faces the opening waits for: the ones on the first screen, as the TV's
    /// WARM_FAVORITES.</summary>
    private const int RadioWarmFavorites = 6;

    /// <summary>An essential card's width, written in SizeRadio: what its card picture is decoded for.</summary>
    private double _radioEssentialWidth;

    /// <summary>The errands drawing the faces of the screen as it was last built. Cancelled when it is
    /// built again.</summary>
    private CancellationTokenSource? _radioFacesRun;

    /// <summary>Where a step of the banner has got to: the three hosts stand <see cref="RadioBannerShift"/>
    /// points from their places, easing out to nought over <see cref="RadioBannerSlideMs"/> (a cubic ease
    /// out, the TV's BannerOut).</summary>
    private double _bannerFrom;
    private double _bannerT = 1;
    private double RadioBannerShift => _bannerFrom * Math.Pow(1 - _bannerT, 3);

    /// <summary>The banner's geometry, written in SizeRadio: the plate's width and height, a peeking
    /// card's height, how much of a peeking card shows and how far it stands in from the strip's end
    /// (both nought where the strip has no room for peeks), and the strip's width.</summary>
    private double _bannerWidth, _bannerHeight, _bannerPeekHeight, _bannerPeek, _bannerPeekInset, _bannerStrip;

    private Fader _radioScreenFade = null!;

    private static RadioService Radio => App.Services.GetRequiredService<RadioService>();

    /// <summary>Whether radio is the screen the collection shows.</summary>
    private bool RadioUp => LibraryUp && _collection == CollectionScreen.Radio;

    /// <summary>Whether radio is in front with nothing over it: no page, no tuner, no search and no
    /// wheel. What its edge keys and Back's step to home ask.</summary>
    public bool RadioHomeInFront =>
        RadioUp && !RecordUp && !TunerUp && !RadioSearchOpen && !RadioWheelOpen && !LibraryMenuOpen;

    /// <summary>Builds the parts of radio that stand for the life of the chrome: the banner's hosts and its
    /// key, the wheel and the tuner's dial key. From the constructor.</summary>
    private void BuildRadio()
    {
        _radioScreenFade = new Fader(RadioScreen);
        _radioSearchFade = new Fader(RadioSearchLayer);

        // The page is hidden until its opening (see ReadRadioAsync): only the background shows.
        // Disabled too, so the remote cannot land on a card that is not drawn yet.
        RadioScroll.Opacity = 0;
        RadioScroll.IsHitTestVisible = false;
        RadioScroll.IsEnabled = false;
        _radioOpenFade = new Fader(RadioScroll);

        var icons = (FontFamily)Resources["PegasusFa"];
        for (var i = 0; i < _bannerHosts.Length; i++)
        {
            var host = new RadioBannerHost(icons);
            var offset = i - BannerFrontHost;
            host.Root.Tapped += (_, e) =>
            {
                e.Handled = true;
                BannerHost_Tapped(offset);
            };
            _bannerHosts[i] = host;
            RadioBanner.Children.Add(host.Root);
        }

        // The chevrons at the strip's ends, as on home's banner and the TV's: marks, not keys. A press on a
        // peeking card steps the banner, and the remote steps it with Left and Right.
        _bannerBefore = BannerChevron("", HorizontalAlignment.Left);   // chevron-left
        _bannerAfter = BannerChevron("", HorizontalAlignment.Right);   // chevron-right
        RadioBanner.Children.Add(_bannerBefore);
        RadioBanner.Children.Add(_bannerAfter);

        TextBlock BannerChevron(string glyph, HorizontalAlignment side) => new()
        {
            Text = glyph,
            FontFamily = icons,
            Foreground = StationWell.Ink(0xB3FFFFFF),
            HorizontalAlignment = side,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalTextAlignment = TextAlignment.Center,
            IsHitTestVisible = false,
        };

        _radioBannerKey = new RemoteLine(
            new Grid(),
            TuneBannerFront,
            () => _radioBanner.Count > 0 ? StationMenu(_radioBanner[_radioFront].Station, TuneBannerFront) : null,
            turn: StepRadioBanner)
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
        };
        RadioBanner.Children.Add(_radioBannerKey);

        // An empty key shows nothing grown or dimmed: the card in front does that for it, as a card (see
        // FocusLift), as the TV's banner plate does.
        FocusLift.SetPart(_radioBannerKey, LiftPart.Card);
        FocusLift.SetFace(_radioBannerKey, _bannerHosts[BannerFrontHost].Root);

        Radio.Changed += () => DispatcherQueue.TryEnqueue(ShowWhatRadioPlays);

        // The server's answer moved: a station hidden, a logo changed, a title, tags or a description
        // edited. The screen is built again from the reading it was built from, without asking the
        // directory, so an answer that lands after the screen was built is shown (see RadioStateChanged).
        RadioState.Changed += () => DispatcherQueue.TryEnqueue(RadioStateChanged);

        // A shared collection's owner's saved stations were read (see RadioService.Saved): the favourites row
        // and the tuner's hearts show them.
        Radio.SharedChanged += () => DispatcherQueue.TryEnqueue(SavedStationsChanged);

        Radio.Favorites.Changed += () => DispatcherQueue.TryEnqueue(() =>
        {
            // The favourites row is the one part of the screen a press elsewhere changes (the heart in the
            // tuner), so it follows them; the banner keeps the stations it was read with until the next
            // reading, so a heart does not rearrange it under the listener.
            if (_radioLastReading is not null)
                BuildFavoritesRow();

            // A favourite taken away from its own card's menu goes with its card, and the focus with it:
            // the screen's default takes it once the menu has closed.
            RefocusIfLost();
        });

        BuildRadioWheel();
        BuildTunerDialKey();
    }

    /// <summary>
    /// The side menu's Internet Radio: the collection stays up and crosses to radio from home or the wall,
    /// over the length the other crosses take. Read if it never has been, or if what it shows is old.
    /// </summary>
    private void CrossToRadio()
    {
        if (!LibraryUp || RecordUp || _collection == CollectionScreen.Radio)
            return;

        var from = _collection;
        _collection = CollectionScreen.Radio;
        CloseWallFind(giveFocus: false);   // the search over a carousel stays on its own screen
        LayOutLibraryTop();
        PaintLibraryBack();

        _radioScreenFade.To(1, ScreenCrossMs, null);
        LeaveScreen(from);
        ApplyRadioShown();
        SizeRadio(QueueScale);

        ReadRadioIfDue();
        FocusScreenLater(null);   // with the remote in use: the banner's card
    }

    /// <summary>
    /// Radio's own Visibility and its rooms, from the two facts they depend on: the collection layer is in
    /// the tree, and radio is the screen it shows. Called wherever either changes. The rooms are told
    /// directly because an element is told nothing when an ancestor is collapsed, and a room left drifting
    /// behind a collapsed screen costs the drawing thread for as long as the window is open (see
    /// CardRoom.Shown).
    /// </summary>
    private void ApplyRadioShown()
    {
        var up = LibraryLayer.Visibility == Visibility.Visible && _collection == CollectionScreen.Radio;
        RadioScreen.Visibility = up ? Visibility.Visible : Visibility.Collapsed;

        foreach (var host in _bannerHosts)
            if (host is not null)
                host.Room.Shown = up;
        foreach (var card in _radioEssentialCards)
            card.Room.Shown = up;
        foreach (var card in _radioFavoriteCards)
            card.Room.Shown = up;
    }

    // ── reading ──

    /// <summary>Reads radio if it never has been or the directory's answer is old; otherwise only the
    /// favourites, which need no network and may have changed in the main window.</summary>
    private void ReadRadioIfDue()
    {
        // On a shared collection, its owner's saved stations are read again on every visit, as the TV reads
        // them each time the collection is opened (see RadioService.ReadShared).
        Radio.ReadShared();

        var fresh = _radioAnsweredAt != 0
                    && Environment.TickCount64 - _radioAnsweredAt < RadioGoodForMs;
        if (fresh)
        {
            BuildFavoritesRow();
            return;
        }

        ReadRadioAsync();
    }

    /// <summary>
    /// What radio shows: the stations heard most and the favourites, which are on this computer, and the
    /// essential stations, which the directory answers on a worker. The screen is built once the
    /// directory has answered or failed; a failure still builds the banner and the favourites.
    ///
    /// <para><b>The first reading opens the page whole</b>, as the TV's radio does (Radio.kt, e65f7de):
    /// until the essential stations are read and every face on the first screen has its colours, its mark,
    /// its line and its card picture, only the background shows, with the turning record once the wait
    /// has taken <see cref="RadioSpinnerWaitMs"/>. Then the page fades in over it. Neither wait is longer
    /// than its cap: a directory slower than <see cref="RadioOpenReadMs"/> opens the page with what is on
    /// this computer, and the essential row is built in when the directory answers; faces slower than
    /// <see cref="RadioOpenWarmMs"/> fill in on the page as they arrive, as every face did before.</para>
    /// </summary>
    private async void ReadRadioAsync()
    {
        var read = ++_radioRead;

        // The server's word on hidden stations, changed logos and card pictures. Asked at most once an
        // hour, and nothing waits on it (see RadioState).
        RadioState.Refresh();

        var (code, country) = ListenerCountry();
        var search = SearchEssentialAsync(code, country);

        if (!_radioOpened)
        {
            ShowRadioSpinnerLater(read);
            if (await Task.WhenAny(search, Task.Delay(RadioOpenReadMs)) != search)
            {
                if (read != _radioRead)
                    return;

                // The directory is slow: the page opens without the essential row, which follows.
                LandRadio(new RadioReading([], Answered: true, Country: null), "the directory is slow, opening without the essential stations");
                await OpenRadioAsync(read);
            }
        }

        var reading = await search;
        if (read != _radioRead)
            return;

        _radioAnsweredAt = reading.Answered ? Environment.TickCount64 : 0;
        LandRadio(reading, $"directory {(reading.Answered ? "answered" : "failed")}");

        if (!_radioOpened)
            await OpenRadioAsync(read);
    }

    /// <summary>The essential stations from the directory, folded: the most played in the listener's
    /// country, or everywhere where it lists nothing there. A failure is a reading too, with nothing in
    /// it and not answered.</summary>
    private static async Task<RadioReading> SearchEssentialAsync(string? code, string country)
    {
        var radio = Radio;
        IReadOnlyList<RadioStation> found = [];
        var answered = true;
        try
        {
            found = await Task.Run(() => radio.Directory.SearchAsync(new RadioQuery
            {
                CountryCode = code,
                Limit = RadioEssentialCount * 4,   // the fold below takes several streams of one station
            }));

            // A country the directory lists nothing for: the most played stations anywhere.
            if (found.Count == 0 && code is not null)
            {
                code = null;
                found = await Task.Run(() => radio.Directory.SearchAsync(new RadioQuery
                {
                    Limit = RadioEssentialCount * 4,
                }));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            answered = false;
            RPM.Core.Diagnostics.Scope.Said("radio", $"essential stations: the directory did not answer ({ex.GetType().Name})");
        }

        return new RadioReading(RadioResults.OnePerStation(found), answered, code is null ? null : country);
    }

    /// <summary>Builds the screen from a reading that has landed, and says so.</summary>
    private void LandRadio(RadioReading reading, string how)
    {
        _radioLastReading = reading;
        var (heard, favorites, essential) = BuildRadioFrom(reading);
        RPM.Core.Diagnostics.Scope.Said(
            "radio",
            $"read: {heard} heard, {favorites} favourites, {essential} essential in {reading.Country ?? "every country"}, {how}");
    }

    /// <summary>
    /// The opening's last step: waits for the faces of the build, capped, then fades the page in over the
    /// background and stops the record. The focus goes to the banner's card if radio is still in front.
    /// A newer reading that has started in the meantime opens it instead.
    /// </summary>
    private async Task OpenRadioAsync(int read)
    {
        await WarmRadioAsync();
        if (read != _radioRead || _radioOpened)
            return;

        _radioOpened = true;
        RadioSpinner.Spinning = false;
        RadioScroll.IsHitTestVisible = true;
        RadioScroll.IsEnabled = true;
        _radioOpenFade.To(1, RadioOpenFadeMs, null);
        if (_radioBannerKey is { } key)
            key.IsTabStop = _radioBanner.Count > 0;
        RadioIsReady = true;

        // The view's opening cover waits on this when the view opened onto radio (see CollectionIsReady).
        if (RadioUp)
            LibraryFilled?.Invoke();

        if (RadioHomeInFront)
            FocusScreenLater(null);   // with the remote in use: the banner's card

        RPM.Core.Diagnostics.Scope.Said("radio", "opened");
    }

    /// <summary>Waits for every face's errands of the last build, for <see cref="RadioOpenWarmMs"/> at
    /// most. The errands keep running past the cap, and what they bring is drawn as it lands.</summary>
    private async Task WarmRadioAsync()
    {
        if (_radioWarming.Count == 0)
            return;
        var all = Task.WhenAll([.. _radioWarming]);
        await Task.WhenAny(all, Task.Delay(RadioOpenWarmMs));
    }

    /// <summary>The turning record over the background, once the opening has taken
    /// <see cref="RadioSpinnerWaitMs"/>, so a quick opening shows none.</summary>
    private async void ShowRadioSpinnerLater(int read)
    {
        await Task.Delay(RadioSpinnerWaitMs);
        if (read == _radioRead && !_radioOpened)
            RadioSpinner.Spinning = true;
    }

    /// <summary>One reading of the directory, folded: what the screen is built from, kept so a change
    /// in the server's answer can build it again without asking the directory.</summary>
    private sealed record RadioReading(IReadOnlyList<RadioStation> Essential, bool Answered, string? Country);

    /// <summary>The reading the screen was last built from. Null until the first one lands.</summary>
    private RadioReading? _radioLastReading;

    /// <summary>
    /// Builds the screen from a reading, with the server's answer as it stands now: the hidden stations
    /// left out, and the edits read as each station is drawn (Display, ShownTags, BlurbAsync). The heard
    /// stations and the favourites are read again, as they are on this computer. Returns how many of
    /// each were built, for the log.
    /// </summary>
    private (int Heard, int Favorites, int Essential) BuildRadioFrom(RadioReading reading)
    {
        var radio = Radio;
        var essential = Shown(reading.Essential).Take(RadioEssentialCount).ToList();
        var heard = Shown(radio.Listens.Top(RadioBannerHeard).Select(l => l.Station).ToList());
        var favorites = Shown(radio.Saved.Stations);

        BuildRadioHome(heard, favorites, essential, reading.Answered, reading.Country);
        return (heard.Count, favorites.Count, essential.Count);

        // The stations taken out of the app go first, before anything else looks at the list, and two that
        // print alike get their straplines back. The radio pane's own rule (RadioModel.Show).
        static List<RadioStation> Shown(IReadOnlyList<RadioStation> stations) =>
            [.. RadioNames.Distinguish(RadioResults.WithoutHidden(stations, RadioState.IsHidden))];
    }

    /// <summary>
    /// The server's answer changed after the screen was built. Built again from the same reading, so a
    /// hidden station leaves, a changed logo is asked for at its new address, and an edited title, tags
    /// or description shows. The banner goes back to its first card, which only happens when the answer
    /// actually moved (RadioState raises Changed for nothing else).
    ///
    /// <para>Before the first reading there is nothing to rebuild, and the reading reads the answer as it
    /// stands when it lands, so either order ends with the answer shown.</para>
    /// </summary>
    private void RadioStateChanged()
    {
        if (_radioLastReading is not { } reading)
            return;

        var (heard, favorites, essential) = BuildRadioFrom(reading);

        // A card that had the focus was let go with the rest; the screen's default takes it, unless the
        // wheel or the search has it.
        RefocusIfLost();

        RPM.Core.Diagnostics.Scope.Said(
            "radio",
            $"built again for the server's answer: {heard} heard, {favorites} favourites, {essential} essential");
    }

    /// <summary>The listener's country, as the system's region states it: its code for the directory and
    /// its name for the heading. Nothing where the region is not a country (the invariant one).</summary>
    /// <remarks>
    /// The name is the one the radio pane prints in its rows (RadioCountries.Short over the English name),
    /// not the region's own display name. That one is in Windows' display language, which the app's strings
    /// need not be: on a Dutch Windows with the app in English the heading would read "Essential
    /// stations in Nederland".
    /// </remarks>
    private static (string? Code, string Name) ListenerCountry()
    {
        // The country the listener chose, or Windows' region (AppCountry).
        var code = App.Services.GetService<SettingsService>() is { } settings
            ? AppCountry.Code(settings)
            : AppCountry.SystemCode();
        if (code is null)
            return (null, "");

        try
        {
            return (code, RadioCountries.Short(new RegionInfo(code).EnglishName, code));
        }
        catch (ArgumentException)
        {
            return (null, "");
        }
    }

    /// <summary>
    /// Builds the screen from one reading: the banner, the essential row and the favourites row, every
    /// station on them one face. The faces of the last build are let go and their errands cancelled.
    /// </summary>
    private void BuildRadioHome(
        IReadOnlyList<RadioStation> heard,
        IReadOnlyList<RadioStation> favorites,
        IReadOnlyList<RadioStation> essential,
        bool answered,
        string? country)
    {
        _radioFacesRun?.Cancel();
        _radioFacesRun = new CancellationTokenSource();
        var ct = _radioFacesRun.Token;

        _radioFaces.Clear();

        // The banner: heard most, then favourites, then essential, each station once.
        _radioBanner.Clear();
        foreach (var station in heard.Concat(favorites).Concat(essential))
        {
            if (_radioBanner.Count >= RadioBannerMost)
                break;
            if (_radioBanner.Any(f => f.Station.Uuid == station.Uuid))
                continue;
            _radioBanner.Add(FaceFor(station));
        }
        _radioFront = 0;
        _bannerFrom = 0;
        _bannerT = 1;

        RadioEssentialHeading.Text = country is { Length: > 0 }
            ? Loc.Format("Viz_RadioEssential", country)
            : Loc.Get("Viz_RadioPopular");
        BuildRow(_radioEssentialCards, RadioEssentialRow, essential, wide: true);
        RadioEssentialNote.Text = answered ? "" : Loc.Get("Radio_DirectoryDown");
        RadioEssentialNote.Visibility = answered ? Visibility.Collapsed : Visibility.Visible;
        RadioEssentialScroll.Visibility = essential.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // A new build is new faces, so the favourites row is built again on them rather than kept.
        foreach (var card in _radioFavoriteCards)
            card.Drop();
        _radioFavoriteCards.Clear();
        RadioFavoritesRow.Children.Clear();
        BuildFavoritesRow();

        RadioBanner.Visibility = _radioBanner.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowBanner();
        SizeRadio(QueueScale);
        ApplyRadioShown();
        ShowWhatRadioPlays();

        // Every face on the screen is asked for once: its colours and mark, the banner's and the essential
        // cards' lines, and the essential cards' pictures. The opening waits on the ones on the first screen
        // (see WarmRadioAsync); the favourites past the first screen are not waited for. The banner's card in
        // front is also asked what it is playing (see AskRadioOnAir).
        _radioWarming.Clear();
        var firstFavorites = _radioFavoriteCards.Take(RadioWarmFavorites).Select(c => c.Face).ToHashSet();
        var essentialFaces = _radioEssentialCards.Select(c => c.Face).ToHashSet();
        foreach (var face in _radioFaces.Values)
        {
            var asked = LoadFaceAsync(face, ct);
            if (_radioBanner.Contains(face) || essentialFaces.Contains(face) || firstFavorites.Contains(face))
                _radioWarming.Add(asked);
        }
        foreach (var face in _radioBanner)
            _radioWarming.Add(LoadLineAsync(face, ct));
        foreach (var face in essentialFaces)
        {
            _radioWarming.Add(LoadLineAsync(face, ct));
            _radioWarming.Add(LoadCardPictureAsync(face, ct));
        }
        AskRadioOnAir();
    }

    /// <summary>The favourites row, from the favourites as they stand. Asked by every build and by the
    /// favourites changing.</summary>
    private void BuildFavoritesRow()
    {
        // The listener's own, or a shared collection's owner's (see RadioService.Saved).
        var saved = Radio.Saved;
        var favorites = RadioResults.WithoutHidden(saved.Stations, RadioState.IsHidden);
        var note = favorites.Count == 0 && !saved.Reading;

        // The same stations in the same order: the row stands as it is, so a revisit does not redraw every
        // card and take the remote's place in the row away with them.
        if (favorites.Select(s => s.Uuid).SequenceEqual(_radioFavoriteCards.Select(c => c.Face.Station.Uuid))
            && (favorites.Count > 0 || (RadioFavoritesNote.Visibility == Visibility.Visible) == note))
            return;

        BuildRow(_radioFavoriteCards, RadioFavoritesRow, favorites, wide: false);
        RadioFavoritesScroll.Visibility = favorites.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

        // "No favourites" is not said while a shared collection's owner's are still being read.
        RadioFavoritesNote.Visibility = note ? Visibility.Visible : Visibility.Collapsed;
        SizeRadio(QueueScale);
        ApplyRadioShown();

        if (_radioFacesRun is { } run)
            foreach (var card in _radioFavoriteCards)
                _ = LoadFaceAsync(card.Face, run.Token);
    }

    /// <summary>One row of cards, built again from the stations given. The cards it held let go of their
    /// faces first.</summary>
    private void BuildRow(List<RadioRowCard> cards, StackPanel row, IReadOnlyList<RadioStation> stations, bool wide)
    {
        foreach (var card in cards)
            card.Drop();
        cards.Clear();
        row.Children.Clear();

        var plain = (Style)Resources["PegasusPlainButton"];
        var icons = (FontFamily)Resources["PegasusFa"];
        foreach (var station in stations)
        {
            var card = new RadioRowCard(FaceFor(station), wide, plain, icons, TuneFromRadio,
                s => StationMenu(s, () => TuneFromRadio(s)));
            cards.Add(card);
            row.Children.Add(card.Root);
        }
    }

    /// <summary>The face of one station on this build, made the first time it is asked for.</summary>
    private StationFace FaceFor(RadioStation station)
    {
        if (!_radioFaces.TryGetValue(station.Uuid, out var face))
        {
            face = new StationFace(station);
            _radioFaces[station.Uuid] = face;
        }
        return face;
    }

    // ── a face ──

    /// <summary>
    /// A station's colours and its mark, the way home's radio card asks for them
    /// (HomeView.LoadStationFaceAsync): the station's raster mark paints the room first, then the mark
    /// itself is decoded at the largest size anything on this screen draws it. Written to the face, so a
    /// host or card that has moved on is not written.
    /// </summary>
    private async Task LoadFaceAsync(StationFace face, CancellationToken ct)
    {
        if (face.FaceAsked)
            return;
        face.FaceAsked = true;

        try
        {
            var answer = await RadioStationItem.LogoBytesAsync(face.Station, ct);
            if (ct.IsCancellationRequested)
                return;

            // Unanswered, or answered with no mark: the room keeps the colours the name chose. The walk is
            // asked again by the next build, which is the next reading.
            // The mark's main colour is read with the room: an essential card's picture is washed in it.
            if (answer.Answers(out var mark, out _) && mark is { Length: > 0 }
                && await Cancellable.RunAsync(() => (Room: CoverRoom.Of(mark, RoomLight.Stage), Tint: CoverColor.Dominant(mark)), ct)
                    is { Ran: true, Value: var painted }
                && !ct.IsCancellationRequested)
            {
                face.ShowRoom(painted.Room);
                face.ShowTint(painted.Tint);
            }

            var found = await RadioStationItem.LogoForAsync(face.Station, RadioMarkEdge());
            if (ct.IsCancellationRequested)
                return;
            face.ShowLogo(found);
        }
        catch (OperationCanceledException)
        {
            // Built again, or the view closed.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A station's site that fails to answer says nothing about the station. Its colour stands.
            RPM.Core.Diagnostics.Scope.Said("radio", $"face of {face.Station.Display}: {ex.GetType().Name}");
        }
    }

    /// <summary>
    /// An essential card's picture, the 16:9 one the admin chose for it, where the server lists one (see
    /// RadioState.CardAddress): fetched through the app's picture cache, where it is kept for thirty days
    /// under its stamped address, and decoded at the card's size. A station with none asks nothing.
    /// </summary>
    private async Task LoadCardPictureAsync(StationFace face, CancellationToken ct)
    {
        if (face.PictureAsked || RadioState.CardAddress(face.Station) is not { } address)
            return;
        face.PictureAsked = true;

        try
        {
            var answer = await RemoteImage.BytesAsync(address, ct);
            if (ct.IsCancellationRequested || !answer.Answers(out var bytes, out _) || bytes is not { Length: > 0 })
                return;

            var picture = await RemoteImage.DecodeArtAsync(bytes, RadioCardPictureEdge());
            if (!ct.IsCancellationRequested)
                face.ShowPicture(picture);
        }
        catch (OperationCanceledException)
        {
            // Built again, or the view closed.
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A picture that fails leaves the card as it is without one: the room and the logo.
            RPM.Core.Diagnostics.Scope.Said("radio", $"card picture of {face.Station.Display}: {ex.GetType().Name}");
        }
    }

    /// <summary>The pixel edge an essential card's picture is decoded at: the card's height, its short side,
    /// on this display, in steps of 64 so a small resize does not need another decode.</summary>
    private int RadioCardPictureEdge()
    {
        var raster = XamlRoot?.RasterizationScale is > 0 and var s ? s : 1;
        var drawn = Math.Max(_radioEssentialWidth, 240 * QueueScale) * 9 / 16 * raster;
        return (int)(Math.Ceiling(drawn / 64) * 64);
    }

    /// <summary>The pixel edge every mark on this screen is decoded at: the banner's, which is the largest
    /// any of them is drawn, on this display.</summary>
    private int RadioMarkEdge()
    {
        var raster = XamlRoot?.RasterizationScale is > 0 and var s ? s : 1;
        var drawn = Math.Max(_bannerHeight * 0.40, 160 * QueueScale) * raster;
        return (int)(Math.Ceiling(drawn / 64) * 64);
    }

    /// <summary>The line under a banner card's name: what the station says it is, or what Wikipedia says.
    /// Nothing is drawn where nothing is found, which is most stations.</summary>
    private static async Task LoadLineAsync(StationFace face, CancellationToken ct)
    {
        if (face.LineAsked)
            return;
        face.LineAsked = true;

        try
        {
            if (await RadioStationItem.BlurbAsync(face.Station, ct) is { Length: > 0 } says
                && !ct.IsCancellationRequested)
                face.ShowBlurb(says);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A site or an encyclopedia that fails to answer says nothing about the station.
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// What the tuned station announces, written to its face wherever it is on screen, and cleared from
    /// every other face. Raised by the tuner's changes, hopped onto this thread, and asked once by every
    /// build, because a song announced before the screen was built has no event coming.
    /// </summary>
    private void ShowWhatRadioPlays()
    {
        var radio = Radio;
        var tuned = radio.Current;
        var announced = radio.NowPlayingTitle;

        foreach (var face in _radioFaces.Values)
        {
            var isTuned = tuned is not null && face.Station.Is(tuned.Uuid);
            face.ShowPlaying(isTuned ? HomeView.Printable(announced, face.Station) : null);
        }

        SyncTunerPlayer();
    }

    /// <summary>
    /// Asks the station in front of the banner what it is playing, for the line under its name. Only the
    /// one in front, and not a station that is tuned (the tuner has its title already). Read again on the
    /// way back, because the station may have been tuned while the peek was out. Home's radio card asks the
    /// same way (HomeView.AskWhatIsOn), and the answer is held for a minute and a half
    /// (RadioStationItem.OnAirAsync).
    /// </summary>
    private async void AskRadioOnAir()
    {
        if (_radioBanner.Count == 0 || _radioFacesRun is not { } run)
            return;

        var face = _radioBanner[_radioFront];
        var ct = run.Token;
        if (IsTuned(face))
            return;

        try
        {
            var announced = HomeView.Printable(
                await RadioStationItem.OnAirAsync(face.Station, ct), face.Station);
            if (ct.IsCancellationRequested || IsTuned(face))
                return;
            face.ShowOnAir(announced);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A station that fails to answer says nothing about what is on it.
        }
        catch (OperationCanceledException)
        {
        }

        static bool IsTuned(StationFace face) => Radio.Current is { } now && face.Station.Is(now.Uuid);
    }

    // ── the banner ──

    /// <summary>
    /// Hands each host the face at its place: the station in front to the plate, the ones before and
    /// after it to the peeks (with two stations the other one peeks at both sides, as on the TV), nothing
    /// to a peek where the strip has no room for peeks. The chevrons and the dots show only with more
    /// than one station.
    /// </summary>
    private void ShowBanner()
    {
        var n = _radioBanner.Count;
        var peeks = n > 1 && _bannerPeek > 0;
        for (var i = 0; i < _bannerHosts.Length; i++)
        {
            var offset = i - BannerFrontHost;
            _bannerHosts[i].Show(n == 0 || (offset != 0 && !peeks)
                ? null
                : _radioBanner[(((_radioFront + offset) % n) + n) % n]);

            // Only the card in front drifts: the room is a few milliseconds of the drawing thread a frame,
            // and the cards beside it are dimmed and mostly hidden.
            _bannerHosts[i].Room.Drift = offset == 0;
        }

        var stepping = n > 1 ? Visibility.Visible : Visibility.Collapsed;
        _bannerBefore.Visibility = _bannerAfter.Visibility = stepping;
        RadioBannerDots.Visibility = stepping;
        PaintBannerDots();

        // Not a stop before the page has opened: it is not drawn yet (see ReadRadioAsync).
        if (_radioBannerKey is { } key)
            key.IsTabStop = n > 0 && _radioOpened;
        PlaceBanner();
    }

    /// <summary>The row of dots under the banner, one a station, the one in front lit: made again only
    /// when the number of stations changed, and lit on every step.</summary>
    private void PaintBannerDots()
    {
        var n = _radioBanner.Count;
        var scale = QueueScale;
        if (RadioBannerDots.Children.Count != n)
        {
            RadioBannerDots.Children.Clear();
            for (var i = 0; i < n; i++)
                RadioBannerDots.Children.Add(new Border
                {
                    Child = new Border { Background = StationWell.Ink(0xFFFFFFFF) },
                    IsHitTestVisible = false,
                });
        }

        // The TV's dots: a 7 point mark in a 16 point box, 7 apart, white, the others at 0.32.
        RadioBannerDots.Spacing = 7 * scale;
        for (var i = 0; i < n; i++)
        {
            var box = (Border)RadioBannerDots.Children[i];
            box.Width = box.Height = 16 * scale;
            var dot = (Border)box.Child;
            dot.Width = dot.Height = 7 * scale;
            dot.CornerRadius = new CornerRadius(3.5 * scale);
            dot.Opacity = i == _radioFront ? 1 : 0.32;
        }
    }

    /// <summary>
    /// Writes the three hosts' places from where a step has got to, home's banner's layout: the plate in
    /// the middle and drawn over the two it overlaps, each peeking card the plate's own card shown through
    /// a cut at the strip's end (the side of it nearest the edge), a little shorter than the plate and
    /// dimmed to three quarters as a card without the focus is. The three slide together.
    /// </summary>
    private void PlaceBanner()
    {
        if (_bannerWidth <= 0 || _bannerHosts[0] is null)
            return;

        var shift = RadioBannerShift;
        var peekTop = (_bannerHeight - _bannerPeekHeight) / 2;

        var before = _bannerHosts[0];
        before.Place(_bannerPeekInset + shift, peekTop, dim: 0.25);
        before.Cut(new Windows.Foundation.Rect(0, 0, _bannerPeek, _bannerPeekHeight));

        var front = _bannerHosts[BannerFrontHost];
        front.Place((_bannerStrip - _bannerWidth) / 2 + shift, 0, dim: 0);
        front.Cut(null);

        var after = _bannerHosts[2];
        after.Place(_bannerStrip - _bannerPeekInset - _bannerWidth + shift, peekTop, dim: 0.25);
        after.Cut(new Windows.Foundation.Rect(_bannerWidth - _bannerPeek, 0, _bannerPeek, _bannerPeekHeight));

        Canvas.SetZIndex(before.Root, 1);
        Canvas.SetZIndex(after.Root, 1);
        Canvas.SetZIndex(front.Root, 2);
        Canvas.SetZIndex(_bannerBefore, 3);
        Canvas.SetZIndex(_bannerAfter, 3);
    }

    /// <summary>Left or Right on the banner's card: the cards change at once, the next one in front, and
    /// the strip slides in from the side it came from, as home's banner and the TV's radio step. It wraps.
    /// False where there is nothing to step to, and the remote bounces.</summary>
    private bool StepRadioBanner(int way)
    {
        var n = _radioBanner.Count;
        if (n < 2)
            return false;

        _radioFront = (((_radioFront + way) % n) + n) % n;
        _bannerFrom = way * RadioBannerSlide * QueueScale;
        _bannerT = 0;
        ShowBanner();
        AskRadioOnAir();
        return true;
    }

    /// <summary>One frame of the banner's step, and of the wheel's turn.</summary>
    private void TickRadio(double dt)
    {
        if (_bannerT < 1)
        {
            _bannerT = Math.Min(1, _bannerT + dt / (RadioBannerSlideMs / 1000.0));
            PlaceBanner();
        }

        // The page fading in at its opening. Ticked here rather than with the chrome's faders, as it is
        // radio's own.
        _radioOpenFade?.Tick(dt);

        TickRadioWheel(dt);
        TickTuner();
    }

    /// <summary>A press on a banner card: the one in front is tuned, a peeking one comes in
    /// front.</summary>
    private void BannerHost_Tapped(int offset)
    {
        if (offset == 0)
            TuneBannerFront();
        else
            StepRadioBanner(Math.Sign(offset));
    }

    private void TuneBannerFront()
    {
        if (_radioBanner.Count > 0)
            TuneFromRadio(_radioBanner[_radioFront].Station);
    }

    /// <summary>A station chosen anywhere on radio: tuned, and said so along the foot, as home does
    /// (Home_StationRequested). A station puts nothing on the deck, so the screen stays.</summary>
    private void TuneFromRadio(RadioStation station)
    {
        Radio.Tune(station);
        Announced?.Invoke(Loc.Format("Radio_TunedTo", station.Display));
    }

    /// <summary>
    /// A station's menu, for a held OK or the Menu key on any station card: the banner's card in front,
    /// the essential and favourite stations, and the search's results (see RemoteLine). Play does what OK
    /// on the card does (<paramref name="play"/>: the search's also closes it), and the second entry keeps
    /// the station in the favourites or lets it go, as the tuner's heart does. The TV's radio has the same
    /// two (Radio.kt, openMenu). Built at this view's size, unshown, for the host to open.
    /// </summary>
    private MenuFlyout StationMenu(RadioStation station, Action play)
    {
        var favorites = Radio.Favorites;
        var kept = favorites.Contains(station.Uuid);
        var menu = new MenuFlyout();
        menu.Items.Add(MenuEntry(Loc.Get("Radio_PlayStation"), play));

        // Not on a shared collection, whose saved stations are its owner's, read only (the TV's openMenu).
        if (!Radio.Saved.Mine)
            return ForThisView(menu);

        menu.Items.Add(MenuEntry(
            Loc.Get(kept ? "Tv_Radio_RemoveFavorite" : "Tv_Radio_AddFavorite"),
            () =>
            {
                favorites.Toggle(station);
                RPM.Core.Diagnostics.Scope.Said(
                    "radio", $"{(kept ? "removed from" : "added to")} favourites from its menu: {station.Display}");
            }));
        return ForThisView(menu);
    }

    /// <summary>
    /// The saved stations radio shows have changed under it: a shared collection's owner's were read. The
    /// favourites row is built from them, and the tuner's list and hearts read them again.
    /// </summary>
    private void SavedStationsChanged()
    {
        if (_radioLastReading is not null)
            BuildFavoritesRow();
        _tunerModel?.SavedChanged();
        RepaintTunerRows();
        RefocusIfLost();
    }

    // ── the remote ──

    /// <summary>Where the focus starts on radio: the banner's card, else the first card of a row.</summary>
    private Control? RadioFocusTarget()
    {
        // Nothing before the page has opened: it is not drawn yet. The opening gives the focus when it shows
        // the page (see OpenRadioAsync).
        if (!_radioOpened)
            return null;
        if (_radioBannerKey is { IsTabStop: true } key)
            return key;
        if (_radioEssentialCards.Count > 0)
            return _radioEssentialCards[0].Root;
        return _radioFavoriteCards.Count > 0 ? _radioFavoriteCards[0].Root : null;
    }

    /// <summary>
    /// Radio's own Up and Down, past what the search by layout finds.
    ///
    /// <list type="bullet">
    /// <item>Down from the banner goes to the mode keys, which unfold for it, and Up from the row of cards
    /// under them goes back to them (the essential stations, or the favourites where there is no essential
    /// row): folded away, they are no part of the search by layout, as on the TV (upToModes).</item>
    /// <item>An Up or Down that would pass over the banner lands on the banner's card: from a row's outer
    /// cards nothing on the banner shares their column, and the search by layout would go past it to the
    /// corner key. Home keeps the same rule (HomeView.OverBanner). Above and below are read off each
    /// element's middle against the banner's edges.</item>
    /// </list>
    /// </summary>
    private Control? RadioOverBanner(FrameworkElement from, FocusNavigationDirection direction, Control? next)
    {
        if (direction == FocusNavigationDirection.Down && ReferenceEquals(from, _radioBannerKey)
            && RadioModesStop() is { } modes)
            return modes;
        if (direction == FocusNavigationDirection.Up && UnderRadioModes(from) && RadioModesStop() is { } back)
            return back;

        if (_radioBannerKey is not { IsTabStop: true } key || ReferenceEquals(from, key)
            || direction is not (FocusNavigationDirection.Up or FocusNavigationDirection.Down)
            || RadioBanner.Visibility != Visibility.Visible)
            return next;

        var top = RadioBanner.TransformToVisual(Root).TransformPoint(default).Y;
        var bottom = top + RadioBanner.ActualHeight;
        var fromMiddle = MiddleOf(from);

        var passes = direction == FocusNavigationDirection.Up
            ? fromMiddle > bottom && (next is null || MiddleOf(next) < top)
            : fromMiddle < top && (next is null || MiddleOf(next) > bottom);
        return passes ? key : next;

        double MiddleOf(FrameworkElement element) =>
            element.TransformToVisual(Root).TransformPoint(default).Y + element.ActualHeight / 2;
    }

    /// <summary>Whether an element is a card of the row right under the mode keys: the essential stations,
    /// or the favourites where no essential row is shown.</summary>
    private bool UnderRadioModes(FrameworkElement from)
    {
        var essential = _radioEssentialCards.Count > 0 && RadioEssentialScroll.Visibility == Visibility.Visible;
        return essential
            ? Inside(from, RadioEssentialRow)
            : Inside(from, RadioFavoritesRow);
    }

    // ── sizes ──

    /// <summary>
    /// Radio's sizes at the collection's scale: the banner laid out as home's (HomeBanner, at this view's
    /// scale), the rows' cards (four essential and six favourites across), the headings, and the wheel,
    /// the search and the tuner, which are sized here too because they are one screen's.
    /// </summary>
    private void SizeRadio(double scale)
    {
        var width = LibraryLayer.ActualWidth > 0 ? LibraryLayer.ActualWidth : Root.ActualWidth;
        var height = LibraryLayer.ActualHeight > 0 ? LibraryLayer.ActualHeight : Root.ActualHeight;
        if (width <= 1)
            return;

        var inset = LibraryEdgeInset;
        RadioContent.Margin = new Thickness(inset, HomeTopPad, inset, 34 * scale);
        var strip = Math.Max(320, width - inset * 2);

        // The banner, as home's and the TV's: the plate min(0.68 of the strip, 760) wide and 352 high in
        // the middle, and where 124 or more is left at each side, the cards before and after it peeking out
        // there, 330 high, cut 24 under the plate's edge, and moved in from the strip's end where a cut as
        // wide as the plate still leaves room. With less room there are no peeks, and the plate takes the
        // strip up to 760. All at this view's scale.
        var widest = HomeBanner.Widest * scale;
        var shared = Math.Min(strip * HomeBanner.Share, widest);
        var sideRoom = Math.Max(0, (strip - shared) / 2);
        var peeks = sideRoom >= HomeBanner.LeastPeek * scale;
        var bite = HomeBanner.Bite * scale;

        _bannerStrip = strip;
        _bannerWidth = peeks ? shared : Math.Min(strip, widest);
        _bannerHeight = Math.Min(HomeBanner.Height * scale, height * 0.45);
        _bannerPeekHeight = Math.Max(0, _bannerHeight - HomeBanner.PeekDrop * scale);
        _bannerPeek = peeks ? Math.Min(sideRoom + bite, _bannerWidth) : 0;
        _bannerPeekInset = peeks ? Math.Max(0, sideRoom + bite - _bannerWidth) : 0;

        RadioBanner.Height = _bannerHeight;
        // Cut at the strip's ends, for the peeks, but not above and below, where the card in front grows past
        // the banner's edges while it has the remote's focus (FocusLift.CardGrow).
        var grown = _bannerHeight * (FocusLift.CardGrow - 1) / 2;
        RadioBanner.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, -grown, strip, _bannerHeight + (2 * grown)) };
        for (var i = 0; i < _bannerHosts.Length; i++)
            _bannerHosts[i]?.Size(_bannerWidth, i == BannerFrontHost ? _bannerHeight : _bannerPeekHeight, scale);
        if (_radioBannerKey is { } key)
        {
            key.Width = _bannerWidth;
            key.Height = _bannerHeight;
            key.Margin = new Thickness((strip - _bannerWidth) / 2, 0, 0, 0);
            key.CornerRadius = new CornerRadius(12 * scale);
        }

        // The chevrons, 15 in a 44 box, 4 in from the strip's ends; the dots 30 under the banner. Built
        // with the banner's hosts (see BuildRadio).
        if (_bannerBefore is not null)
        {
            foreach (var chevron in new[] { _bannerBefore, _bannerAfter })
            {
                chevron.FontSize = 15 * scale;
                chevron.Width = 44 * scale;
            }
            _bannerBefore.Margin = new Thickness(4 * scale, 0, 0, 0);
            _bannerAfter.Margin = new Thickness(0, 0, 4 * scale, 0);
            RadioBannerDots.Margin = new Thickness(0, 30 * scale, 0, 0);

            // A strip that gained or lost the room for peeks hands them their faces again.
            ShowBanner();
        }

        // The mode keys under the banner span the strip too.
        _radioModes?.Size(strip, scale);

        // The rows.
        var gap = 22 * scale;
        var essential = (strip - gap * 3) / 4;
        var favorite = (strip - gap * 5) / 6;
        _radioEssentialWidth = essential;
        RadioEssentialRow.Spacing = RadioFavoritesRow.Spacing = gap;
        foreach (var card in _radioEssentialCards)
            card.Size(essential, scale);
        foreach (var card in _radioFavoriteCards)
            card.Size(favorite, scale);

        var heading = new Thickness(0, 30 * scale, 0, 12 * scale);
        RadioEssentialHeading.FontSize = RadioFavoritesHeading.FontSize = 22 * scale;
        RadioEssentialHeading.Margin = RadioFavoritesHeading.Margin = heading;
        RadioEssentialNote.FontSize = RadioFavoritesNote.FontSize = 18 * scale;   // the TV's couch size

        SizeRadioWheel(scale, height);
        SizeRadioSearch(scale, width, height);
        SizeTuner();
    }

    /// <summary>Radio's scroller moved: the mini player goes on a scroll down, by the rule home's and the
    /// wall's scrollers keep (see Collection_Scrolled).</summary>
    private void RadioScroll_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        var offset = RadioScroll.VerticalOffset;
        var moved = offset - _radioScrollAt;
        _radioScrollAt = offset;
        if (RadioUp && Math.Abs(moved) > 0.5)
            Collection_Scrolled(moved);
    }

    private double _radioScrollAt;

    // ── closing what is open over radio ──

    /// <summary>Closes radio's wheel or its search, whichever is open, for Back. Names what it closed, or
    /// null where neither was open.</summary>
    public string? CloseRadioOverlay()
    {
        if (RadioWheelOpen)
        {
            ShowRadioWheel(false);
            return "wheel";
        }
        if (RadioSearchOpen)
        {
            ShowRadioSearch(false);
            return "search";
        }
        return null;
    }

    /// <summary>Closes both at once, for the collection going down or crossing away from radio.</summary>
    private void CloseRadioOverlays()
    {
        ShowRadioWheel(false);
        ShowRadioSearch(false);
    }
}
