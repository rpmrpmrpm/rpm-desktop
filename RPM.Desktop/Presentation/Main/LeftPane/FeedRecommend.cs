using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Cloud;
using RPM.Core.Models;
using RPM.Desktop.Presentation.Main.LeftPane.Models;
using Windows.Foundation;

namespace RPM.Desktop.Presentation.Main.LeftPane;

/// <summary>
/// Recommendations: a post that carries a song, an album or a radio station (<see cref="RpmRecommend"/>),
/// with an optional note. This draws the item block a card shows in place of the song line, works out what
/// a press on it does for this reader, and holds the compose step (a flyout) that sends one.
///
/// <para>A press on the item plays the song when the reader has it, else opens its album when the reader
/// has that, else does nothing and the block has no press state; an album opens the reader's own copy; a
/// station plays, from the station the post carries (stream included). The reader's copy is looked for
/// after the card is drawn, off the UI thread, and the block becomes a key once it is found.</para>
///
/// <para>Where Recommend is offered: the song menus (<c>TrackMenuFactory</c> and the library table's row
/// menu), the album menu (<c>AlbumMenuFactory</c>), a station row's menu in the radio pane, and the key
/// at the top of the reader's own Recommendations tab, which offers what is playing. A playlist cannot be
/// recommended yet: the server refuses the kind, and no menu offers it.</para>
///
/// <para>A server older than recommendations refuses an empty note (400) and keeps a note as a plain post,
/// without the item. The second is caught by the answer carrying no recommendation: the post is deleted at
/// once and the flyout says the page is not ready yet, so no half recommendation stays up.</para>
/// </summary>
internal static class FeedRecommend
{
    /// <summary>The recommendations' mark: Font Awesome's bullhorn. Thumbs up is the vote keys'.</summary>
    public const string Bullhorn = "\uF0A1";

    private const string Antenna = "\uF519";

    /// <summary>The cover or logo on an item block.</summary>
    private const double Edge = 56;

    private static RpmCommunityClient Community => App.Services.GetRequiredService<RpmCommunityClient>();
    private static AuthService Auth => App.Services.GetRequiredService<AuthService>();
    private static LibraryService Library => App.Services.GetRequiredService<LibraryService>();

    /// <summary>An item asked for a record in the collection on screen: raised with its folder. The Feed view
    /// passes it on as its own <c>AlbumRequested</c>.</summary>
    public static event Action<string>? AlbumRequested;

    /// <summary>A recommendation was posted. The reader's own page puts it at the top of its All posts and
    /// Recommendations lists, where they are loaded.</summary>
    public static event Action<RpmPost>? Posted;

    /// <summary>Whether Recommend can be offered: only a signed-in reader has a page to post on.</summary>
    public static bool Available => Auth.UserId is { Length: > 0 };

    // ── what can be recommended ──

    /// <summary>A song from the collection, as the listening line names it: the track artist, else the album
    /// artist.</summary>
    public static RpmRecommend? Of(TrackInfo track) =>
        track.Title is { Length: > 0 } title
            ? RpmRecommend.Of(new RpmSong(
                string.IsNullOrWhiteSpace(track.Artist) ? track.AlbumArtist ?? "" : track.Artist, title, track.Album ?? ""))
            : null;

    public static RpmRecommend Of(RPM.Core.Radio.RadioStation station) =>
        RpmRecommend.Of(CloudListenedStation.Of(station));

    /// <summary>A record of the collection on screen, by its folder: the album artist, the title and the
    /// year its tracks give. Read off the UI thread. Null when no track there names the album.</summary>
    public static async Task<RpmRecommend?> OfFolderAsync(string folder)
    {
        try
        {
            return await Task.Run(() =>
            {
                var shelf = Library.Shelf;
                return Library.Read(shelf, "a record to recommend", db =>
                {
                    var tracks = db.FolderTracks(folder);
                    var named = tracks.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t.Album));
                    if (named is null)
                        return null;
                    var artist = string.IsNullOrWhiteSpace(named.AlbumArtist) ? named.Artist ?? "" : named.AlbumArtist;
                    var year = tracks.Count == 0 ? 0 : (int)tracks.Max(t => t.Year);
                    return RpmRecommend.Of(new RpmAlbumRef(artist, named.Album!, year));
                }).Match<RpmRecommend?>(found => found, _ => null);
            });
        }
        catch (InvalidOperationException)
        {
            // The library closed while it was read.
            return null;
        }
    }

    /// <summary>What plays on this computer now, as a recommendation: the station on air, else the song.</summary>
    public static RpmRecommend? Playing()
    {
        if (App.Services.GetRequiredService<RadioService>().Current is { } station)
            return Of(station);
        return FeedPlaying.Now() is { } song ? RpmRecommend.Of(song) : null;
    }

    // ── the item block ──

    /// <summary>The block a recommendation card draws: the kicker ("Recommends a song"), then the cover or
    /// logo beside the item's names. It becomes a key once the reader's copy is found (see the class).</summary>
    public static FrameworkElement Block(RpmRecommend recommend)
    {
        var face = Face(recommend, out var cover);
        var host = new Border { Child = face };
        _ = FillAsync(host, face, cover, recommend);
        return host;
    }

    private static async Task FillAsync(Border host, FrameworkElement face, Image? cover, RpmRecommend recommend)
    {
        if (cover is not null)
            _ = ShowCoverAsync(cover, recommend);
        var press = await PressAsync(recommend);
        if (press is null)
            return;
        host.Child = null;
        var key = FeedCards.Pressable(face, press, Name(recommend));
        key.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (key is ContentControl content)
            content.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        host.Child = key;
        if (recommend.Station?.ToStation() is { } station)
            host.ContextFlyout = SaveMenu(station);
    }

    private static Task ShowCoverAsync(Image cover, RpmRecommend recommend) => recommend switch
    {
        { Song: { } song } => FeedCovers.ShowAsync(cover, song.Artist, song.Album),
        { Album: { } album } => FeedCovers.ShowAsync(cover, album.Artist, album.Title),
        _ => Task.CompletedTask,
    };

    /// <summary>A station on a card or in someone's favourites, right-clicked: save it among the reader's own
    /// stations.</summary>
    internal static MenuFlyout SaveMenu(RPM.Core.Radio.RadioStation station)
    {
        var menu = new MenuFlyout();
        menu.Items.Add(FeedCards.MenuItem("Radio_Save", "\uF004", () =>
        {
            var favorites = App.Services.GetRequiredService<RadioService>().Favorites;
            if (!favorites.Contains(station.Uuid))
                favorites.Add(station);
            return Task.CompletedTask;
        }));
        return menu;
    }

    /// <summary>The kicker and the item, without a press. <paramref name="cover"/> is the picture to fill for
    /// a song or an album; null for a station, whose logo is set here.</summary>
    private static FrameworkElement Face(RpmRecommend recommend, out Image? cover)
    {
        var stack = new StackPanel { Spacing = 6 };
        var kicker = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        kicker.Children.Add(FeedCards.Glyph(Bullhorn, 10, FeedCards.White(0xAA)));
        kicker.Children.Add(new TextBlock
        {
            Text = Loc.Get(recommend.Kind switch
            {
                RpmRecommend.AlbumKind => "Rpm_Profile_RecommendsAlbum",
                RpmRecommend.StationKind => "Rpm_Profile_RecommendsStation",
                _ => "Rpm_Profile_RecommendsSong",
            }),
            FontSize = FeedType.Meta,
            Foreground = FeedCards.White(0xAA),
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(kicker);

        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        FrameworkElement picture;
        if (recommend.Station is { } station)
        {
            cover = null;
            picture = Logo(station.ToStation(), Edge);
        }
        else
        {
            cover = new Image();
            picture = FeedCards.CoverFrame(cover, Edge);
        }
        row.Children.Add(picture);
        var (title, second, third) = Lines(recommend);
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(Line(title, FeedType.Subject, 0xFF, semibold: true));
        if (second.Length > 0)
            names.Children.Add(Line(second, FeedType.Body, 0x99));
        if (third.Length > 0)
            names.Children.Add(Line(third, FeedType.Meta, 0x77));
        Grid.SetColumn(names, 1);
        row.Children.Add(names);
        stack.Children.Add(row);
        return stack;
    }

    /// <summary>The item's names: a song's title, artist and album; an album's title, artist and year; a
    /// station's name and country.</summary>
    internal static (string Title, string Second, string Third) Lines(RpmRecommend recommend) => recommend switch
    {
        { Kind: RpmRecommend.SongKind, Song: { } song } => (song.Title, song.Artist, song.Album),
        { Kind: RpmRecommend.AlbumKind, Album: { } album } =>
            (album.Title, album.Artist, album.Year > 0 ? album.Year.ToString(System.Globalization.CultureInfo.CurrentCulture) : ""),
        { Kind: RpmRecommend.StationKind, Station: { } station } => (station.Name, station.Country ?? "", ""),
        _ => ("", "", ""),
    };

    /// <summary>The item in one line, for a quote of the post it is on (the Replies tab).</summary>
    internal static string Name(RpmRecommend recommend)
    {
        var (title, second, _) = Lines(recommend);
        return recommend.Kind == RpmRecommend.StationKind || second.Length == 0
            ? title
            : Loc.Format("Rpm_Profile_NowPlaying", title, second);
    }

    private static TextBlock Line(string text, double size, byte alpha, bool semibold = false) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = semibold ? FontWeights.SemiBold : FontWeights.Normal,
        Foreground = FeedCards.White(alpha),
        TextTrimming = TextTrimming.CharacterEllipsis,
        MaxLines = 1,
    };

    /// <summary>A station's logo on the dark well the radio pane draws, or the antenna while it has none or
    /// it does not load.</summary>
    /// <remarks>
    /// <para><b>The logo is the one the radio pane shows for the station</b>
    /// (<see cref="RadioStationItem.LogoForAsync(RPM.Core.Radio.RadioStation)"/>): rpm's own copy first, then the
    /// directory's addresses. The favicon stored with a recommendation or a favourite is only the directory's
    /// address when it was sent, and it is empty for many stations that rpm has a logo for.</para>
    /// <para><paramref name="station"/> is null for a row that names nothing playable. That row keeps the
    /// antenna.</para>
    /// </remarks>
    internal static FrameworkElement Logo(RPM.Core.Radio.RadioStation? station, double edge)
    {
        var frame = new Grid
        {
            Width = edge,
            Height = edge,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0x22, 0, 0, 0)),
            BorderBrush = FeedCards.White(0x22),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Top,
        };
        var mark = FeedCards.Glyph(Antenna, edge * 0.36, FeedCards.White(0x44));
        frame.Children.Add(mark);
        if (station is not null)
            _ = WearLogoAsync(frame, mark, station);
        return frame;
    }

    /// <summary>Puts the station's logo in <paramref name="frame"/> over the antenna, once it is found. A
    /// station with no logo, or one that could not be fetched now, keeps the antenna.</summary>
    private static async Task WearLogoAsync(Grid frame, FrameworkElement mark, RPM.Core.Radio.RadioStation station)
    {
        var asked = await RadioStationItem.LogoForAsync(station);
        if (!asked.Answers(out var found, out _) || found.Picture is null)
            return;

        frame.Children.Add(new Image
        {
            Source = found.Picture,
            Stretch = Stretch.Uniform,
            Margin = new Thickness(4),
        });
        mark.Visibility = Visibility.Collapsed;
    }

    // ── what a press does ──

    /// <summary>What a press on the item does for this reader, or null when it does nothing.</summary>
    private static async Task<Action?> PressAsync(RpmRecommend recommend)
    {
        switch (recommend)
        {
            case { Kind: RpmRecommend.StationKind, Station: { } wire } when wire.ToStation() is { } station:
                return () => App.Services.GetRequiredService<RadioService>().Tune(station);
            case { Kind: RpmRecommend.SongKind, Song: { } song }:
                return await SongPressAsync(song.Artist, song.Title, song.Album);
            case { Kind: RpmRecommend.AlbumKind, Album: { } album }:
                return await FeedCovers.FolderOfAsync(album.Artist, album.Title) is { } folder
                    ? () => AlbumRequested?.Invoke(folder)
                    : null;
            default:
                return null;
        }
    }

    /// <summary>A song: play the reader's own copy; else open its album when the reader has that; else
    /// nothing.</summary>
    internal static async Task<Action?> SongPressAsync(string artist, string title, string album)
    {
        if (string.IsNullOrWhiteSpace(album) || Library.ShelfRoot is not { } root)
            return null;
        (string? Folder, TrackInfo? Track) found;
        try
        {
            found = await Task.Run(() =>
            {
                var shelf = Library.Shelf;
                return Library.Read(shelf, "a recommended song", db =>
                {
                    var folder = db.FindAlbumFolder(album, artist);
                    if (folder is null)
                        return (Folder: (string?)null, Track: (TrackInfo?)null);
                    var match = db.FolderTracks(folder).FirstOrDefault(t =>
                        string.Equals(t.Title?.Trim(), title.Trim(), StringComparison.OrdinalIgnoreCase));
                    return (Folder: folder, Track: match?.ToTrackInfo(root));
                }).Match(answer => answer, _ => (Folder: (string?)null, Track: (TrackInfo?)null));
            });
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        if (found.Track is { } track)
            return () => App.Services.GetRequiredService<RPaMpService>().AddTracks([track], play: true);
        return found.Folder is { } at ? () => AlbumRequested?.Invoke(at) : null;
    }

    /// <summary>Opens the album of a favourite or a recommendation, where the Feed view raised it.</summary>
    internal static void RequestAlbum(string folder) => AlbumRequested?.Invoke(folder);

    // ── the compose step ──

    /// <summary>Opens the compose step over the middle of <paramref name="over"/>: for a Recommend picked
    /// from a menu, which has closed by the time it is chosen.</summary>
    public static void ComposeOver(FrameworkElement over, RpmRecommend recommend)
    {
        var width = over.ActualWidth > 0 ? over.ActualWidth : 800;
        var height = over.ActualHeight > 0 ? over.ActualHeight : 600;
        Compose(over, recommend, new FlyoutShowOptions
        {
            Position = new Point(width / 2, height * 0.25),
            Placement = FlyoutPlacementMode.Bottom,
        });
    }

    /// <summary>
    /// The compose step: the item as the card draws it, a note (optional, up to
    /// <see cref="RpmCommunityClient.LongestPost"/> characters) and Recommend. Sent with the check for words
    /// that may offend, as the post box is (<see cref="FeedMayOffend"/>). Sent, it says so for a moment and
    /// closes; the post goes to the top of the reader's own page (<see cref="Posted"/>).
    /// </summary>
    public static void Compose(FrameworkElement anchor, RpmRecommend recommend, FlyoutShowOptions? at = null)
    {
        if (!Available || anchor.XamlRoot is null)
            return;
        var flyout = new Flyout();
        var stack = new StackPanel { Spacing = 10, Width = 320 };
        stack.Children.Add(Face(recommend, out var cover));
        if (cover is not null)
            _ = ShowCoverAsync(cover, recommend);

        var note = new TextBox
        {
            PlaceholderText = Loc.Get("Rpm_Profile_RecommendNote"),
            AcceptsReturn = true,
            TextWrapping = TextWrapping.Wrap,
            MaxLength = RpmCommunityClient.LongestPost,
            MinHeight = 64,
            MaxHeight = 140,
            IsSpellCheckEnabled = true,
            FontSize = FeedType.Body,
        };
        stack.Children.Add(note);

        var trouble = new TextBlock
        {
            FontSize = FeedType.Body,
            Foreground = FeedCards.White(0xAA),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        stack.Children.Add(trouble);

        var send = new RpmPrimaryButton { Content = Loc.Get("Rpm_Profile_RecommendSend"), HorizontalAlignment = HorizontalAlignment.Right };
        stack.Children.Add(send);
        send.Click += async (_, _) =>
        {
            send.IsEnabled = false;
            trouble.Visibility = Visibility.Collapsed;
            var outcome = await SendAsync(anchor.XamlRoot, recommend, note.Text.Trim());
            send.IsEnabled = true;
            switch (outcome)
            {
                case Outcome.Sent:
                    stack.Children.Clear();
                    stack.Children.Add(new TextBlock
                    {
                        Text = Loc.Get("Rpm_Profile_RecommendSent"),
                        FontSize = FeedType.Body,
                        Foreground = FeedCards.White(0xEE),
                        TextWrapping = TextWrapping.Wrap,
                    });
                    await Task.Delay(1600);
                    flyout.Hide();
                    break;
                case Outcome.Kept:
                    note.Focus(FocusState.Programmatic);
                    break;
                default:
                    trouble.Text = Loc.Get(outcome == Outcome.NotReady ? "Rpm_Profile_TabNotReady" : "Rpm_Profile_RecommendFailed");
                    trouble.Visibility = Visibility.Visible;
                    break;
            }
        };

        flyout.Content = stack;
        flyout.Opened += (_, _) => note.Focus(FocusState.Programmatic);
        flyout.ShowAt(anchor, at ?? new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
    }

    private enum Outcome
    {
        Sent,
        Kept,
        Failed,

        /// <summary>The server does not know recommendations yet.</summary>
        NotReady,
    }

    private static async Task<Outcome> SendAsync(XamlRoot? root, RpmRecommend recommend, string note)
    {
        RpmPost? post;
        try
        {
            post = await FeedMayOffend.SendAsync(root,
                check => Community.CreatePostAsync(note, null, check, recommend: recommend));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                       or RpmCommunityRejectedException or InvalidOperationException)
        {
            ListeningShare.Say($"recommendation not sent: {ex.GetType().Name}");
            return Outcome.Failed;
        }
        if (post is null)
            return Outcome.Kept;
        if (post.Recommend is null)
        {
            // A server older than recommendations kept the note as a plain post. It is taken back.
            ListeningShare.Say("recommendation: the server kept no item; the post is taken back");
            try
            {
                await Community.DeletePostAsync(post.PostId);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                           or RpmCommunityRejectedException or InvalidOperationException)
            {
                // It stays as a plain post; the reader can delete it from their page.
            }
            return Outcome.NotReady;
        }
        ListeningShare.Say($"recommendation sent: {recommend.Kind} {Name(recommend)}");
        Posted?.Invoke(post);
        return Outcome.Sent;
    }

    // ── the key on the reader's own Recommendations tab ──

    /// <summary>The key at the top of the reader's own Recommendations tab: a flyout with "Recommend what's
    /// playing" and how to recommend anything else on the desktop (right-click it).</summary>
    public static FrameworkElement SomethingKey()
    {
        var key = new RpmButton { Content = Loc.Get("Rpm_Profile_RecommendSomething"), HorizontalAlignment = HorizontalAlignment.Left };
        key.Click += (_, _) =>
        {
            var flyout = new Flyout();
            var stack = new StackPanel { Spacing = 10, Width = 300 };
            var playing = Playing();
            var now = new RpmPrimaryButton
            {
                Content = Loc.Get("Rpm_Profile_RecommendPlaying"),
                IsEnabled = playing is not null,
                HorizontalAlignment = HorizontalAlignment.Left,
            };
            now.Click += (_, _) =>
            {
                flyout.Hide();
                if (playing is not null)
                    Compose(key, playing);
            };
            stack.Children.Add(now);
            if (playing is not null)
            {
                stack.Children.Add(new TextBlock
                {
                    Text = Name(playing),
                    FontSize = FeedType.Meta,
                    Foreground = FeedCards.White(0x99),
                    TextTrimming = TextTrimming.CharacterEllipsis,
                });
            }
            stack.Children.Add(new TextBlock
            {
                Text = Loc.Get("Rpm_Profile_RecommendHowDesktop"),
                FontSize = FeedType.Body,
                Foreground = FeedCards.White(0xBB),
                TextWrapping = TextWrapping.Wrap,
            });
            flyout.Content = stack;
            flyout.ShowAt(key, new FlyoutShowOptions { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft });
        };
        return key;
    }
}
