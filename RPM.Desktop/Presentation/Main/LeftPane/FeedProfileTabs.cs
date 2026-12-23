using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RPM.Core.Cloud;
using RPM.Desktop.Presentation.Dialogs.Controls;

namespace RPM.Desktop.Presentation.Main.LeftPane;

/// <summary>
/// The five tabs of a person's page, under the top and above what the page lists: All posts, Reviews,
/// Favourites, Replies and Recommendations, in that order, as on the phones. The strip is the inline
/// <see cref="RailTabStrip"/> in its compact mode (the label on the chosen tab only, every tab named in a
/// tooltip), because five labels do not fit the pane's column.
///
/// <para>Each tab has its own panel in the page's one scroller and its own list, read the first time the tab
/// is picked and kept while the page is open. Only the shown tab's list is <c>Active</c>, so only it asks for
/// more pages as the scroller nears the foot. Every page opens on All posts.</para>
///
/// <para>A server older than the tabs: the replies and favourites routes answer 404, which reads as null and
/// shows <c>Rpm_Profile_TabNotReady</c>; the feed ignores <c>show</c>, so the Reviews tab filters reviews out
/// of the whole feed and keeps paging through it, and the Recommendations tab finds none and stops
/// (<see cref="RpmFeedPage.Only"/>). Kinds this build does not know are never drawn
/// (<see cref="RpmFeedPage.Known"/>).</para>
/// </summary>
internal sealed class PersonTabs
{
    public const string All = "all";
    public const string Reviews = "reviews";
    public const string Favorites = "favorites";
    public const string Replies = "replies";
    public const string Recommendations = "recommendations";

    private static RpmCommunityClient Community => App.Services.GetRequiredService<RpmCommunityClient>();

    private readonly bool _own;
    private bool _active;

    public PersonTabs(string userId, bool own, ScrollViewer scroller)
    {
        _own = own;
        Strip = new RailTabStrip(
            new(All, "Rpm_Profile_TabAll", "\uF1EA"),
            new(Reviews, "Rpm_Profile_TabReviews", "\uF005"),
            new(Favorites, "Rpm_Profile_TabFavorites", "\uF004"),
            new(Replies, "Rpm_Profile_TabReplies", "\uF3E5"),
            new(Recommendations, "Rpm_Profile_TabRecommendations", FeedRecommend.Bullhorn))
        {
            Compact = true,
            // As wide as the post cards under it, so the strip lines up with their edges.
            Fills = true,
            Margin = new Thickness(0, 0, 0, 2),
        };

        AllPanel = Panel(out var allQuiet);
        AllList = new FeedList(AllPanel, scroller, allQuiet,
            before => Community.GetPersonFeedAsync(userId, before, RpmCommunityClient.LongestPersonFeedPage),
            everyone: false, own ? "Rpm_Profile_FeedEmptyOwn" : "Rpm_Profile_FeedEmpty", postMenus: true);

        var reviews = Panel(out var reviewsQuiet);
        ReviewsList = new FeedList(reviews, scroller, reviewsQuiet,
            async before => (await Community.GetPersonFeedAsync(userId, before, RpmCommunityClient.LongestPersonFeedPage,
                show: RpmFeedShow.Reviews))?.Only(RpmFeedItem.ReviewKind),
            everyone: false, own ? "Rpm_Profile_ReviewsEmptyOwn" : "Rpm_Profile_ReviewsEmpty", postMenus: false,
            failedKey: "Rpm_Profile_TabNotReady");

        var favorites = new StackPanel { Spacing = 12 };
        FavoritesTab = new FeedFavorites(favorites, userId, own);

        var replies = Panel(out var repliesQuiet);
        RepliesList = new FeedReplyList(replies, scroller, repliesQuiet, userId,
            own ? "Rpm_Profile_RepliesEmptyOwn" : "Rpm_Profile_RepliesEmpty");

        var recommendations = Panel(out var recommendationsQuiet);
        if (own)
            recommendations.Children.Insert(0, FeedRecommend.SomethingKey());
        RecommendationsList = new FeedList(recommendations, scroller, recommendationsQuiet,
            async before => (await Community.GetPersonFeedAsync(userId, before, RpmCommunityClient.LongestPersonFeedPage,
                show: RpmFeedShow.Recommendations))?.Only(RpmFeedItem.RecommendationKind, endWhenMixed: true),
            everyone: false, own ? "Rpm_Profile_RecommendationsEmptyOwn" : "Rpm_Profile_RecommendationsEmpty",
            postMenus: true, failedKey: "Rpm_Profile_TabNotReady");

        Body = new StackPanel();
        foreach (var (key, panel) in new (string, FrameworkElement)[]
                 {
                     (All, AllPanel), (Reviews, reviews), (Favorites, favorites), (Replies, replies),
                     (Recommendations, recommendations),
                 })
        {
            Body.Children.Add(panel);
            Strip.Register(key, panel);
        }
        // Picked before the tabs listen: the page reads All posts itself, once the profile says the
        // person is not blocked.
        Strip.Select(All);
        Strip.SelectionChanged += _ => Picked();
    }

    private void Picked()
    {
        Activate();
        _ = ReadShownAsync();
    }

    /// <summary>The strip, which the page puts under its top.</summary>
    public RailTabStrip Strip { get; }

    /// <summary>The tabs' panels, one shown at a time, which the page puts under the strip.</summary>
    public StackPanel Body { get; }

    /// <summary>The All posts panel: the reader's own post box goes at its top.</summary>
    public StackPanel AllPanel { get; }

    public FeedList AllList { get; }
    public FeedList ReviewsList { get; }
    public FeedList RecommendationsList { get; }
    public FeedReplyList RepliesList { get; }
    public FeedFavorites FavoritesTab { get; }

    /// <summary>The three lists of feed cards, to wire their presses once.</summary>
    public IEnumerable<FeedList> FeedLists => [AllList, ReviewsList, RecommendationsList];

    /// <summary>A tab's panel: the line that says it is empty or not ready, then its cards.</summary>
    private static StackPanel Panel(out TextBlock quiet)
    {
        var panel = new StackPanel { Spacing = 12 };
        quiet = new TextBlock
        {
            FontSize = FeedType.Body,
            Foreground = FeedCards.White(0x88),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        panel.Children.Add(quiet);
        return panel;
    }

    /// <summary>Whether the page is on top. Only the shown tab's list then follows the scroller.</summary>
    public bool Active
    {
        get => _active;
        set
        {
            _active = value;
            Activate();
        }
    }

    private void Activate()
    {
        var shown = Strip.Current;
        AllList.Active = _active && shown == All;
        ReviewsList.Active = _active && shown == Reviews;
        RecommendationsList.Active = _active && shown == Recommendations;
        RepliesList.Active = _active && shown == Replies;
    }

    /// <summary>The person, once their profile is read: whose name the Favourites tab says, and whether the
    /// reader's own switch is on. Blocked either way, the strip and the tabs are hidden, and the page shows the
    /// blocked line alone, as before the tabs.</summary>
    public void Show(RpmPersonProfile? person)
    {
        FavoritesTab.PersonName = person?.DisplayName ?? "";
        FavoritesTab.Shares = person?.SharesFavorites ?? false;
        var hidden = person?.Blocked == true;
        Strip.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
        Body.Visibility = hidden ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Reads the shown tab the first time it is shown.</summary>
    public Task ReadShownAsync() => Strip.Current switch
    {
        Reviews when !ReviewsList.Started => ReviewsList.ReadAsync(),
        Recommendations when !RecommendationsList.Started => RecommendationsList.ReadAsync(),
        Replies when !RepliesList.Started => RepliesList.ReadAsync(),
        Favorites when !FavoritesTab.Started => FavoritesTab.ReadAsync(),
        All when !AllList.Started => AllList.ReadAsync(),
        _ => Task.CompletedTask,
    };

    /// <summary>Forgets every tab, so each is read again when it is next shown: the person was blocked or
    /// unblocked.</summary>
    public void Reset()
    {
        AllList.Clear();
        ReviewsList.Clear();
        RecommendationsList.Clear();
        RepliesList.Clear();
        FavoritesTab.Clear();
    }

    /// <summary>A post changed elsewhere (its thread): every tab that shows it draws it again.</summary>
    public void Update(RpmPost post)
    {
        foreach (var list in FeedLists)
            list.Update(post);
    }

    /// <summary>A post deleted here leaves every tab.</summary>
    public void Remove(string postId)
    {
        foreach (var list in FeedLists)
            list.RemovePost(postId);
    }

    /// <summary>A post the reader just wrote on their own page, at the top of the tabs that show it, where
    /// they were read already.</summary>
    public void Prepend(RpmPost post)
    {
        if (!_own)
            return;
        if (AllList.Started)
            AllList.Prepend(post);
        if (post.Recommend is not null && RecommendationsList.Started)
            RecommendationsList.Prepend(post);
    }
}

/// <summary>
/// The Replies tab: the replies the person wrote, newest first. Each says who it answered ("Replied to
/// {0}": the parent reply's author, else the post's), quotes the post in two lines (with its song or its
/// recommended item), and draws the reply with its votes, which work in place. A press on it opens the
/// post's thread on its owner's page.
///
/// <para>Paging follows <see cref="FeedList"/>: a ticket per read, one further page at a time, and only
/// while <see cref="Active"/>. A page can come back empty while there is a next one (deleted replies are
/// left out after the read); up to five such pages are read in a row.</para>
/// </summary>
internal sealed class FeedReplyList
{
    private const double MoreWithin = 600;
    private const int EmptyPagesInARow = 5;

    private static RpmCommunityClient Community => App.Services.GetRequiredService<RpmCommunityClient>();
    private static AuthService Auth => App.Services.GetRequiredService<AuthService>();

    private readonly Panel _column;
    private readonly ScrollViewer _scroller;
    private readonly TextBlock _quiet;
    private readonly string _userId;
    private readonly string _emptyKey;
    private readonly List<(string Key, FrameworkElement Card)> _entries = [];
    private readonly Dictionary<string, int> _votesSent = [];
    private int _newest;
    private bool _readingMore;
    private long? _next;
    private bool _active;

    public FeedReplyList(Panel column, ScrollViewer scroller, TextBlock quiet, string userId, string emptyKey)
    {
        _column = column;
        _scroller = scroller;
        _quiet = quiet;
        _userId = userId;
        _emptyKey = emptyKey;
        _scroller.ViewChanged += (_, _) => MoreIfShort();
        _column.SizeChanged += (_, _) => MoreIfShort();
    }

    /// <summary>A name or photo was pressed, carrying the person's id.</summary>
    public event Action<string>? PersonRequested;

    /// <summary>A reply was pressed: open the thread it is in.</summary>
    public event Action<RpmAuthoredReply>? ThreadRequested;

    /// <summary>An @mention in a reply was pressed, carrying the username it names.</summary>
    public event Action<string>? MentionRequested;

    public DateTimeOffset ReadAt { get; private set; }

    public bool Started => ReadAt != default || _entries.Count > 0;

    public bool Active
    {
        get => _active;
        set
        {
            _active = value;
            if (value)
                MoreIfShort();
        }
    }

    public async Task ReadAsync()
    {
        var ticket = ++_newest;
        ReadAt = DateTimeOffset.UtcNow;
        var page = await ReadPageAsync(null);
        if (ticket != _newest)
            return;
        if (page is null)
        {
            ReadAt = default;
            if (_entries.Count == 0)
                Quiet("Rpm_Profile_TabNotReady");
            return;
        }
        foreach (var (_, card) in _entries)
            _column.Children.Remove(card);
        _entries.Clear();
        _votesSent.Clear();
        _next = page.Next;
        Add(page.Known);
        Quiet(_entries.Count == 0 && _next is null ? _emptyKey : null);
        if (_entries.Count == 0 && _next is not null)
            await MoreAsync();
    }

    private async Task<RpmAuthoredReplyPage?> ReadPageAsync(long? before)
    {
        try
        {
            return await Community.GetPersonRepliesAsync(_userId, before);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or RpmCommunityRejectedException
                                       or System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private async Task MoreAsync()
    {
        if (_readingMore || _next is null)
            return;
        _readingMore = true;
        try
        {
            var ticket = _newest;
            for (var empty = 0; _next is { } before && empty < EmptyPagesInARow; empty++)
            {
                var page = await ReadPageAsync(before);
                if (ticket != _newest || page is null)
                    return;
                _next = page.Next;
                var known = _entries.Select(e => e.Key).ToHashSet();
                var added = page.Known.Where(i => !known.Contains(KeyOf(i))).ToList();
                Add(added);
                if (added.Count > 0)
                    break;
            }
            if (_entries.Count == 0 && _next is null)
                Quiet(_emptyKey);
        }
        finally
        {
            _readingMore = false;
        }
        MoreIfShort();
    }

    private void MoreIfShort()
    {
        if (_active && _next is not null && _entries.Count > 0
            && _scroller.ScrollableHeight - _scroller.VerticalOffset < MoreWithin)
            _ = MoreAsync();
    }

    /// <summary>Empties the list, so the next show reads it again.</summary>
    public void Clear()
    {
        _newest++;
        foreach (var (_, card) in _entries)
            _column.Children.Remove(card);
        _entries.Clear();
        _votesSent.Clear();
        _next = null;
        ReadAt = default;
        Quiet(null);
    }

    private void Quiet(string? key)
    {
        _quiet.Text = key is null ? "" : Loc.Get(key);
        _quiet.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string KeyOf(RpmAuthoredReply item) => item.Reply!.PostId + "/" + item.Reply.ReplyId;

    private void Add(IEnumerable<RpmAuthoredReply> items)
    {
        foreach (var item in items)
        {
            var card = Card(item);
            _entries.Add((KeyOf(item), card));
            _column.Children.Add(card);
        }
    }

    private FrameworkElement Card(RpmAuthoredReply item)
    {
        var reply = item.Reply!;
        var post = item.Post!;
        var me = Auth.UserId;
        var stack = new StackPanel { Spacing = 8 };

        var answers = item.AnswersName is { Length: > 0 } named ? named : Loc.Get("Community_DeletedUser");
        var context = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        context.Children.Add(FeedCards.Glyph("\uF3E5", 10, FeedCards.White(0x99)));
        context.Children.Add(new TextBlock
        {
            Text = Loc.Format("Rpm_Profile_RepliedTo", answers),
            FontSize = FeedType.Meta,
            Foreground = FeedCards.White(0xAA),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        });
        stack.Children.Add(context);

        // The post, quoted short: its words in two lines, and its song or its recommended item.
        var quote = new StackPanel { Spacing = 2 };
        if (!string.IsNullOrWhiteSpace(post.Body))
        {
            quote.Children.Add(new TextBlock
            {
                Text = post.Body.Trim(),
                FontSize = FeedType.Body,
                Foreground = FeedCards.White(0x99),
                TextWrapping = TextWrapping.Wrap,
                MaxLines = 2,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
        }
        var itemLine = post.Recommend is { Drawable: true } recommend ? FeedRecommend.Name(recommend)
            : post.Song is { } song ? FeedCards.SongLine(song)
            : null;
        if (itemLine is not null)
        {
            var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            line.Children.Add(FeedCards.Glyph(post.Recommend is not null ? FeedRecommend.Bullhorn : "\uF04B", 9, FeedCards.White(0x88)));
            line.Children.Add(new TextBlock
            {
                Text = itemLine,
                FontSize = FeedType.Meta,
                Foreground = FeedCards.White(0x88),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            });
            quote.Children.Add(line);
        }
        if (quote.Children.Count > 0)
        {
            stack.Children.Add(new Border
            {
                BorderBrush = FeedCards.White(0x33),
                BorderThickness = new Thickness(2, 0, 0, 0),
                Padding = new Thickness(10, 0, 0, 0),
                Child = quote,
            });
        }

        // The reply as the thread draws it: photo, name and time, the words, the votes.
        var name = reply.AuthorDeleted ? Loc.Get("Community_DeletedUser") : reply.AuthorName;
        Action? open = reply.AuthorDeleted || reply.UserId == _userId ? null : () => PersonRequested?.Invoke(reply.UserId);
        var words = new StackPanel { Spacing = 4 };
        words.Children.Add(FeedCards.Pressable(
            FeedCards.Byline(name, reply.CreatedAt, reply.AuthorSupporter, reply.AuthorDeveloper), open, name));
        words.Children.Add(FeedCards.PostText(reply.Body, selectable: false, username => MentionRequested?.Invoke(username)));
        var votes = new VoteKeys(me is { Length: > 0 } && reply.UserId != me,
            value => _ = VoteAsync(item, value));
        votes.Show(reply.Ups, reply.Downs, reply.MyVote);
        words.Children.Add(votes);

        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var photo = FeedCards.Pressable(
            FeedCards.Photo(reply.AuthorDeleted ? null : reply.UserId, reply.HasAvatar, 0, name, 28), open, name);
        photo.VerticalAlignment = VerticalAlignment.Top;
        row.Children.Add(photo);
        Grid.SetColumn(words, 1);
        row.Children.Add(words);
        stack.Children.Add(row);

        var card = FeedCards.Card(stack, new Thickness(14, 12, 14, 2));
        card.Tapped += (_, e) =>
        {
            if (FeedCards.InsideKey(e.OriginalSource as DependencyObject, card))
                return;
            ThreadRequested?.Invoke(item);
        };
        _votes[KeyOf(item)] = votes;
        return card;
    }

    private readonly Dictionary<string, VoteKeys> _votes = [];

    private async Task VoteAsync(RpmAuthoredReply item, int value)
    {
        var key = KeyOf(item);
        var sent = _votesSent[key] = _votesSent.GetValueOrDefault(key) + 1;
        try
        {
            var reply = item.Reply!;
            if (await Community.VoteReplyAsync(item.OwnerId, reply.PostId, reply.ReplyId, value) is not { } answer)
                return;
            if (_votesSent.GetValueOrDefault(key) != sent)
                return;
            if (_votes.TryGetValue(key, out var keys))
                keys.Show(answer.Ups, answer.Downs, answer.MyVote);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                       or RpmCommunityRejectedException or InvalidOperationException)
        {
            // Signed out, offline or refused: the counts stay.
        }
    }
}

/// <summary>
/// The Favourites tab: the songs, albums and radio stations the person hearted, in three sections, each
/// left out when empty, from one call (<see cref="RpmCommunityClient.GetPersonFavoritesAsync"/>). "Show all"
/// under a section that has more reads the rest of it into the section.
///
/// <para>Favourites are private until the person turns them on. On someone else's page a person who has
/// not says so ("{0} hasn't shared their favourites."). On the reader's own page the switch stands at the
/// top while it is off, with what it does, and at the foot while it is on. Turning it on sets it on the
/// server, sends every heart this computer holds (<see cref="FavoritesPublisher"/>), then reads the tab.</para>
///
/// <para>A song plays when the reader has it, else opens its album when the reader has that; an album opens
/// the reader's own copy; a station plays from what the answer carries, and its menu saves it among the
/// reader's own stations.</para>
/// </summary>
internal sealed class FeedFavorites
{
    /// <summary>How many further pages "Show all" reads into a section at most.</summary>
    private const int ShowAllPages = 10;

    private const double SongCover = 40;
    private const double AlbumCover = 96;

    private static RpmCommunityClient Community => App.Services.GetRequiredService<RpmCommunityClient>();

    private readonly StackPanel _panel;
    private readonly string _userId;
    private readonly bool _own;
    private int _newest;
    private bool _switching;

    public FeedFavorites(StackPanel panel, string userId, bool own)
    {
        _panel = panel;
        _userId = userId;
        _own = own;
    }

    /// <summary>The person's name, for "{0} hasn't shared their favourites."</summary>
    public string PersonName { get; set; } = "";

    /// <summary>Whether the reader's own switch is on, as their profile last said.</summary>
    public bool Shares { get; set; }

    public DateTimeOffset ReadAt { get; private set; }

    public bool Started => ReadAt != default;

    public void Clear()
    {
        _newest++;
        ReadAt = default;
        _panel.Children.Clear();
    }

    public async Task ReadAsync()
    {
        var ticket = ++_newest;
        ReadAt = DateTimeOffset.UtcNow;
        RpmFavorites? favorites;
        try
        {
            favorites = await Community.GetPersonFavoritesAsync(_userId);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or RpmCommunityRejectedException
                                       or System.Text.Json.JsonException)
        {
            favorites = null;
        }
        if (ticket != _newest)
            return;
        _panel.Children.Clear();
        if (favorites is null)
        {
            ReadAt = default;
            _panel.Children.Add(Quiet(Loc.Get("Rpm_Profile_TabNotReady")));
            return;
        }
        if (!favorites.Shown)
        {
            if (_own)
                _panel.Children.Add(Switch(on: false));
            else
                _panel.Children.Add(Quiet(Loc.Format("Rpm_Profile_FavoritesHidden", PersonName)));
            return;
        }
        if (favorites.Empty)
            _panel.Children.Add(Quiet(Loc.Get(_own ? "Rpm_Profile_FavoritesEmptyOwn" : "Rpm_Profile_FavoritesEmpty")));

        if (favorites.Songs is { Items.Count: > 0 } songs)
        {
            var rows = new StackPanel { Spacing = 6 };
            foreach (var song in songs.Items)
                rows.Children.Add(SongRow(song));
            _panel.Children.Add(Section("Rpm_Profile_FavoritesSongs", rows, songs.Next,
                async before => (await Community.GetPersonFavoriteSongsAsync(_userId, before)) is { } page
                    ? ((page.Items ?? []).Select(SongRow).ToList(), page.Next)
                    : null));
        }
        if (favorites.Albums is { Items.Count: > 0 } albums)
        {
            var tiles = new AlbumTiles();
            foreach (var album in albums.Items)
                tiles.Add(AlbumTile(album));
            _panel.Children.Add(Section("Rpm_Profile_FavoritesAlbums", tiles.Root, albums.Next,
                async before => (await Community.GetPersonFavoriteAlbumsAsync(_userId, before)) is { } page
                    ? ((page.Items ?? []).Select(AlbumTile).ToList(), page.Next)
                    : null,
                tiles.Add));
        }
        if (favorites.Stations?.Items?.Where(s => s.Station is not null).ToList() is { Count: > 0 } stations)
        {
            var rows = new StackPanel { Spacing = 6 };
            foreach (var station in stations)
                rows.Children.Add(StationRow(station));
            _panel.Children.Add(Section("Rpm_Profile_FavoritesStations", rows, favorites.Stations?.Next,
                async before => (await Community.GetPersonFavoriteStationsAsync(_userId, before)) is { } page
                    ? ((page.Items ?? []).Where(s => s.Station is not null).Select(StationRow).ToList(), page.Next)
                    : null));
        }
        if (_own)
            _panel.Children.Add(Switch(on: true));
    }

    private static TextBlock Quiet(string text) => new()
    {
        Text = text,
        FontSize = FeedType.Body,
        Foreground = FeedCards.White(0x88),
        TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>A section: its heading, its rows, and "Show all" while the server has more.</summary>
    /// <param name="more">Reads the page before a time into rows; null when it could not be read.</param>
    /// <param name="add">Puts a further row in the section; by default under the rows already there.</param>
    private static FrameworkElement Section(
        string headingKey, FrameworkElement rows, long? next,
        Func<long, Task<(List<FrameworkElement> Rows, long? Next)?>> more, Action<FrameworkElement>? add = null)
    {
        var section = new StackPanel { Spacing = 8 };
        section.Children.Add(new TextBlock
        {
            Text = Loc.Get(headingKey),
            FontSize = FeedType.Section,
            FontWeight = FontWeights.SemiBold,
            Foreground = FeedCards.White(0xDD),
        });
        section.Children.Add(rows);
        add ??= row => (rows as Panel)?.Children.Add(row);
        if (next is { } first)
        {
            var showAll = new RpmLink { Content = Loc.Get("Rpm_Profile_ShowAll"), FontSize = FeedType.Body, HorizontalAlignment = HorizontalAlignment.Left };
            var before = (long?)first;
            showAll.Click += async (_, _) =>
            {
                showAll.IsEnabled = false;
                for (var pages = 0; before is { } at && pages < ShowAllPages; pages++)
                {
                    (List<FrameworkElement> Rows, long? Next)? page;
                    try
                    {
                        page = await more(at);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                                   or RpmCommunityRejectedException or System.Text.Json.JsonException)
                    {
                        page = null;
                    }
                    if (page is not { } read)
                        break;
                    foreach (var row in read.Rows)
                        add(row);
                    before = read.Next;
                }
                showAll.IsEnabled = true;
                showAll.Visibility = before is null ? Visibility.Collapsed : Visibility.Visible;
            };
            section.Children.Add(showAll);
        }
        return section;
    }

    private static FrameworkElement SongRow(RpmFavoriteSong song)
    {
        var cover = new Image();
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(FeedCards.CoverFrame(cover, SongCover));
        var names = Names(song.Title, song.Artist, null);
        Grid.SetColumn(names, 1);
        row.Children.Add(names);
        _ = FeedCovers.ShowAsync(cover, song.Artist, song.Album);
        return Pressed(row, () => FeedRecommend.SongPressAsync(song.Artist, song.Title, song.Album),
            FeedPlaying.Line(new RpmSong(song.Artist, song.Title, song.Album)));
    }

    private static FrameworkElement AlbumTile(RpmFavoriteAlbum album)
    {
        var cover = new Image();
        var tile = new StackPanel { Spacing = 4, Width = AlbumCover };
        tile.Children.Add(FeedCards.CoverFrame(cover, AlbumCover));
        tile.Children.Add(Names(album.Title, album.Artist,
            album.Year > 0 ? album.Year.ToString(System.Globalization.CultureInfo.CurrentCulture) : null));
        _ = FeedCovers.ShowAsync(cover, album.Artist, album.Title);
        return Pressed(tile, async () => await FeedCovers.FolderOfAsync(album.Artist, album.Title) is { } folder
            ? () => FeedRecommend.RequestAlbum(folder)
            : null, album.Title);
    }

    private static FrameworkElement StationRow(RpmFavoriteStation favorite)
    {
        var wire = favorite.Station!;
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.Children.Add(FeedRecommend.Logo(wire.ToStation(), SongCover));
        var names = Names(wire.Name, wire.Country ?? "", null);
        Grid.SetColumn(names, 1);
        row.Children.Add(names);
        if (wire.ToStation() is not { } station)
            return row;
        var key = FeedCards.Pressable(row, () => App.Services.GetRequiredService<RadioService>().Tune(station), wire.Name);
        key.HorizontalAlignment = HorizontalAlignment.Stretch;
        if (key is ContentControl content)
            content.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        key.ContextFlyout = FeedRecommend.SaveMenu(station);
        return key;
    }

    private static StackPanel Names(string title, string second, string? third)
    {
        var names = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        names.Children.Add(new TextBlock
        {
            Text = title,
            FontSize = FeedType.Body,
            FontWeight = FontWeights.SemiBold,
            Foreground = FeedCards.White(0xEE),
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxLines = 1,
        });
        if (second.Length > 0)
            names.Children.Add(new TextBlock { Text = second, FontSize = FeedType.Meta, Foreground = FeedCards.White(0x99), TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1 });
        if (third is { Length: > 0 })
            names.Children.Add(new TextBlock { Text = third, FontSize = FeedType.Meta, Foreground = FeedCards.White(0x77) });
        return names;
    }

    /// <summary>A row that becomes a key once the reader's own copy is found; until then, and when there is
    /// none, it is plain and has no press state.</summary>
    private static FrameworkElement Pressed(FrameworkElement face, Func<Task<Action?>> find, string name)
    {
        var host = new Border { Child = face };
        _ = MakeKeyAsync();
        return host;

        async Task MakeKeyAsync()
        {
            if (await find() is not { } press)
                return;
            host.Child = null;
            var key = FeedCards.Pressable(face, press, name);
            key.HorizontalAlignment = HorizontalAlignment.Stretch;
            if (key is ContentControl content)
                content.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            host.Child = key;
        }
    }

    /// <summary>The switch on the reader's own Favourites tab, with what it does.</summary>
    private FrameworkElement Switch(bool on)
    {
        var words = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        words.Children.Add(new TextBlock
        {
            Text = Loc.Get("Rpm_Profile_FavoritesShare"),
            FontSize = FeedType.Body,
            FontWeight = FontWeights.SemiBold,
            Foreground = FeedCards.White(0xEE),
            TextWrapping = TextWrapping.Wrap,
        });
        words.Children.Add(new TextBlock
        {
            Text = Loc.Get("Rpm_Profile_FavoritesShareHint"),
            FontSize = FeedType.Meta,
            Foreground = FeedCards.White(0x99),
            TextWrapping = TextWrapping.Wrap,
        });
        var trouble = new TextBlock
        {
            FontSize = FeedType.Body,
            Foreground = FeedCards.White(0xAA),
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        words.Children.Add(trouble);

        var toggle = new ToggleSwitch { OnContent = "", OffContent = "", MinWidth = 0, IsOn = on, VerticalAlignment = VerticalAlignment.Center };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toggle, Loc.Get("Rpm_Profile_FavoritesShare"));
        toggle.Toggled += async (_, _) =>
        {
            if (_switching)
                return;
            var want = toggle.IsOn;
            toggle.IsEnabled = false;
            trouble.Visibility = Visibility.Collapsed;
            RpmPersonProfile? own;
            try
            {
                own = await Community.SetSharesFavoritesAsync(want);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                           or RpmCommunityRejectedException or InvalidOperationException
                                           or System.Text.Json.JsonException)
            {
                own = null;
            }
            if (own is null)
            {
                // Not sent, or a server without the switch: it goes back to where it was.
                _switching = true;
                toggle.IsOn = !want;
                _switching = false;
                toggle.IsEnabled = true;
                trouble.Text = Loc.Get("Rpm_Profile_TabNotReady");
                trouble.Visibility = Visibility.Visible;
                return;
            }
            Shares = own.SharesFavorites;
            ListeningShare.Say($"favourites sharing {(own.SharesFavorites ? "on" : "off")}, since {own.FavoritesSince}");
            FavoritesPublisher.Current?.Learn(own);
            if (own.SharesFavorites && FavoritesPublisher.Current is { } publisher)
                await publisher.PublishAllAsync(own.FavoritesSince);
            await ReadAsync();
        };

        var row = new Grid { ColumnSpacing = 12 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(words);
        Grid.SetColumn(toggle, 1);
        row.Children.Add(toggle);
        return FeedCards.Card(row, new Thickness(14, 12, 10, 12));
    }

    /// <summary>The album tiles, three to a row, as many rows as they need.</summary>
    private sealed class AlbumTiles
    {
        private const int PerRow = 3;
        private int _count;

        public Grid Root { get; } = new() { ColumnSpacing = 10, RowSpacing = 12 };

        public AlbumTiles()
        {
            for (var i = 0; i < PerRow; i++)
                Root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        }

        public void Add(FrameworkElement tile)
        {
            var row = _count / PerRow;
            if (row >= Root.RowDefinitions.Count)
                Root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            tile.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetRow(tile, row);
            Grid.SetColumn(tile, _count % PerRow);
            Root.Children.Add(tile);
            _count++;
        }
    }
}
