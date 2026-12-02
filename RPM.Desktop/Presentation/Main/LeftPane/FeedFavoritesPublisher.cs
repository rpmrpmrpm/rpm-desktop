using RPM.Core.Cloud;

namespace RPM.Desktop.Presentation.Main.LeftPane;

/// <summary>
/// Publishes the reader's hearted songs and albums to their profile page's Favourites tab, only while their
/// profile says they share them (<see cref="RpmPersonProfile.SharesFavorites"/>, off until they turn it on).
/// Stations need no publishing: the server reads the saved stations it already keeps.
///
/// <list type="bullet">
/// <item>A heart changed here (<see cref="LibraryService.TrackFavoriteChanged"/> and
/// <see cref="LibraryService.AlbumFavoriteChanged"/>) is queued with its names and sent; the queue keeps only
/// the newest change per item (<see cref="RpmFavoriteChange.Key"/>). A send that fails is put back and tried
/// again two minutes later.</item>
/// <item>The first publish: when the profile's <see cref="RpmPersonProfile.FavoritesSince"/> differs from
/// what this computer last published under (<see cref="SettingsService.FavoritesPublishedFor"/>), every
/// hearted song and album of this computer's own library is sent, 200 at a time, then the value is kept. It
/// covers the switch turned on from another device, and the songs that never went to the cloud.</item>
/// </list>
///
/// <para>Every send is a background pass that asks the governor before each batch (network lane, last wave,
/// not before the app is ready). The check for a first publish runs once, after the first screen, as the
/// badges' does. All state is touched on the UI thread.</para>
/// </summary>
internal sealed class FavoritesPublisher
{
    private static readonly TimeSpan Retry = TimeSpan.FromMinutes(2);

    private static RpmCommunityClient Community => App.Services.GetRequiredService<RpmCommunityClient>();
    private static AuthService Auth => App.Services.GetRequiredService<AuthService>();
    private static LibraryService Library => App.Services.GetRequiredService<LibraryService>();
    private static SettingsService Settings => App.Services.GetRequiredService<SettingsService>();

    private readonly Services.Shell.Sweep _sweep = App.Services.GetRequiredService<Services.Shell.Governor>()
        .Pass("profile favourites", Services.Shell.Lane.Network, Services.Shell.Wave.Last, notBefore: Services.Shell.Phase.Ready);

    private readonly Dictionary<string, RpmFavoriteChange> _queue = new(StringComparer.Ordinal);
    private bool? _shares;
    private bool _sending;
    private bool _retrying;
    private Task? _publishing;
    private long _publishingFor;

    public FavoritesPublisher() => Current = this;

    /// <summary>The one publisher, for the Favourites tab's switch. Null until the page attaches it.</summary>
    public static FavoritesPublisher? Current { get; private set; }

    /// <summary>The reader's own profile, as last read: whether hearts are published at all.</summary>
    public void Learn(RpmPersonProfile own)
    {
        _shares = own.SharesFavorites;
        if (!own.SharesFavorites)
            _queue.Clear();
    }

    /// <summary>After the first screen: reads the reader's own profile and runs the first publish when this
    /// computer has not published under its current <see cref="RpmPersonProfile.FavoritesSince"/>.</summary>
    public async Task CheckAsync()
    {
        if (Auth.UserId is not { Length: > 0 })
            return;
        try
        {
            RpmPersonProfile? own;
            using (var slot = await _sweep.Next(CancellationToken.None))
            {
                if (!slot.Go)
                    return;
                own = await Community.GetOwnPersonAsync();
            }
            if (own is null)
                return;
            Learn(own);
            if (own.SharesFavorites && own.FavoritesSince != Settings.FavoritesPublishedFor)
                await PublishAllAsync(own.FavoritesSince);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                       or RpmCommunityRejectedException or InvalidOperationException
                                       or System.Text.Json.JsonException)
        {
            // Asked again on the next start.
        }
    }

    // ── a heart changed here ──

    public void TrackChanged(string filePath, bool favorite)
    {
        if (Auth.UserId is not { Length: > 0 } || _shares == false)
            return;
        if (Library.TrackAt(filePath) is not { Title: { Length: > 0 } title } track)
            return;
        var artist = string.IsNullOrWhiteSpace(track.Artist) ? track.AlbumArtist ?? "" : track.Artist;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Enqueue(new RpmFavoriteChange(RpmFavoriteChange.SongKind, favorite, now,
            favorite ? Millis(track.FavoritedUtcTicks, now) : 0, artist, title, track.Album ?? ""));
    }

    public async void AlbumChanged(string folder, bool favorite)
    {
        if (Auth.UserId is not { Length: > 0 } || _shares == false)
            return;
        if (await FeedRecommend.OfFolderAsync(folder) is not { Album: { } album })
            return;
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        Enqueue(new RpmFavoriteChange(RpmFavoriteChange.AlbumKind, favorite, now, favorite ? now : 0,
            album.Artist, album.Title, Year: album.Year));
    }

    private void Enqueue(RpmFavoriteChange change)
    {
        _queue[change.Key] = change;
        _ = SendQueueAsync();
    }

    private async Task SendQueueAsync()
    {
        if (_sending)
            return;
        _sending = true;
        try
        {
            if (_shares is null)
            {
                if (await Community.GetOwnPersonAsync() is { } own)
                    Learn(own);
            }
            if (_shares != true)
            {
                _queue.Clear();
                return;
            }
            while (_queue.Count > 0)
            {
                var batch = _queue.Values.Take(RpmCommunityClient.LongestFavoritesSend).ToList();
                foreach (var change in batch)
                    _queue.Remove(change.Key);
                try
                {
                    using var slot = await _sweep.Next(CancellationToken.None);
                    if (!slot.Go)
                    {
                        PutBack(batch);
                        return;
                    }
                    var stored = await Community.SendFavoritesAsync(batch);
                    ListeningShare.Say($"favourites sent: {batch.Count} changes, {stored} stored");
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                               or RpmCommunityRejectedException or InvalidOperationException
                                               or System.Text.Json.JsonException)
                {
                    ListeningShare.Say($"favourites not sent ({ex.GetType().Name}); again in two minutes");
                    PutBack(batch);
                    _ = RetryLaterAsync();
                    return;
                }
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                       or RpmCommunityRejectedException or InvalidOperationException
                                       or System.Text.Json.JsonException)
        {
            _ = RetryLaterAsync();
        }
        finally
        {
            _sending = false;
        }
    }

    /// <summary>A failed batch goes back, unless a newer change to the same item came in meanwhile.</summary>
    private void PutBack(IEnumerable<RpmFavoriteChange> batch)
    {
        foreach (var change in batch)
            _queue.TryAdd(change.Key, change);
    }

    private async Task RetryLaterAsync()
    {
        if (_retrying)
            return;
        _retrying = true;
        await Task.Delay(Retry);
        _retrying = false;
        if (_queue.Count > 0)
            await SendQueueAsync();
    }

    // ── the first publish ──

    /// <summary>Sends every hearted song and album of this computer's own library, 200 at a time, each batch
    /// through the governor, and keeps <paramref name="since"/> once all went. A publish already running for
    /// the same value is joined, not started twice.</summary>
    public Task PublishAllAsync(long since)
    {
        if (_publishing is { IsCompleted: false } running && _publishingFor == since)
            return running;
        _publishingFor = since;
        return _publishing = PublishAsync(since);
    }

    private async Task PublishAsync(long since)
    {
        if (!Library.IsOpen)
            return;
        List<RpmFavoriteChange> changes;
        try
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            changes = await Task.Run(() =>
            {
                var db = Library.Db;
                return Library.Read(db, "the hearts to publish", d =>
                {
                    var all = new List<RpmFavoriteChange>();
                    foreach (var (artist, title, album, ticks) in d.FavoriteSongNames())
                        all.Add(new RpmFavoriteChange(RpmFavoriteChange.SongKind, true, now, Millis(ticks, now), artist, title, album));
                    foreach (var (artist, title, year, ticks) in d.FavoriteAlbumNames())
                        all.Add(new RpmFavoriteChange(RpmFavoriteChange.AlbumKind, true, now, Millis(ticks, now), artist, title, Year: year));
                    return all;
                }).Match(found => found, _ => []);
            });
        }
        catch (InvalidOperationException)
        {
            return;
        }

        // One change per item: two copies of one song on the shelf are one heart on the page.
        var unique = changes.GroupBy(c => c.Key).Select(g => g.First()).ToList();
        ListeningShare.Say($"favourites first publish under {since}: {unique.Count} hearts");
        try
        {
            foreach (var batch in unique.Chunk(RpmCommunityClient.LongestFavoritesSend))
            {
                using var slot = await _sweep.Next(CancellationToken.None);
                if (!slot.Go)
                    return;
                await Community.SendFavoritesAsync(batch);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException
                                       or RpmCommunityRejectedException or InvalidOperationException
                                       or System.Text.Json.JsonException)
        {
            ListeningShare.Say($"favourites first publish stopped ({ex.GetType().Name}); again on the next start");
            return;
        }
        Settings.FavoritesPublishedFor = since;
        ListeningShare.Say($"favourites published under {since}");
    }

    /// <summary>Library ticks (UTC) as Unix milliseconds; <paramref name="fallback"/> for none.</summary>
    private static long Millis(long utcTicks, long fallback) =>
        utcTicks > DateTime.UnixEpoch.Ticks
            ? new DateTimeOffset(utcTicks, TimeSpan.Zero).ToUnixTimeMilliseconds()
            : fallback;
}
