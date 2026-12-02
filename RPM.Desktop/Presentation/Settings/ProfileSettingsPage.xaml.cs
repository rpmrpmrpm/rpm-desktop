using RPM.Core.Cloud;
using RPM.Desktop.Presentation.Dialogs;
using RPM.Desktop.Services;
using RPM.Desktop.Strings;
using Microsoft.Extensions.DependencyInjection;

namespace RPM.Desktop.Presentation.Settings;

/// <summary>
/// The account and the facts about it. This is the desktop side of the phone's Profile tab
/// (<c>RPM.Mobile/Presentation/ProfilePage.xaml</c>).
///
/// <para>The supporter status is drawn from <see cref="Services.Account.SupporterService.Current"/>,
/// and only asked for when this session has no answer yet.</para>
/// </summary>
public sealed partial class ProfileSettingsPage : Page
{
    private readonly AuthService _auth;
    private readonly Services.Account.SupporterService _supporter;
    private readonly RpmCommunityClient _community;
    private readonly FolderPickerService _pickers;
    private readonly Services.Shell.SettingsService _settings;

    /// <summary>The profile as the server last stated it. The Save button compares against it, so
    /// pressing Save with nothing changed does not write anything.</summary>
    private RpmProfile? _profile;

    /// <summary>The @username field, built again with each profile shown. Null until one is shown.</summary>
    private UsernameField? _username;

    /// <summary>The description field, built again with each profile shown. Null until one is shown.</summary>
    private BioField? _bio;

    /// <summary>The display name was changed less than two weeks ago, and stays until the day the note
    /// under the box says.</summary>
    private bool _nameLocked;

    /// <summary>The profile switches are being set from what the server holds, not by the reader, so
    /// their Toggled sends nothing.</summary>
    private bool _settingSwitches;

    private readonly IServiceProvider _services;

    public ProfileSettingsPage(IServiceProvider services)
    {
        _services = services;
        _auth = services.GetRequiredService<AuthService>();
        _supporter = services.GetRequiredService<Services.Account.SupporterService>();
        _community = services.GetRequiredService<RpmCommunityClient>();
        _pickers = services.GetRequiredService<FolderPickerService>();
        _settings = services.GetRequiredService<Services.Shell.SettingsService>();

        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _auth.Changed += OnAuthChanged;
        _supporter.Changed += OnSupporterChanged;

        ShowAccount();
        ShowPlan();
        ShowDataFolder();
        _ = ShowCacheSizeAsync();
        ShowVersion();
        HookUpdatesCard();
        _ = LoadWallProfileAsync();
        _ = LoadProfileSwitchesAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _auth.Changed -= OnAuthChanged;
        _supporter.Changed -= OnSupporterChanged;
        UnhookUpdatesCard();
    }

    private void OnAuthChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        ShowAccount();
        ShowPlan();
        _ = LoadWallProfileAsync();
        _ = LoadProfileSwitchesAsync();
    });

    private void OnSupporterChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        ShowPlan();
        ShowGlowSwitch();
    });


    // Public name and picture, as shown on reviews

    /// <summary>Reads the profile that the review wall uses for this user. If the user has never
    /// written anything, one is created. When signed out there is nothing to read, and the card says
    /// so.
    /// </summary>
    private async Task LoadWallProfileAsync()
    {
        // Signed out the whole account card says so, so there is nothing for this half to add.
        if (!_auth.IsLoggedIn)
        {
            _profile = null;
            return;
        }

        WallPanel.Visibility = Visibility.Visible;

        try
        {
            ShowWallProfile(await _community.GetProfileAsync());
        }
        catch (Exception)
        {
            // The API is not answering. The rest of the page is local and still worth showing.
            WallPanel.Visibility = Visibility.Collapsed;
        }
    }

    private void ShowWallProfile(RpmProfile profile)
    {
        _profile = profile;

        // The network's copy is kept level with this one. Renaming here is when the neighbours' idea of
        // who is at this computer goes stale. Writing it now re-announces the beacon. See
        // PeerFaces.LearnSelf, which is the other way this value arrives.
        _settings.ProfileName = profile.DisplayName;

        DisplayNameBox.Text = profile.DisplayName;
        WallStatusText.Visibility = Visibility.Collapsed;

        // The username is chosen once; the field becomes the name with a lock after that.
        _username = new UsernameField(profile.Username, 13, 12);
        _username.Changed += SyncSave;
        UsernameHost.Child = _username.Root;

        // The description, saved by the same Save as the names, after them.
        _bio = new BioField(profile.Bio, 13, 12);
        _bio.Changed += SyncSave;
        BioHost.Child = _bio.Root;

        // The display name changes once every two weeks. The first change, from the name the server made
        // up, is free.
        _nameLocked = RpmDisplayName.Locked(profile.DisplayNameChangedAt, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        DisplayNameBox.IsEnabled = !_nameLocked;
        NameNoteText.Text = _nameLocked
            ? Loc.Format("Profile_NameNextChange", DateText.Long(
                DateTimeOffset.FromUnixTimeMilliseconds(profile.NameNextChangeAt).LocalDateTime,
                System.Globalization.CultureInfo.CurrentCulture))
            : Loc.Get("Profile_NameEvery");
        SyncSave();

        AvatarInitial.Text = profile.DisplayName is { Length: > 0 } n
            ? n[..1].ToUpperInvariant() : "?";

        // THE ADDRESS, NOT A BitmapImage MADE FROM IT. AvatarPicture fetches and decodes the bytes
        // itself. That is the only way it is told how big the picture is. A BitmapImage that fetched
        // its own URL reports a PixelWidth of 0 under Uno. The frame then falls back to the framework's
        // own cover, which anchors to the top left. The result is the picture standing against the left
        // of the circle, with the ground showing down the right. Every other avatar in the app already
        // passes a Uri the same way.
        //
        // The stamp on the URL makes a freshly uploaded picture a different address. Without it, the
        // picture already held for that address would be drawn again.
        AvatarImage.Source = profile.HasAvatar && _community.BaseAddress is { } api
            ? new Uri(api, RpmCommunityClient.AvatarPath(profile.UserId, profile.AvatarUpdatedAt))
            : null;

        RemoveAvatarButton.Visibility = profile.HasAvatar ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDisplayNameChanged(object sender, TextChangedEventArgs e) => SyncSave();

    // The online dot and the glow

    /// <summary>Reads the reader's own profile for the online switch and, for a supporter, the glow
    /// switch. Hidden while signed out, and when the profile cannot be read.</summary>
    private async Task LoadProfileSwitchesAsync()
    {
        if (!_auth.IsLoggedIn)
        {
            ProfileSwitchesPanel.Visibility = Visibility.Collapsed;
            return;
        }
        try
        {
            if (await _community.GetOwnPersonAsync() is { } own)
            {
                ShowProfileSwitches(own);
                Main.LeftPane.PresenceBeat.Current?.Learn(own.SharesPresence);
                return;
            }
        }
        catch (Exception)
        {
            // The API is not answering; the switches stay hidden rather than showing a guess.
        }
        ProfileSwitchesPanel.Visibility = Visibility.Collapsed;
    }

    /// <summary>The glow switch is only for a supporter: the sparkle is a supporter's.</summary>
    private void ShowProfileSwitches(RpmPersonProfile own)
    {
        _settingSwitches = true;
        try
        {
            ShowOnlineToggle.IsOn = own.SharesPresence;
            GlowToggle.IsOn = own.Glow;
        }
        finally
        {
            _settingSwitches = false;
        }
        ShowGlowSwitch();
        ProfileSwitchesPanel.Visibility = Visibility.Visible;
    }

    /// <summary>
    /// Shows the glow switch to a paying supporter only. The answer to GET profile carries no supporter field,
    /// so the account's own status decides. A tester has the supporter features but no gold mark on their page,
    /// so no sparkles and no switch (the server's SupporterLookup reads paid time only).
    /// </summary>
    private void ShowGlowSwitch() =>
        GlowPanel.Visibility = _supporter.Current is { IsSupporter: true, IsTester: false }
            ? Visibility.Visible
            : Visibility.Collapsed;

    /// <summary>Sends the online switch. The heartbeat follows what the server answered; a switch the
    /// server did not take goes back.</summary>
    private async void OnShowOnlineToggled(object sender, RoutedEventArgs e)
    {
        if (_settingSwitches)
            return;
        var want = ShowOnlineToggle.IsOn;
        ShowOnlineToggle.IsEnabled = false;
        try
        {
            var own = await _community.SetSharesPresenceAsync(want);
            if (own is null)
                throw new InvalidOperationException("The server kept no profile switch.");
            ShowProfileSwitches(own);
            Main.LeftPane.PresenceBeat.Current?.Learn(own.SharesPresence);
        }
        catch (Exception)
        {
            SetQuietly(ShowOnlineToggle, !want);
            ShowWallStatus(Loc.Get("Album_CommunityOffline"));
        }
        finally
        {
            ShowOnlineToggle.IsEnabled = true;
        }
    }

    private async void OnGlowToggled(object sender, RoutedEventArgs e)
    {
        if (_settingSwitches)
            return;
        var want = GlowToggle.IsOn;
        GlowToggle.IsEnabled = false;
        try
        {
            var own = await _community.SetGlowAsync(want);
            if (own is null)
                throw new InvalidOperationException("The server kept no profile switch.");
            ShowProfileSwitches(own);
        }
        catch (Exception)
        {
            SetQuietly(GlowToggle, !want);
            ShowWallStatus(Loc.Get("Album_CommunityOffline"));
        }
        finally
        {
            GlowToggle.IsEnabled = true;
        }
    }

    private void SetQuietly(ToggleSwitch toggle, bool on)
    {
        _settingSwitches = true;
        try
        {
            toggle.IsOn = on;
        }
        finally
        {
            _settingSwitches = false;
        }
    }

    /// <summary>Save is pressable when there is something to send: a new username that is free (or could
    /// not be checked), a new display name of 2 to 40 characters while it may change, or a changed
    /// description. The username is optional, but one typed and not free holds the save back.</summary>
    private void SyncSave()
    {
        if (_profile is not { } profile || _username is not { } username || _bio is not { } bio)
        {
            SaveNameButton.IsEnabled = false;
            return;
        }
        var typed = DisplayNameBox.Text.Trim();
        var newName = !_nameLocked && typed != profile.DisplayName;
        var nameOk = !newName || RpmDisplayName.IsValid(typed);
        SaveNameButton.IsEnabled = (newName || username.HasNew || bio.HasNew) && nameOk && username.MaySave;
    }

    /// <summary>Sends the username first, as somebody else can take it in the meantime, then the display
    /// name, then the description when it changed. What was saved stays saved, and the username is shown
    /// locked, when something after it is refused.</summary>
    private async void OnSaveName(object sender, RoutedEventArgs e)
    {
        if (_profile is not { } profile || _username is not { } username || _bio is not { } bio)
            return;
        var typed = DisplayNameBox.Text.Trim();
        var newName = !_nameLocked && typed != profile.DisplayName;

        SaveNameButton.IsEnabled = false;

        try
        {
            var saved = profile;
            if (username.HasNew)
            {
                _profile = saved = await _community.SetUsernameAsync(username.Typed);
                username.MarkSaved();
            }
            // Kept as the profile at once, so a description refused after it does not send the name
            // again on the next Save: the server would refuse that as changed too soon.
            if (newName)
                _profile = saved = await _community.SetDisplayNameAsync(typed);
            // An unchanged description is what is typed, cleaned; the name's answer may not carry it.
            saved = saved with { Bio = bio.HasNew ? await _community.SetBioAsync(bio.Typed) : bio.Typed };
            ShowWallProfile(saved);
            ShowWallStatus(Loc.Get("Profile_NameSaved"));
        }
        catch (RpmNameRefusedException refused)
        {
            // A name taken, changed too soon or not allowed: the person's to fix, so it gets its own words.
            ShowWallStatus(Loc.Get(refused.MessageKey));
            SyncSave();
        }
        catch (RpmBioRefusedException refused)
        {
            // Words in the description that rpm does not allow: said as for a name. The names before it
            // stay saved, and the description stays as typed, to be put right.
            ShowWallStatus(Loc.Get(refused.MessageKey));
            SyncSave();
        }
        catch (Exception)
        {
            ShowWallStatus(Loc.Get("Album_CommunityOffline"));
            SyncSave();
        }
    }

    /// <summary>
    /// Picks a picture and sends it.
    ///
    /// <para>It is scaled here, not on the server. The wall draws it at 28 pixels, so a camera original
    /// is far bigger than anyone will see. A server function decoding whatever an account holder
    /// uploads would also be a decoder pointed at hostile input. The small picture is what gets
    /// uploaded, and the server returns those same bytes.</para>
    /// </summary>
    private async void OnChooseAvatar(object sender, RoutedEventArgs e)
    {
        if (await _pickers.PickImageFileAsync() is not { Length: > 0 } path) return;

        ChooseAvatarButton.IsEnabled = false;

        try
        {
            var scaled = await Task.Run(() => ArtScaler.Downscale(File.ReadAllBytes(path), AvatarEdge));
            ShowWallProfile(await _community.SetAvatarAsync(scaled));
            ShowWallStatus(Loc.Get("Profile_NameSaved"));
        }
        catch (Exception)
        {
            ShowWallStatus(Loc.Get("Profile_PictureFailed"));
        }
        finally
        {
            ChooseAvatarButton.IsEnabled = true;
        }
    }

    /// <summary>How big an avatar is stored. This is eight times the size a review row draws it. That
    /// covers a high-density screen, and leaves room for the settings card's own preview.</summary>
    private const int AvatarEdge = 256;

    private async void OnRemoveAvatar(object sender, RoutedEventArgs e)
    {
        try
        {
            ShowWallProfile(await _community.ClearAvatarAsync());
        }
        catch (Exception)
        {
            ShowWallStatus(Loc.Get("Album_CommunityOffline"));
        }
    }

    private void ShowWallStatus([Shown] string text)
    {
        WallStatusText.Text = text;
        WallStatusText.Visibility = Visibility.Visible;
    }

    // Account

    private void ShowAccount()
    {
        var signedIn = _auth.IsLoggedIn;
        SignedInPanel.Visibility = signedIn ? Visibility.Visible : Visibility.Collapsed;
        SignedOutPanel.Visibility = signedIn ? Visibility.Collapsed : Visibility.Visible;

        NameText.Text = _auth.DisplayName is { Length: > 0 } name ? name : _auth.Email ?? "";
        EmailText.Text = _auth.Email ?? "";

        // With no name to show, the address is the heading rather than a second empty line under one.
        EmailText.Visibility = NameText.Text == EmailText.Text
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    /// <summary>
    /// Signs out, and stops there.
    ///
    /// <para>The phone clears everything it holds, because a phone's library is the cloud's. This
    /// machine's music is the user's own files in their own folder. Signing out ends the session and
    /// stops the sync. It does not touch a single track.</para>
    /// </summary>
    private void OnSignOut(object sender, RoutedEventArgs e) => _auth.Logout();

    /// <summary>Deletes the account, after the person types its address. The dialog stays open while
    /// the server answers. A refusal is shown in it, and the person can try again. On success the app
    /// is signed out and says what happened. Everything after the button is <see
    /// cref="Services.Account.AccountDeletion"/>.
    /// </summary>
    private async void OnDeleteAccount(object sender, RoutedEventArgs e)
    {
        if (_auth.Email is not { Length: > 0 } email || XamlRoot is not { } root)
            return;

        var deletion = _services.GetRequiredService<Services.Account.AccountDeletion>();

        var body = Loc.Get("Account_DeleteBody") + "\n\n" + Loc.Get("Account_DeleteKeepsFiles");
        if (CloudOnlyCount() is var only and > 0)
            body += " " + (only == 1 ? Loc.Get("Account_DeleteCloudOnlyOne") : Loc.Format("Account_DeleteCloudOnly", only));

        var deleted = await PromptDialog.ConfirmByTypingAsync(
            root,
            title: Loc.Get("Account_DeleteTitle"),
            body: body,
            typePrompt: Loc.Format("Account_DeleteTypeEmail", email),
            mustType: email,
            actionText: Loc.Get("Account_Delete"),
            workingText: Loc.Get("Account_Deleting"),
            failedText: Loc.Get("Account_DeleteFailed"),
            cancelText: Loc.Get("Common_Cancel"),
            act: async ct => await deletion.DeleteAsync(email, ct) switch
            {
                Services.Account.AccountDeletionOutcome.Deleted => null,
                Services.Account.AccountDeletionOutcome.EmailRefused => Loc.Get("Account_DeleteEmailRefused"),
                _ => Loc.Get("Account_DeleteFailed"),
            });

        if (deleted && XamlRoot is { } still)
            await PromptDialog.ShowAsync(still, Loc.Get("Account_DeletedTitle"), Loc.Get("Account_DeletedBody"),
                closeText: Loc.Get("Common_Ok"));
    }

    /// <summary>The tracks on this computer whose only copy is in the cloud: offloaded and not brought
    /// back. Deleting the account loses them, so the confirmation says how many.</summary>
    private int CloudOnlyCount()
    {
        var library = _services.GetRequiredService<Services.Library.LibraryService>();
        return library.IsOpen ? library.Db.OffloadedHereTally().Count : 0;
    }

    private async void OnSignIn(object sender, RoutedEventArgs e)
        => await LoginDialog.ShowAsync(_auth, XamlRoot);

    // The plan
    //
    // Which of the two plans this account is on. The storage meter is on the Cloud page, next to the
    // sync engine that fills it. What the plan allows is read here. What has been put in it is read
    // there.

    private void ShowPlan()
    {
        // Signed out there is no account to show a status for.
        PlanCard.Visibility = _auth.IsLoggedIn ? Visibility.Visible : Visibility.Collapsed;
        if (!_auth.IsLoggedIn)
            return;

        var status = _supporter.Current;

#if DEBUG
        // The debug switch on the cloud page also changes this card.
        if (_supporter.Pretend is not null)
            status = _supporter.Standing;
#endif

        // No answer yet this session: ask, and draw when Changed fires. The card stays hidden until
        // then, rather than showing a status that was never read.
        if (status is null)
        {
            PlanCard.Visibility = Visibility.Collapsed;
            _ = _supporter.GetAsync();
            return;
        }

        // Three standings: free, closed beta tester (the supporter features, no badge) and supporter.
        var paying = status is { IsSupporter: true, IsTester: false };
        FreeStanding.Visibility = !status.IsSupporter ? Visibility.Visible : Visibility.Collapsed;
        TesterStanding.Visibility = status.IsTester ? Visibility.Visible : Visibility.Collapsed;
        SupporterStanding.Visibility = paying ? Visibility.Visible : Visibility.Collapsed;
        PlanBadge.IsSupporter = paying;
    }

    // Local data and cache

    private void ShowDataFolder() => DataPathText.Text = LocalData.Dir;

    /// <summary>The size is counted from the disk, which means a folder walk. It runs off the UI
    /// thread, and it may be a moment late.</summary>
    private async Task ShowCacheSizeAsync()
    {
        var bytes = await Task.Run(AppCache.BytesOnDisk);
        CacheSizeText.Text = Loc.Format("Profile_CacheUsed", ByteSize.Human(bytes));
    }

    private async void OnClearCache(object sender, RoutedEventArgs e)
    {
        ClearCacheButton.IsEnabled = false;
        CacheStatusText.Text = "";
        try
        {
            await Task.Run(AppCache.Clear);
            CacheStatusText.Text = Loc.Get("Profile_CacheCleared");
            await ShowCacheSizeAsync();
        }
        finally
        {
            ClearCacheButton.IsEnabled = true;
        }
    }

    private void OnShowFolder(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(LocalData.Dir);
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo(LocalData.Dir) { UseShellExecute = true });
        }
        catch
        {
            // No file manager, or a sandbox that will not open one. The path is on screen either way,
            // which is the part that matters.
        }
    }

    // About

    private void ShowVersion() => VersionText.Text = Loc.Format("Rpm_Profile_Version", App.VersionText);
}
