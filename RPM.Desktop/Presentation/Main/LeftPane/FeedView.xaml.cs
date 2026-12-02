using Microsoft.UI.Xaml.Controls;
using RPM.Core.Cloud;

namespace RPM.Desktop.Presentation.Main.LeftPane;

/// <summary>
/// The left pane's Feed view: everyone's posts and album reviews, newest first, as on the phone apps' Feed
/// tab, and the pages it opens on top of it: a person's page (from the profile key, or a name or photo), a
/// post with its replies, a review read in full, the notifications, and the edit page. The pages stack;
/// the key at the right of the heading row closes the top one.
///
/// <para>What arrives out of order, beyond what each list and page keeps (<see cref="FeedList"/>,
/// <see cref="FeedThread"/>, <see cref="FeedNotices"/>):</para>
/// <list type="bullet">
/// <item>A person's profile answering after their page was closed: each person page has its own ticket,
/// taken from <see cref="_tickets"/>, and an answer for a page no longer in the stack is dropped.</item>
/// <item>A vote answered while a review is read in full: the list reports it
/// (<see cref="FeedList.Changed"/>) and the reader's keys are redrawn from it.</item>
/// <item>The unread count answering after the notifications page marked everything read: the count is
/// taken only when it is newer than the last mark (<see cref="_unreadAsked"/>).</item>
/// <item>A close pressed twice while the edit page asks whether to apply: <see cref="_closing"/> holds the
/// second press until the first is answered.</item>
/// <item>An @mention pressed twice before the server says whose username it is: the first answer opens the
/// page, and the second finds that page already on top (<see cref="OpenPerson"/>).</item>
/// </list>
/// </summary>
internal sealed partial class FeedView : UserControl
{
    /// <summary>How many entries a page of everyone's feed asks for, as on the phone.</summary>
    private const int PageSize = 20;

    /// <summary>A feed shown again within this time is not read again; the unread count likewise.</summary>
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);

    private static RpmCommunityClient Community => App.Services.GetRequiredService<RpmCommunityClient>();
    private static AuthService Auth => App.Services.GetRequiredService<AuthService>();

    /// <summary>One page over the feed.</summary>
    private sealed class Page
    {
        public required FrameworkElement Root { get; init; }

        /// <summary>The list on the page, to switch its paging on and off with the page.</summary>
        public FeedList? List { get; set; }

        /// <summary>A person's page: whose, what it last read, and the parts redrawn after a change.</summary>
        public PersonParts? Person { get; init; }

        /// <summary>Asked before the page closes; false keeps it open.</summary>
        public Func<Task<bool>>? MayLeave { get; init; }

        /// <summary>A review read in full: the entry and the keys drawn for it, taken off it on close.</summary>
        public FeedEntry? Reading { get; init; }

        public VoteKeys? ReaderVotes { get; init; }
    }

    private sealed class PersonParts
    {
        public required string UserId { get; init; }
        public required StackPanel Column { get; init; }
        public required int Ticket { get; init; }
        public RpmPersonProfile? Profile { get; set; }
        public FrameworkElement? Top { get; set; }
        public FrameworkElement? Box { get; set; }

        /// <summary>The page's five tabs, their panels and their lists.</summary>
        public required PersonTabs Tabs { get; init; }
    }

    private readonly List<Page> _pages = [];
    private readonly FeedList _everyone;

    /// <summary>The post box at the top of everyone's feed, as on the phones' Feed tab. Shown while signed in.</summary>
    private readonly FeedComposer _feedBox;

    private int _tickets;
    private bool _closing;
    private DateTimeOffset _unreadAsked;
    private DateTimeOffset _markedRead;
    private int _unread;

    public FeedView()
    {
        InitializeComponent();
        _everyone = new FeedList(Column, Scroller, QuietLine,
            before => Community.GetFeedAsync(before, PageSize), everyone: true, "Rpm_Feed_Empty", postMenus: false);
        Wire(_everyone);
        // A post written here goes to the top of the feed and of the reader's own page, if it is open.
        _feedBox = new FeedComposer(Loc.Get("Rpm_Profile_PostPrompt"), async (body, song) =>
        {
            try
            {
                if (await FeedMayOffend.SendAsync(XamlRoot, check => Community.CreatePostAsync(body, song, check)) is not { } post)
                    return FeedSent.Kept;
                _everyone.Prepend(post);
                foreach (var page in _pages)
                {
                    if (page.Person is { } parts && parts.UserId == Auth.UserId)
                        parts.Tabs.AllList.Prepend(post);
                }
                return FeedSent.Sent;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                           or RpmCommunityRejectedException or InvalidOperationException)
            {
                return FeedSent.Failed;
            }
        }, offerSong: true)
        {
            Visibility = Visibility.Collapsed,
        };
        // Above the quiet line and the cards: the feed list adds its cards after what is already there.
        Column.Children.Insert(0, _feedBox);
        // A recommendation's item, or a favourite, opens the reader's copy of its record.
        FeedRecommend.AlbumRequested += folder => AlbumRequested?.Invoke(folder);
        // A recommendation sent from a menu or from the reader's own page goes to the top of that page.
        FeedRecommend.Posted += post =>
        {
            foreach (var page in _pages)
            {
                if (page.Person is { } parts && parts.UserId == Auth.UserId)
                    parts.Tabs.Prepend(post);
            }
        };
        // The reader turned their online dot on or off (or it was read): their own page draws it again.
        PresenceBeat.SwitchChanged += () =>
        {
            foreach (var page in _pages)
            {
                if (page.Person is { Profile: not null } parts && parts.UserId == Auth.UserId)
                    DrawTop(parts);
            }
        };
        KeyDown += async (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Escape && _pages.Count > 0 && XamlRoot is { } root
                && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root) is not TextBox)
            {
                e.Handled = true;
                await BackAsync();
            }
        };
    }

    /// <summary>Open album was pressed on a review, carrying the record's folder in the collection on
    /// screen.</summary>
    public event Action<string>? AlbumRequested;

    /// <summary>The badges this computer's collection unlocks, for the edit page (<see cref="BadgeReporter"/>).
    /// Null until the page that owns the reporter sets it.</summary>
    public Func<IReadOnlyList<string>>? OwnBadges { get; set; }

    /// <summary>New badges were sent, and each is a notification: the dot is counted again.</summary>
    public void CountUnreadAgain()
    {
        if (Auth.UserId is { Length: > 0 })
            _ = ReadUnreadAsync();
    }

    /// <summary>The view was put up. Reads the feed the first time, and again when it was last read more
    /// than a minute ago; the unread count likewise.</summary>
    public void Shown()
    {
        Show();
        if (DateTimeOffset.UtcNow - _everyone.ReadAt > Fresh)
            _ = _everyone.ReadAsync();
        if (Auth.UserId is { Length: > 0 } && DateTimeOffset.UtcNow - _unreadAsked > Fresh)
            _ = ReadUnreadAsync();
    }

    private async Task ReadUnreadAsync()
    {
        var asked = _unreadAsked = DateTimeOffset.UtcNow;
        try
        {
            var unread = await Community.GetUnreadNoticesAsync();
            if (asked > _markedRead)
                ShowUnread(unread);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                       or RpmCommunityRejectedException or InvalidOperationException)
        {
            // No dot this time; asked again on a later show.
        }
    }

    private void ShowUnread(int unread)
    {
        _unread = unread;
        ProfileDot.Visibility = Vis(unread > 0);
        MenuDot.Visibility = Vis(unread > 0);
        var label = unread > 0 ? Loc.Format("Rpm_Profile_UnreadCount", unread) : Loc.Get("Rpm_Feed_MyProfile");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(ProfileKey, label);
    }

    private void Wire(FeedList list)
    {
        list.ReadRequested += OpenReader;
        list.PersonRequested += id => OpenPerson(id);
        list.ThreadRequested += (_, entry) =>
        {
            if (entry.Item.Post is { } post)
                OpenThread(post.OwnerId, post.PostId, post);
        };
        list.PostMenuRequested += ShowPostMenu;
        list.MentionRequested += name => _ = OpenMentionAsync(name);
        list.Changed += entry =>
        {
            foreach (var page in _pages)
            {
                if (page.Reading?.Key == entry.Key && page.ReaderVotes is { } keys)
                    FeedList.Paint(keys, entry.Item);
            }
        };
    }

    // ── the page stack ──

    private void Push(Page page)
    {
        _pages.Add(page);
        PageHost.Children.Add(page.Root);
        Show();
    }

    /// <summary>Puts the top page up, and the keys that go with it.</summary>
    private void Show()
    {
        var top = _pages.Count > 0 ? _pages[^1] : null;
        Scroller.Visibility = Vis(top is null);
        PageHost.Visibility = Vis(top is not null);
        foreach (var page in _pages)
        {
            page.Root.Visibility = Vis(page == top);
            if (page.List is { } list)
                list.Active = page == top;
            if (page.Person is { } person)
                person.Tabs.Active = page == top;
        }
        _everyone.Active = top is null;

        // Profile over a person's page and over every page opened from one (the edit page, the
        // notifications, a post), Feed over everyone's feed and the pages opened from it.
        Heading.Text = Loc.Get(_pages.Any(p => p.Person is not null) ? "Rpm_Profile_Heading" : "Rpm_Tab_Feed");

        var signedIn = Auth.UserId is { Length: > 0 };
        _feedBox.Visibility = Vis(signedIn);
        ProfileKey.Visibility = Vis(top is null && signedIn);
        BackKey.Visibility = Vis(top is not null);
        MenuKey.Visibility = Vis(top?.Person is { Profile: not null } && signedIn);
        MenuDot.Visibility = Vis(_unread > 0 && top?.Person?.UserId == Auth.UserId);
        PaintGround(top?.Person?.Profile?.PageGround);
    }

    private string? _painted;

    /// <summary>Draws a person's page ground behind the view: the picture of one of the app's backgrounds,
    /// with a veil so the text stays readable, or a solid colour. The standard ground draws nothing, so the
    /// pane's glass shows.</summary>
    private void PaintGround(string? wire)
    {
        var ground = RpmPageGround.Of(wire);
        if (ground.Wire == _painted)
            return;
        _painted = ground.Wire;
        Ground.Children.Clear();
        Ground.Background = null;
        if (ground.Rgb is { } rgb)
        {
            Ground.Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(
                Windows.UI.Color.FromArgb(0xFF, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        }
        else if (FeedGrounds.Picture(ground.Backdrop) is { } picture)
        {
            Ground.Children.Add(new Image
            {
                Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri(picture)),
                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
            });
            Ground.Children.Add(new Border { Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Windows.UI.Color.FromArgb(0x40, 0, 0, 0)) });
        }
    }

    private static Visibility Vis(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private void ProfileKey_Click(object sender, RoutedEventArgs e)
    {
        if (Auth.UserId is { Length: > 0 } me)
            OpenPerson(me);
    }

    private async void BackKey_Click(object sender, RoutedEventArgs e) => await BackAsync();

    /// <summary>Closes the top page, once it agrees to close.</summary>
    private async Task BackAsync()
    {
        if (_closing || _pages.Count == 0)
            return;
        var top = _pages[^1];
        if (top.MayLeave is { } ask)
        {
            _closing = true;
            try
            {
                if (!await ask())
                    return;
            }
            finally
            {
                _closing = false;
            }
            if (_pages.Count == 0 || _pages[^1] != top)
                return;
        }
        Close(top);
        Show();
    }

    private void Close(Page page)
    {
        _pages.Remove(page);
        PageHost.Children.Remove(page.Root);
        if (page.Reading is { } entry && page.ReaderVotes is { } votes)
            entry.Votes.Remove(votes);
    }

    // ── a person's page ──

    private PersonParts? PersonOnTop => _pages.Count > 0 ? _pages[^1].Person : null;

    /// <summary>Opens a person's page over what is shown: the top, the five tabs (<see cref="PersonTabs"/>)
    /// on All posts, and on the reader's own page the post box at the top of All posts.</summary>
    private void OpenPerson(string userId)
    {
        if (PersonOnTop?.UserId == userId)
            return;
        var scroller = new ScrollViewer
        {
            HorizontalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        };
        var column = new StackPanel { Spacing = 12, Padding = new Thickness(16, 7, 16, 40) };
        scroller.Content = column;

        var own = userId == Auth.UserId;
        var tabs = new PersonTabs(userId, own, scroller);
        column.Children.Add(tabs.Strip);
        column.Children.Add(tabs.Body);
        var parts = new PersonParts { UserId = userId, Column = column, Ticket = ++_tickets, Tabs = tabs };
        var page = new Page { Root = scroller, Person = parts };
        foreach (var tabList in tabs.FeedLists)
            Wire(tabList);
        tabs.RepliesList.PersonRequested += id => OpenPerson(id);
        tabs.RepliesList.MentionRequested += name => _ = OpenMentionAsync(name);
        tabs.RepliesList.ThreadRequested += item =>
        {
            if (item.Post is { } post)
                OpenThread(item.OwnerId, post.PostId, post);
        };

        if (own)
        {
            parts.Box = new FeedComposer(Loc.Get("Rpm_Profile_PostPrompt"), async (body, song) =>
            {
                try
                {
                    if (await FeedMayOffend.SendAsync(XamlRoot, check => Community.CreatePostAsync(body, song, check)) is not { } post)
                        return FeedSent.Kept;
                    tabs.AllList.Prepend(post);
                    return FeedSent.Sent;
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                               or RpmCommunityRejectedException or InvalidOperationException)
                {
                    return FeedSent.Failed;
                }
            }, offerSong: true);
            tabs.AllPanel.Children.Insert(0, parts.Box);
        }

        Push(page);
        _ = LoadPersonAsync(page, parts);
    }

    private async Task LoadPersonAsync(Page page, PersonParts parts)
    {
        var profile = await ProfileAsync(parts.UserId);
        if (!_pages.Contains(page))
            return;
        parts.Profile = profile;
        DrawTop(parts);
        parts.Tabs.Show(profile);
        Show();
        if (profile?.Blocked == true)
            return;
        await parts.Tabs.ReadShownAsync();
    }

    private static async Task<RpmPersonProfile?> ProfileAsync(string userId)
    {
        try
        {
            return await Community.GetPersonAsync(userId);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or RpmCommunityRejectedException)
        {
            // The page shows the list's own line about the connection.
            return null;
        }
    }

    /// <summary>Draws the top of a person's page again from what was last read.</summary>
    private void DrawTop(PersonParts parts)
    {
        if (parts.Top is { } old)
            parts.Column.Children.Remove(old);
        parts.Top = null;
        if (parts.Profile is not { } person)
            return;
        parts.Top = FeedPerson.Top(person, Below(parts, person), name => _ = OpenMentionAsync(name));
        parts.Column.Children.Insert(0, parts.Top);
    }

    /// <summary>Under the name on someone else's page: the friend keys, or the blocked line with Unblock.</summary>
    private FrameworkElement? Below(PersonParts parts, RpmPersonProfile person)
    {
        if (Auth.UserId is not { Length: > 0 } me || person.UserId == me)
            return null;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
        if (person.Blocked)
        {
            var blocked = new StackPanel { Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
            blocked.Children.Add(new TextBlock { Text = Loc.Get("Rpm_Profile_Blocked"), FontSize = FeedType.Body, Foreground = FeedCards.White(0x88), HorizontalAlignment = HorizontalAlignment.Center });
            blocked.Children.Add(Key<RpmButton>("Rpm_Profile_Unblock", () => ChangeAsync(parts, () => Community.UnblockAsync(person.UserId), readList: true)));
            return blocked;
        }
        switch (person.Friendship)
        {
            case "requested":
                row.Children.Add(Key<RpmButton>("Rpm_Profile_Requested", () => ChangeAsync(parts, () => Community.RemoveFriendAsync(person.UserId))));
                break;
            case "incoming":
                row.Children.Add(Key<RpmPrimaryButton>("Rpm_Profile_Accept", () => ChangeAsync(parts, () => Community.AcceptFriendAsync(person.UserId))));
                row.Children.Add(Key<RpmButton>("Rpm_Profile_Decline", () => ChangeAsync(parts, () => Community.RemoveFriendAsync(person.UserId))));
                break;
            case "friends":
                var friends = new RpmButton { Content = Loc.Get("Rpm_Profile_Friends") };
                friends.Click += (_, _) =>
                {
                    var menu = new MenuFlyout();
                    menu.Items.Add(FeedCards.MenuItem("Rpm_Profile_RemoveFriend", "\uf503", () => ChangeAsync(parts, () => Community.RemoveFriendAsync(person.UserId))));
                    menu.ShowAt(friends);
                };
                row.Children.Add(friends);
                break;
            default:
                row.Children.Add(Key<RpmPrimaryButton>("Rpm_Profile_AddFriend", () => ChangeAsync(parts, () => Community.RequestFriendAsync(person.UserId))));
                break;
        }
        return row;
    }

    private static T Key<T>(string textKey, Func<Task> onClick) where T : Button, new()
    {
        var key = new T { Content = Loc.Get(textKey) };
        key.Click += async (_, _) =>
        {
            key.IsEnabled = false;
            await onClick();
            key.IsEnabled = true;
        };
        return key;
    }

    /// <summary>Sends a change to the friendship or the block, then reads the profile again so the page says
    /// where things stand now.</summary>
    /// <param name="readList">Read the person's posts again too (after unblocking, when they were hidden).</param>
    private async Task ChangeAsync(PersonParts parts, Func<Task> send, bool readList = false)
    {
        try
        {
            await send();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                       or RpmCommunityRejectedException or InvalidOperationException)
        {
            await PromptDialog.ShowAsync(XamlRoot, null, Loc.Get("Rpm_Profile_SendFailed"), closeText: Loc.Get("Common_OK"));
            return;
        }
        var page = _pages.FirstOrDefault(p => p.Person == parts);
        if (page is null)
            return;
        parts.Profile = await ProfileAsync(parts.UserId) ?? parts.Profile;
        if (!_pages.Contains(page))
            return;
        DrawTop(parts);
        Show();
        parts.Tabs.Show(parts.Profile);
        if (readList && parts.Profile?.Blocked != true)
        {
            parts.Tabs.Reset();
            await parts.Tabs.ReadShownAsync();
        }
    }

    private void MenuKey_Click(object sender, RoutedEventArgs e)
    {
        if (PersonOnTop is not { Profile: { } person } parts)
            return;
        var menu = new MenuFlyout();
        if (person.UserId == Auth.UserId)
        {
            menu.Items.Add(FeedCards.MenuItem("Rpm_Notify_Title", "\uf0f3", () =>
            {
                OpenNotices();
                return Task.CompletedTask;
            }));
            menu.Items.Add(FeedCards.MenuItem("Rpm_Profile_EditPage", "\uf044", () =>
            {
                OpenEdit(parts, person);
                return Task.CompletedTask;
            }));
        }
        else
        {
            // The person, not one thing they wrote: the report names no post.
            menu.Items.Add(FeedCards.MenuItem("Feed_ReportUser", FeedReport.UserGlyph,
                () => FeedReport.UserAsync(XamlRoot, person.DisplayName,
                    (reason, note) => Community.ReportUserAsync(person.UserId, reason, note))));
            menu.Items.Add(person.Blocked
                ? FeedCards.MenuItem("Rpm_Profile_Unblock", "\uf4fc", () => ChangeAsync(parts, () => Community.UnblockAsync(person.UserId), readList: true))
                : FeedCards.MenuItem("Rpm_Profile_Block", "\uf05e", () => BlockAsync(parts, person)));
        }
        menu.ShowAt(MenuKey);
    }

    private async Task BlockAsync(PersonParts parts, RpmPersonProfile person)
    {
        var answer = await PromptDialog.ShowAsync(
            XamlRoot,
            null,
            Loc.Format("Rpm_Profile_BlockConfirm", person.DisplayName),
            primaryText: Loc.Get("Rpm_Profile_Block"),
            closeText: Loc.Get("Common_Cancel"),
            defaultButton: ContentDialogButton.Close);
        if (answer != ContentDialogResult.Primary)
            return;
        await ChangeAsync(parts, () => Community.BlockAsync(person.UserId));
        // A blocked person's posts are left out: the page shows the blocked line alone, and every tab is
        // read again if they are unblocked.
        if (parts.Profile?.Blocked == true && _pages.Any(p => p.Person == parts))
        {
            parts.Tabs.Reset();
            parts.Tabs.Show(parts.Profile);
        }
    }

    /// <summary>A post's corner menu on a person's page: Delete post on the reader's own; Report and Report
    /// user on someone else's. The person is reported with the post that led to it.</summary>
    private void ShowPostMenu(FeedList list, FeedEntry entry, FrameworkElement at)
    {
        if (entry.Item.Post is not { } post)
            return;
        var menu = new MenuFlyout();
        if (post.OwnerId == Auth.UserId)
        {
            menu.Items.Add(FeedCards.MenuItem("Rpm_Profile_DeletePost", "\uf2ed", async () =>
            {
                try
                {
                    await Community.DeletePostAsync(post.PostId);
                    list.Remove(entry);
                    foreach (var page in _pages)
                        page.Person?.Tabs.Remove(post.PostId);
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                               or RpmCommunityRejectedException or InvalidOperationException)
                {
                    await PromptDialog.ShowAsync(XamlRoot, null, Loc.Get("Rpm_Profile_SendFailed"), closeText: Loc.Get("Common_OK"));
                }
            }));
        }
        else
        {
            menu.Items.Add(FeedCards.MenuItem("Artists_WallReport", "\uf024", () =>
                FeedReport.PostAsync(XamlRoot,
                    (reason, note) => Community.ReportPostAsync(post.OwnerId, post.PostId, null, reason, note))));
            if (!post.AuthorDeleted)
            {
                menu.Items.Add(FeedCards.MenuItem("Feed_ReportUser", FeedReport.UserGlyph, () =>
                    FeedReport.UserAsync(XamlRoot, post.AuthorName,
                        (reason, note) => Community.ReportUserAsync(post.OwnerId, reason, note, post.OwnerId, post.PostId))));
            }
        }
        menu.ShowAt(at);
    }

    // ── a post with its replies ──

    private void OpenThread(string ownerId, string postId, RpmPost? post)
    {
        var thread = new FeedThread(ownerId, postId, post);
        thread.PersonRequested += id => OpenPerson(id);
        thread.MentionRequested += name => _ = OpenMentionAsync(name);
        thread.PostChanged += changed =>
        {
            _everyone.Update(changed);
            foreach (var page in _pages)
            {
                page.List?.Update(changed);
                page.Person?.Tabs.Update(changed);
            }
        };
        Push(new Page { Root = thread.Root });
        _ = thread.LoadAsync();
    }

    // ── a pressed @mention ──

    /// <summary>Opens the page of the person an @mention names: the server says whose username it is. A
    /// name that is nobody's, or a server that cannot be asked, opens nothing.</summary>
    private async Task OpenMentionAsync(string username)
    {
        var found = await Community.GetPersonByUsernameAsync(username);
        if (found is { UserId.Length: > 0 } && XamlRoot is not null)
            OpenPerson(found.UserId);
    }

    // ── notifications ──

    private void OpenNotices()
    {
        var notices = new FeedNotices();
        notices.PersonRequested += id => OpenPerson(id);
        notices.ThreadRequested += (owner, post) => OpenThread(owner, post, null);
        notices.AllRead += () =>
        {
            _markedRead = DateTimeOffset.UtcNow;
            ShowUnread(0);
        };
        Push(new Page { Root = notices.Root });
        _ = notices.LoadAsync();
    }

    // ── the edit page ──

    /// <summary>Opens the edit page. The reader's own profile is read first: only it carries when the
    /// display name last changed, which the name card needs. Without an answer the page opens with what
    /// the page shows, and a change made too soon is refused by the server instead.</summary>
    private async void OpenEdit(PersonParts parts, RpmPersonProfile person)
    {
        var depth = _pages.Count;
        try
        {
            if (await Community.GetOwnPersonAsync() is { } own)
            {
                person = person with
                {
                    Username = own.Username,
                    DisplayNameChangedAt = own.DisplayNameChangedAt,
                    DisplayName = own.DisplayName,
                };
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                       or RpmCommunityRejectedException or InvalidOperationException)
        {
            // The page shows what it has.
        }
        // Dropped when a page opened or closed while the profile was read.
        if (_pages.Count != depth || !_pages.Any(p => p.Person == parts))
            return;
        var edit = new FeedEdit(person, OwnBadges?.Invoke() ?? []);
        var page = new Page { Root = edit.Root, MayLeave = edit.MayLeaveAsync };
        edit.Saved += async () =>
        {
            if (_pages.Contains(page))
            {
                Close(page);
                Show();
            }
            parts.Profile = await ProfileAsync(parts.UserId) ?? parts.Profile;
            DrawTop(parts);
            Show();
        };
        Push(page);
    }

    // ── a review in full ──

    private async void OpenReader(FeedList list, FeedEntry entry)
    {
        if (entry.Item.Review is not { } review)
            return;
        var depth = _pages.Count;
        var folder = await FeedCovers.FolderOfAsync(review);
        // Dropped when a page opened or closed while the folder was read.
        if (_pages.Count != depth)
            return;

        var votes = list.Votes(entry, enabled: review.UserId != Auth.UserId);
        var cover = new Image();
        var column = new StackPanel { Spacing = 14, Padding = new Thickness(16, 7, 16, 24) };
        var page = new Page
        {
            Root = new ScrollViewer
            {
                HorizontalScrollMode = ScrollMode.Disabled,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = column,
            },
            Reading = entry,
            ReaderVotes = votes,
        };
        Action? openAlbum = folder is null ? null : () =>
        {
            if (_pages.Contains(page))
            {
                Close(page);
                Show();
            }
            AlbumRequested?.Invoke(folder);
        };
        var everyone = list == _everyone;
        foreach (var part in FeedCards.ReaderParts(review, votes, cover, openAlbum, showAuthor: everyone,
                     everyone ? id => OpenPerson(id) : null))
            column.Children.Add(part);
        _ = FeedCovers.ShowAsync(cover, review);
        Push(page);
        Focus(FocusState.Programmatic);
    }
}

/// <summary>The backgrounds a profile page can be drawn on, by the id the server and the phones store, and
/// the desktop's picture for each. The phones' "vinyl" is the desktop's night table of records.</summary>
internal static class FeedGrounds
{
    /// <summary>The choices on the edit page, in order: the standard ground first. Gold is a supporter's.</summary>
    public static readonly IReadOnlyList<(string? Id, string NameKey)> Choices =
    [
        (null, "Settings_BackgroundDefault"),
        ("vinyl", "Settings_BackgroundVinyl"),
        ("pegasus", "Settings_BackgroundPegasus"),
        ("sheet-music", "Settings_BackgroundSheetMusic"),
        ("gold", "Settings_BackgroundGold"),
    ];

    /// <summary>The solid colours, the phones' list (<c>PAGE_COLOURS</c>, <c>PageGroundPicker.colours</c>).</summary>
    public static readonly IReadOnlyList<uint> Colours =
        [0x2A0A5E, 0x0B1E4A, 0x0E4B4F, 0x14402A, 0x4F1028, 0x5A2A0C, 0x2A2F38, 0x0A0A0A];

    /// <summary>The picture for a background id; null for the standard ground or an id this build does not
    /// know.</summary>
    public static string? Picture(string? id) => id switch
    {
        "vinyl" => Backdrop.Night,
        "pegasus" => Backdrop.Pegasus,
        "sheet-music" => Backdrop.SheetMusic,
        "gold" => Backdrop.Gold,
        _ => null,
    };
}
