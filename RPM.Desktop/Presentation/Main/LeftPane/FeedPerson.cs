using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RPM.Core.Cloud;
using Windows.Foundation;
using Windows.UI;

namespace RPM.Desktop.Presentation.Main.LeftPane;

/// <summary>
/// The top of a person's page in the Feed view, as on the phones' profile page: the banner, the photo over
/// its foot (a gold ring for a supporter), the name with the supporter's heart, the @username under it, the
/// developers' pill for one of rpm's developers, the badge, their description (bio), the size of the
/// collection, when they joined, and what they are playing. Sizes are the phone's (<c>ProfileScreen.kt</c>).
///
/// <para>A developer's name is drawn in the developers' colour with their mark after it, in place of the
/// supporter's gold; a supporter who is a developer keeps the gold heart and ring.</para>
/// </summary>
internal static class FeedPerson
{
    /// <summary>The banner's height. The phone's is 190 with the status bar under it; this is what shows.</summary>
    private const double BannerTall = 150;
    private const double PhotoEdge = 120;

    /// <summary>How far the photo's centre stands above the banner's foot.</summary>
    private const double PhotoLift = 14;

    private static readonly Color Gold = Color.FromArgb(0xFF, 0xEB, 0xC6, 0x5A);

    /// <param name="below">What stands under the rest: the friend keys on someone else's page, or the line
    /// that says they are blocked. Null for none.</param>
    /// <param name="onMention">Opens the page of the person an @mention in the description names, by
    /// username, as in a post.</param>
    public static FrameworkElement Top(RpmPersonProfile person, FrameworkElement? below, Action<string>? onMention)
    {
        var top = new StackPanel { Margin = new Thickness(0, 0, 0, 4) };
        top.Children.Add(BannerAndPhoto(person));

        var nameRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 8, 0, 0),
        };
        if (Presence(person) is { } online)
            nameRow.Children.Add(Dot(online));
        nameRow.Children.Add(new TextBlock
        {
            Text = person.DisplayName,
            FontSize = FeedType.PageTitle,
            FontWeight = FontWeights.SemiBold,
            Foreground = person.Developer ? new SolidColorBrush(FeedCards.Developer)
                : person.Supporter ? new SolidColorBrush(Gold)
                : FeedCards.White(0xFF),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        if (person.Supporter)
            nameRow.Children.Add(FeedCards.Glyph("\uF004", 16, new SolidColorBrush(Gold)));
        if (person.Developer)
            nameRow.Children.Add(FeedCards.DeveloperMark(15));
        top.Children.Add(nameRow);

        if (person.Username is { Length: > 0 } username)
        {
            top.Children.Add(new TextBlock
            {
                Text = "@" + username,
                FontSize = FeedType.Body,
                Foreground = FeedCards.White(0xAA),
                HorizontalAlignment = HorizontalAlignment.Center,
                IsTextSelectionEnabled = true,
            });
        }

        if (person.Developer)
        {
            var pill = DeveloperPill();
            pill.Margin = new Thickness(0, 6, 0, 0);
            top.Children.Add(pill);
        }

        if (ProfileBadges.NameOf(person.Badge) is { } badge)
        {
            var pill = BadgePill(badge, ProfileBadges.ColourOf(person.BadgeColour));
            pill.Margin = new Thickness(0, 6, 0, 0);
            top.Children.Add(pill);
        }

        if (Bio(person.Bio, onMention) is { } bio)
            top.Children.Add(bio);

        if (Counts(person.Counts) is { } counts)
        {
            top.Children.Add(new TextBlock
            {
                Text = counts,
                FontSize = FeedType.Meta,
                FontWeight = FontWeights.SemiBold,
                Foreground = FeedCards.White(0x88),
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 6, 0, 0),
            });
        }
        if (person.CreatedAt > 0)
        {
            var since = DateTimeOffset.FromUnixTimeMilliseconds(person.CreatedAt).LocalDateTime
                .ToString("MMMM yyyy", System.Globalization.CultureInfo.CurrentCulture);
            top.Children.Add(new TextBlock
            {
                Text = Loc.Format("Rpm_Profile_MemberSince", since),
                FontSize = FeedType.Meta,
                Foreground = FeedCards.White(0x88),
                HorizontalAlignment = HorizontalAlignment.Center,
            });
        }

        if (person.Listening is { } now)
        {
            var row = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 16, 0, 4),
            };
            row.Children.Add(FeedCards.Glyph("\uF04B", 11, FeedCards.White(0xFF)));
            row.Children.Add(new TextBlock
            {
                Text = Loc.Format("Rpm_Profile_NowPlaying", now.Title, now.Artist),
                FontSize = FeedType.Body,
                Foreground = FeedCards.White(0xEE),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            top.Children.Add(row);
        }
        if (below is not null)
        {
            below.Margin = new Thickness(0, 12, 0, 0);
            top.Children.Add(below);
        }
        return top;
    }

    /// <summary>The online dot's state: what the server says on someone else's page, and the reader's own
    /// switch on their own page, at once (on: green, as they are here; off: no dot). Null draws no dot.</summary>
    private static bool? Presence(RpmPersonProfile person)
    {
        if (person.UserId != App.Services.GetRequiredService<AuthService>().UserId)
            return person.Online;
        return PresenceBeat.Shares switch
        {
            true => true,
            false => null,
            // Not read yet: the server's answer says whether the switch is on.
            null => person.Online is null ? null : true,
        };
    }

    private static readonly Color OnlineGreen = Color.FromArgb(0xFF, 0x34, 0xC7, 0x59);

    /// <summary>The dot left of the name: green while the person uses rpm, white at 35 % when not.</summary>
    private static FrameworkElement Dot(bool online)
    {
        var dot = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = online ? new SolidColorBrush(OnlineGreen) : FeedCards.White(0x59),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = Loc.Get(online ? "Rpm_Profile_PresenceOnline" : "Rpm_Profile_PresenceOffline");
        ToolTipService.SetToolTip(dot, label);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dot, label);
        return dot;
    }

    /// <summary>The banner with the photo standing over its foot: the uploaded picture, or the photo of the
    /// artist the person is playing when they chose that. Otherwise the plate is left plain.</summary>
    private static FrameworkElement BannerAndPhoto(RpmPersonProfile person)
    {
        var block = new Grid { Height = BannerTall + PhotoEdge / 2 - PhotoLift };

        var banner = new Grid
        {
            Height = BannerTall,
            VerticalAlignment = VerticalAlignment.Top,
            CornerRadius = new CornerRadius(12),
            Background = FeedCards.White(0x14),
        };
        // Fetched by AvatarPicture, which sends the app key the API asks for and fills the plate from the
        // middle. A plain BitmapImage sends no key, and the API refuses it.
        var api = App.Services.GetRequiredService<RpmCommunityClient>().BaseAddress;
        if (person.BannerFollowsListening)
        {
            // The photo of the artist the person is playing. Nothing playing leaves the plate plain, as
            // on the phones.
            if (person.Listening is { Artist.Length: > 0 } now)
            {
                var picture = new AvatarPicture { CornerRadius = new CornerRadius(12) };
                banner.Children.Add(picture);
                _ = ShowArtistAsync(picture, now.Artist, now.Album);
            }
        }
        else if (person.HasBanner && api is not null)
        {
            banner.Children.Add(new AvatarPicture
            {
                CornerRadius = new CornerRadius(12),
                Source = new Uri(api, RpmCommunityClient.BannerPath(person.UserId, person.BannerUpdatedAt)),
            });
        }
        block.Children.Add(banner);

        var photo = new Grid
        {
            Width = PhotoEdge,
            Height = PhotoEdge,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        photo.Children.Add(FeedCards.Photo(person.UserId, person.HasAvatar, person.AvatarUpdatedAt, person.DisplayName, PhotoEdge));
        photo.Children.Add(new Ellipse
        {
            Stroke = person.Supporter ? new SolidColorBrush(Gold) : FeedCards.White(0x33),
            StrokeThickness = person.Supporter ? 3 : 2,
        });
        block.Children.Add(photo);
        return block;
    }

    /// <summary>The banner's width at the widest pane, for ranking an artist's photos by shape.</summary>
    private const double BannerWide = 404;

    /// <summary>
    /// Puts the artist's best photo for the banner's shape on <paramref name="picture"/>: the same ranking
    /// the home screen's banner uses (<see cref="ArtistPortraits.BestForAsync"/>), for a plate with nothing
    /// over it. The first address is used; a failed lookup leaves the plate plain.
    /// </summary>
    private static async Task ShowArtistAsync(AvatarPicture picture, string artist, string? album)
    {
        HearRechosen();
        var banner = new ArtistBanner(picture, artist, album is { Length: > 0 } ? album : null);
        lock (Banners)
        {
            Banners.RemoveAll(kept => !kept.Picture.TryGetTarget(out var live) || live.Parent is null);
            Banners.Add(banner);
        }

        if (await BannerAddressAsync(banner) is { } address)
        {
            banner.Address = address;
            picture.Source = address;
        }
    }

    /// <summary>The address of the artist's best photo for the banner's shape, or null where there is none or
    /// the lookup failed.</summary>
    private static async Task<string?> BannerAddressAsync(ArtistBanner banner)
    {
        var scene = RPM.Core.Art.ArtScene.FromPanel(BannerWide, BannerTall, 0, BannerWide, BannerWide);
        try
        {
            return (await ArtistPortraits.BestForAsync(banner.Artist, banner.Album, scene, most: 4))
                       .Answers(out var framing, out _)
                ? framing.Urls.FirstOrDefault()
                : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            // No photo: the plate stays plain.
            return null;
        }
    }

    /// <summary>A banner that shows an artist's photo: the frame it is in, which artist and record it is of,
    /// and the address it shows. The frame is held weakly; a page that has gone takes its banner with it.
    /// <see cref="Address"/> and <see cref="Asked"/> are read and written on the UI thread only.</summary>
    private sealed class ArtistBanner(AvatarPicture picture, string artist, string? album)
    {
        public WeakReference<AvatarPicture> Picture { get; set; } = new(picture);
        public string Artist { get; } = artist;
        public string? Album { get; } = album;
        public string? Address { get; set; }

        /// <summary>The newest ask for a photo, so an older ask that finishes later changes nothing.</summary>
        public int Asked { get; set; }
    }

    /// <summary>The banners built, by the person pages that drew them. Pruned of banners whose page has gone
    /// each time one is added. Locked, because <see cref="ArtistPortraits.Rechosen"/> reads it from a worker
    /// thread.</summary>
    private static readonly List<ArtistBanner> Banners = [];

    private static int _hearing;

    /// <summary>Subscribes to <see cref="ArtistPortraits.Rechosen"/> once. The banners are static and live as
    /// long as the app, so the subscription is never removed.</summary>
    private static void HearRechosen()
    {
        if (Interlocked.Exchange(ref _hearing, 1) == 0)
            ArtistPortraits.Rechosen += OnPortraitRechosen;
    }

    /// <summary>Raised on a worker thread. Each banner of the artist asks again on its own UI thread.</summary>
    private static void OnPortraitRechosen(string artist)
    {
        List<ArtistBanner> mine;
        lock (Banners)
            mine = Banners.Where(b => RPM.Fingerprint.Catalog.NameMatch.Same(b.Artist, artist)).ToList();
        foreach (var banner in mine)
            if (banner.Picture.TryGetTarget(out var picture))
                picture.DispatcherQueue.TryEnqueue(() => _ = RechooseAsync(banner));
    }

    /// <summary>
    /// The artist's photo was chosen from a partial artwork answer, and the whole answer is kept now. The
    /// banner asks again. A different photo is read first, put under the one shown, and the one shown fades
    /// out, so the banner is never blank (a frame given a new address empties itself while it downloads).
    /// </summary>
    private static async Task RechooseAsync(ArtistBanner banner)
    {
        var asked = ++banner.Asked;
        if (await BannerAddressAsync(banner) is not { } address || address == banner.Address
            || asked != banner.Asked)
            return;

        if (!banner.Picture.TryGetTarget(out var shown) || shown.Parent is not Panel || banner.Address is null)
        {
            if (banner.Picture.TryGetTarget(out var bare))
                bare.Source = address;
            banner.Address = address;
            return;
        }

        if (!(await RemoteImage.LoadAsync(address)).Answers(out var bitmap, out _) || bitmap is null
            || asked != banner.Asked || shown.Parent is not Panel still)
            return;

        var next = new AvatarPicture { CornerRadius = shown.CornerRadius, Source = bitmap };
        still.Children.Insert(still.Children.IndexOf(shown), next);
        banner.Picture = new WeakReference<AvatarPicture>(next);
        banner.Address = address;
        new Dissolve(shown, "feed banner").To(0, TimeSpan.FromMilliseconds(FullerAnswer.Ms), () => still.Children.Remove(shown));
    }

    /// <summary>The description under the badge, centred: the post's text (<see cref="FeedCards.PostText"/>),
    /// so an @mention in it is drawn and pressed as in a post, but a size larger, as the phones draw it. Null
    /// when the person wrote none.</summary>
    private static TextBlock? Bio(string? bio, Action<string>? onMention)
    {
        if (string.IsNullOrWhiteSpace(bio))
            return null;
        var text = FeedCards.PostText(bio, selectable: true, onMention);
        text.FontSize = FeedType.Subject;
        text.Foreground = FeedCards.White(0xD9);
        text.TextAlignment = TextAlignment.Center;
        text.HorizontalAlignment = HorizontalAlignment.Center;
        text.Margin = new Thickness(16, 10, 16, 2);
        return text;
    }

    /// <summary>"1,610 albums, 23,329 tracks", grouped as the reader's language groups thousands. Null
    /// when the person's app has not sent its counts.</summary>
    private static string? Counts(RpmCollectionCounts? counts)
    {
        if (counts is not { Albums: > 0 })
            return null;
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var records = counts.Albums == 1 ? Loc.Get("Stats_AlbumsOne") : Loc.Format("Stats_Albums", counts.Albums.ToString("N0", culture));
        var tracks = counts.Tracks == 1 ? Loc.Get("Rpm_Profile_TracksOne") : Loc.Format("Rpm_Queue_Count", counts.Tracks.ToString("N0", culture));
        return Loc.Format("Rpm_Library_CountsJoin", records, tracks);
    }

    /// <summary>The pill under a developer's name: the code mark and "rpm developer" in the developers'
    /// colour, on a faint wash of it, as the phones draw it (<c>DeveloperPill</c>).</summary>
    private static FrameworkElement DeveloperPill()
    {
        var colour = FeedCards.Developer;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 7 };
        row.Children.Add(FeedCards.Glyph("\uF121", 11, new SolidColorBrush(colour)));
        row.Children.Add(new TextBlock
        {
            Text = Loc.Get("Profile_Developer"),
            FontSize = FeedType.Body,
            FontWeight = FontWeights.SemiBold,
            Foreground = new SolidColorBrush(colour),
            VerticalAlignment = VerticalAlignment.Center,
        });
        return new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Color.FromArgb(0x24, colour.R, colour.G, colour.B)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x99, colour.R, colour.G, colour.B)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 5, 12, 5),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = row,
        };
    }

    /// <summary>A badge under the name: its name in italics on a pill in the badge's colour, lit along a
    /// diagonal band, as the phones draw it (<c>BadgePill</c>).</summary>
    private static FrameworkElement BadgePill(string name, Color colour)
    {
        var dark = Mix(colour, Color.FromArgb(0xFF, 0, 0, 0), 0.35);
        var light = Mix(colour, Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0.55);
        var face = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(1, 0) };
        face.GradientStops.Add(Stop(dark, 0.55, 0));
        face.GradientStops.Add(Stop(colour, 0.60, 0.30));
        face.GradientStops.Add(Stop(light, 0.70, 0.42));
        face.GradientStops.Add(Stop(colour, 0.60, 0.52));
        face.GradientStops.Add(Stop(dark, 0.55, 1));
        var rim = new LinearGradientBrush { StartPoint = new Point(0, 1), EndPoint = new Point(1, 0) };
        rim.GradientStops.Add(Stop(colour, 0.70, 0));
        rim.GradientStops.Add(Stop(light, 1, 0.45));
        rim.GradientStops.Add(Stop(colour, 0.70, 1));
        return new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = face,
            BorderBrush = rim,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 4, 14, 4),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Text = name,
                FontSize = FeedType.Body,
                FontStyle = Windows.UI.Text.FontStyle.Italic,
                Foreground = new SolidColorBrush(Mix(colour, Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF), 0.8)),
            },
        };
    }

    private static GradientStop Stop(Color colour, double alpha, double offset) =>
        new() { Color = Color.FromArgb((byte)Math.Round(alpha * 255), colour.R, colour.G, colour.B), Offset = offset };

    private static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        0xFF,
        (byte)Math.Round(a.R + (b.R - a.R) * t),
        (byte)Math.Round(a.G + (b.G - a.G) * t),
        (byte)Math.Round(a.B + (b.B - a.B) * t));
}
