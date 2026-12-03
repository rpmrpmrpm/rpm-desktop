using System.Net.Http.Json;
using System.Text.Json.Serialization;
using RPM.Core.Net;
using Microsoft.Extensions.Options;

namespace RPM.Desktop.Services.Art;

/// <summary>Cover + artist backdrops for one artist/album, as the art display needs them.</summary>
public sealed record Artwork(
    [property: JsonPropertyName("cover")] string? Cover,
    [property: JsonPropertyName("backgrounds")] IReadOnlyList<string> Backgrounds,
    /// <summary>The album's disc art: a transparent PNG of the record itself. The art display puts it on the
    /// turntable when the album has one. Most albums do not, and the display then falls back to the cover.</summary>
    [property: JsonPropertyName("disc")] string? Disc,
    /// <summary>The artist's logo: their name set the way they set it, on a transparent background. The artist page
    /// puts it where their name would be. It is null for most artists, and the name is written out instead.</summary>
    [property: JsonPropertyName("logo")] string? Logo,
    [property: JsonPropertyName("artistMbid")] string? ArtistMbid)
{
    /// <summary>The artist's square thumbs, best-liked first. These are fanart.tv's <c>artistthumb</c> images, 1000
    /// by 1000. The list is empty where fanart.tv has none, which is most artists.
    ///
    /// <para>This is an init property with an empty default, not a constructor parameter. So an answer from a server
    /// that does not send <c>thumbs</c> reads as an empty list, not as null.</para>
    ///
    /// <para>It is kept apart from <see cref="Backgrounds"/> on purpose. That list is ranked by
    /// <c>BackdropRanker</c>, which scores for a 16:9 composition. The list is also saved as the artist's carousel
    /// order. A square thumb in that list would be scored as a bad backdrop, and then saved as one.</para></summary>
    [JsonPropertyName("thumbs")]
    public IReadOnlyList<string> Thumbs { get; init; } = [];

    public static readonly Artwork None = new(null, [], null, null, null);

    public bool IsEmpty => Cover is null && Backgrounds.Count == 0;
}

/// <summary>
/// Artwork for the library's art display, from the rpm API. The API owns the keys, asks TheAudioDB and fanart.tv,
/// and keeps the shared cache. Two caches sit in front of it. The first is a dictionary, so moving through the grid
/// inside one album costs nothing. The second is the app's own web cache, under it (<see cref="AppCache"/>). That
/// makes the art available at once on the next run, and even with no network at all.
///
/// <see cref="GetAsync"/> returns an <see cref="Asked{T}"/>. An artist the service knows nothing about is answered
/// with <see cref="Artwork.None"/>. A lookup that failed (offline, an HTTP error, or a body that would not read) is
/// reported as not answered. The two must stay different. If a failed lookup were read as "this artist has no
/// photographs", the header would save that over the artist's photo order in the library.
/// </summary>
public sealed partial class ArtworkService
{
    private readonly AuthService _auth;
    private readonly HttpClient? _http;

    /// <summary>The wait before the one re-ask after a partial answer. <see cref="SecondAsk.Delay"/>, or a
    /// test's own.</summary>
    private readonly Func<TimeSpan, Task> _wait;

    /// <summary>What was answered this run, and until when it stands. A whole answer stands for the run. A partial
    /// answer stands while its re-ask runs, and is then replaced by the re-ask's answer, or dropped when that is
    /// still partial. A failure stands for a short while, so a server that is down is not asked on every arrow key.
    /// A failure is held AS a failure. A caller asking inside the hold is told the lookup did not answer, not that
    /// there is no art.</summary>
    private readonly Dictionary<string, (Asked<Reply<Artwork>> Art, DateTime Until)> _memory = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>How long a failure is held before the server is asked again.</summary>
    internal static readonly TimeSpan HoldBriefly = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Where the artwork answers are filed in the app's web cache: the art category, under a name of their own.
    ///
    /// <para>Answers stored before the server began asking fanart.tv have no backdrops, squares or logos. The art
    /// cache serves an answer for 30 days without asking again. So without a new name, an updated app would keep
    /// showing those old answers for a month. With this name, every artist is asked once more, and the new answer is
    /// cached as before. Change the value again when the answer gains something that a stored answer cannot show.</para>
    /// </summary>
    internal static readonly WebCachePolicy Answers = WebCachePolicy.For("art") with { Vary = "fanart-in-api" };

    public ArtworkService(AuthService auth, IOptions<RPM.Desktop.Models.AppConfig> config)
    {
        _auth = auth;
        _wait = SecondAsk.Delay;

        if (RPM.Core.Net.RpmApi.At(config.Value.IdentificationApiUrl) is { } api)
            _http = AppCache.Client(Answers, api, TimeSpan.FromSeconds(15));
    }

    /// <summary>For the tests: the client and the wait before a re-ask stated.</summary>
    internal ArtworkService(AuthService auth, HttpClient? http, Func<TimeSpan, Task> wait)
    {
        _auth = auth;
        _http = http;
        _wait = wait;
    }

    /// <summary>
    /// The art for one artist and album. A partial reply (the API is still asking a source) is for showing only:
    /// keep a value only when <see cref="Reply{T}.Whole"/> is true, and wait on <see cref="Reply{T}.Later"/> for
    /// the rest. A caller asking again while the re-ask runs gets the same reply, with the same re-ask.
    /// </summary>
    public async Task<Asked<Reply<Artwork>>> GetAsync(string? artist, string? album, string? artistMbid = null,
                                                      bool forceRefresh = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(artist))
            return Asked.Answer(Reply.Whole(Artwork.None));

        var key = CacheKey(artist, album);

        // The "look again" button bypasses both caches and asks the server to bypass its own. So a photo added
        // upstream since the art was cached shows up. The fresh result still replaces both caches, so browsing on
        // from here is fast again.
        if (!forceRefresh)
        {
            lock (_memory)
            {
                if (_memory.TryGetValue(key, out var hit) && hit.Until > DateTime.UtcNow)
                    return hit.Art;
            }
        }

        var asked = await FetchAsync(artist, album, artistMbid, forceRefresh, ArtAsk.First, ct);

        // A lookup that failed is not an answer. If it were remembered as one, it would blank the art for as long as
        // the row lives, long after the fault was over. So it is held briefly. A server that is down is not asked
        // again on every arrow key, and it is asked again after the hold. The web cache follows the same rule. It
        // stores an answer, including "this artist has none". It never stores a response from a server that was
        // unwell.
        if (!asked.Answers(out var reply, out _))
        {
            lock (_memory) _memory[key] = (asked, DateTime.UtcNow + HoldBriefly);
            return asked;
        }

        // Part of an answer is shown and held while its re-ask runs. The web cache does not store it either (see
        // HttpCacheHandler). The re-ask's answer then takes its place.
        lock (_memory) _memory[key] = (asked, DateTime.MaxValue);
        if (reply.Later is { } later)
            _ = SettleAsync(key, artist, album, asked, later);
        return asked;
    }

    /// <summary>The whole answer for an artist and album is kept now, after a partial one was given out. Raised
    /// on a worker thread, after the answer is in place, so a screen that asks again gets the whole one. A
    /// screen that shows this artist's pictures asks again and moves to the new picture without a blank.</summary>
    public event Action<string, string?>? WholeArrived;

    /// <summary>Whether the whole answer for this artist and album is kept for the run.</summary>
    public bool KeepsWhole(string artist, string? album)
    {
        lock (_memory)
            return _memory.TryGetValue(CacheKey(artist, album), out var held)
                   && held.Until > DateTime.UtcNow
                   && held.Art.Answers(out var reply, out _)
                   && reply.Whole;
    }

    /// <summary>Puts the re-ask's answer in the place of the partial one it follows: kept for the run when it is
    /// whole, dropped when it is still partial or not answered, so the next look asks again.</summary>
    private async Task SettleAsync(
        string key, string artist, string? album, Asked<Reply<Artwork>> first, Task<Asked<Reply<Artwork>>> later)
    {
        var second = await later.ConfigureAwait(false);
        bool whole;
        lock (_memory)
        {
            // Only the entry this re-ask belongs to. A "look again" may have put a newer answer there since.
            if (!_memory.TryGetValue(key, out var held) || !ReferenceEquals(held.Art, first))
                return;

            whole = second.Answers(out var reply, out _) && reply.Whole;
            if (whole)
                _memory[key] = (second, DateTime.MaxValue);
            else
                _memory.Remove(key);
        }

        if (whole)
            WholeArrived?.Invoke(artist, album);
    }

    /// <summary>Which ask this is. The first may start the one re-ask; the re-ask may not start another.</summary>
    private enum ArtAsk
    {
        First,
        Second,
    }

    private async Task<Asked<Reply<Artwork>>> FetchAsync(
        string artist, string? album, string? artistMbid, bool forceRefresh, ArtAsk ask, CancellationToken ct)
    {
        if (_http is null)
            return Nothing(artist, "no api url configured");

        try
        {
            var query = $"artwork?artist={Uri.EscapeDataString(artist)}";
            if (!string.IsNullOrWhiteSpace(album))
                query += $"&album={Uri.EscapeDataString(album)}";
            if (!string.IsNullOrWhiteSpace(artistMbid))
                query += $"&artistMbid={Uri.EscapeDataString(artistMbid)}";
            if (forceRefresh)
                query += "&refresh=true";

            using var request = new HttpRequestMessage(HttpMethod.Get, query);

            // The app key on the client admits the request, so art is drawn when signed out too. The bearer is sent
            // when there is a session, but it is not required.
            if (await _auth.GetAccessTokenAsync() is { Length: > 0 } token)
                request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            if (forceRefresh || ask == ArtAsk.Second)
                request.Refresh();   // Past the app's own cache as well as the server's.

            using var response = await _http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                return Nothing(
                    artist,
                    RPM.Core.Net.OnlineGateHandler.WasRefused(response)
                        ? "the gate refused it, the app believes it is offline"
                        : $"HTTP {(int)response.StatusCode}");

            if (await response.Content.ReadFromJsonAsync(ArtworkServiceJson.Default.Artwork, ct) is not { } art)
                return Nothing(artist, "the answer had no body");

            var marks = AnswerMarks.Of(response);
            return Asked.Answer(!marks.Partial ? Reply.Whole(art)
                              : ask == ArtAsk.Second ? Reply.LastPart(art)
                              : Reply.Part(art, SecondAsk.After(
                                    marks, c => FetchAsync(artist, album, artistMbid, false, ArtAsk.Second, c), _wait)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Nothing(artist, $"{ex.GetType().Name}: {ex.Message}");   // Optional. Never show this to the user.
        }
    }

    /// <summary>
    /// No artwork. The reason is written to the diagnostics channel.
    /// </summary>
    /// <remarks>
    /// This is the same silence that <c>RpmMetadataApi.Nothing</c> exists for, on the call that carries the portrait,
    /// the backdrops and the artist's logo. No URL, a gate that refused, a 401, a 500, a timeout, and "this artist has
    /// no art" all came back as one null. A page then shows the artist's name in writing. That is also what it
    /// correctly shows for an act nobody has drawn a logo for. So the two look the same on screen.
    ///
    /// <para>The reason is sent to the diagnostics channel, not to <c>Debug.WriteLine</c>. This head is built in
    /// Release, and <c>Debug.WriteLine</c> compiles to nothing there. Read it with
    /// <c>rpmscope log --channel net</c>.</para>
    /// </remarks>
    private static Asked<Reply<Artwork>> Nothing(string artist, string why)
    {
        if (RPM.Core.Diagnostics.Scope.On)
            RPM.Core.Diagnostics.Scope.Said("net", $"artwork \"{artist}\": {why}");

        return Asked.Failed<Reply<Artwork>>(why);
    }

    /// <summary>
    /// Downloads the album's front cover by name, or returns null.
    ///
    /// <para>The catalogue's own art archive is keyed by release id. A great many pressings, most CDs a person owns,
    /// have no scan filed under their release id. This asks the same artwork service that the library's display uses.
    /// That service answers on artist and album. So a rip whose release the archive has never seen still gets a cover.
    /// Best effort, like everything about art.</para>
    /// </summary>
    public async Task<RPM.Core.Art.AlbumArt?> CoverBytesAsync(
        string? artist, string? album, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(album))
            return null;

        // A lookup that did not answer, and an album with no cover, both return null here. An import then writes
        // the album without a sleeve. A partial answer with no cover yet is waited out once (its re-ask).
        var asked = await GetAsync(artist, album, ct: ct);
        if (asked.Answers(out var first, out _) && first.Value.Cover is null)
            asked = await asked.LastAsync(ct);
        if (asked.Match(found => found.Value, _ => Artwork.None).Cover is not { Length: > 0 } url)
            return null;

        try
        {
            using var response = await ImageHttp.GetAsync(url, ct);
            if (!response.IsSuccessStatusCode)
                return null;

            var mime = response.Content.Headers.ContentType?.MediaType;
            if (mime is { Length: > 0 } && !mime.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
                return null;   // An error page is not a sleeve, and it would be saved as one.

            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            return bytes.Length > 0
                ? new RPM.Core.Art.AlbumArt(bytes, mime is { Length: > 0 } m ? m : "image/jpeg")
                : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Downloads the album's disc (CD) art for import, or returns null. The rpm API, which owns the TheAudioDB key,
    /// returns the URL. The image bytes are then fetched, so they can be written as the folder's disc.png. Best
    /// effort. No disc art is ordinary, and it is never an error.
    ///
    /// <para>A cdart is meant to be a transparent PNG of the record, and mostly is. Where it is not, the picture is a
    /// photograph, since a JPEG cannot carry transparency. The disc is then cut out of it (see
    /// <see cref="DiscStamp"/>). So every caller gets the same kind of thing back: a round record with a hole in the
    /// middle, not a square with a picture of one on it.</para></summary>
    public async Task<byte[]?> DiscArtBytesAsync(string? artist, string? album, CancellationToken ct = default)
    {
        if (_http is null || string.IsNullOrWhiteSpace(artist) || string.IsNullOrWhiteSpace(album))
            return null;
        try
        {
            var query = $"artwork/disc?artist={Uri.EscapeDataString(artist)}&album={Uri.EscapeDataString(album)}";
            string? url = null;

            // A partial answer with no disc yet (the API is still asking) is asked once more after its wait.
            for (var ask = ArtAsk.First; ; ask = ArtAsk.Second)
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, query);
                if (await _auth.GetAccessTokenAsync() is { Length: > 0 } token)
                    request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
                if (ask == ArtAsk.Second)
                    request.Refresh();
                using var response = await _http.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                    return NoDisc(
                        artist, album,
                        RPM.Core.Net.OnlineGateHandler.WasRefused(response)
                            ? "the gate refused it, the app believes it is offline"
                            : $"HTTP {(int)response.StatusCode}");

                var disc = await response.Content.ReadFromJsonAsync(ArtworkServiceJson.Default.DiscResult, ct);
                url = disc?.Disc is { Length: > 0 } found ? found : null;
                var marks = AnswerMarks.Of(response);
                if (url is not null || !marks.Partial || ask == ArtAsk.Second)
                    break;
                await _wait(marks.RetryAfter).WaitAsync(ct);
            }
            if (url is null)
                return null;   // The API knows no disc picture for this album. That is ordinary.

            byte[]? bytes;
            try
            {
                bytes = await ImageHttp.GetByteArrayAsync(url, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return NoDisc(artist, album, $"the picture at {url}: {ex.GetType().Name}: {ex.Message}");
            }
            if (bytes is not { Length: > 0 } || DiscStamp.HasAlpha(bytes))
                return bytes;

            // Flat. Cut the disc out of it. If there is no disc to find, keep the flat picture. The record's own
            // border already clips it round, so a picture is better than none.
            return await Task.Run(() => DiscStamp.Stamp(bytes, vinyl: false)) ?? bytes;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return NoDisc(artist, album, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>
    /// No disc picture, because the API or the picture could not be reached. The reason is written to the diagnostics
    /// channel, as <see cref="Nothing"/> does for the artist's art: on screen, a lookup that failed and an album with no
    /// disc picture both show the drawn disc. Read it with <c>rpmscope log --channel net</c>.
    /// </summary>
    private static byte[]? NoDisc(string artist, string album, string why)
    {
        if (RPM.Core.Diagnostics.Scope.On)
            RPM.Core.Diagnostics.Scope.Said("net", $"disc \"{artist}\" / \"{album}\": {why}");

        return null;
    }

    /// <summary>The pictures themselves, as opposed to the URLs of them. These are cached like everything else. A
    /// cover is a few hundred kilobytes that never changes. The same cover is asked for by the wall, the album page
    /// and the importer.</summary>
    private static readonly HttpClient ImageHttp = AppCache.Client("art", RPM.Core.Net.Destination.Unaddressed, TimeSpan.FromSeconds(15));

    private sealed record DiscResult([property: JsonPropertyName("disc")] string? Disc);

    // ── caching ──

    /// <summary>An artist and album pair. The answer does not depend on the user's fanart.tv key. The server asks
    /// fanart.tv for everyone, and keeps one answer per artist.</summary>
    private static string CacheKey(string artist, string? album)
        => $"{artist.Trim().ToLowerInvariant()}|{(album ?? "").Trim().ToLowerInvariant()}";
    /// <summary>The JSON serialiser for the artwork API answers.
    /// A published build is Native AOT, which serialises from this and never by reflection.</summary>
    [JsonSerializable(typeof(Artwork))]
    [JsonSerializable(typeof(DiscResult))]
    private sealed partial class ArtworkServiceJson : JsonSerializerContext;

}
