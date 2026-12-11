using System.Net.Http.Headers;
using System.Text.Json.Serialization;
using RPM.Core.Cloud;
using RPM.Core.Net;

namespace RPM.Desktop.Services.Account;

/// <summary>
/// Whether this account supports rpm. The advanced recognition layer depends on this answer.
///
/// <para>The app asks before it offers the layer. It does not find out by being refused halfway through
/// a run. The server makes the real decision either way. This class only lets the app know first.</para>
/// </summary>
public sealed partial class SupporterService
{
    private static readonly HttpClient Http = Wire.Outside(Destination.Service(AuthService.AccountsBase), TimeSpan.FromSeconds(100));

    private readonly AuthService _auth;
    private readonly Shell.SettingsService _settings;

    public SupporterService(AuthService auth, Shell.SettingsService settings)
    {
        _auth = auth;
        _settings = settings;

        // Support belongs to an account, so the answer must change when the account changes. Without this,
        // a signed-out machine kept the last supporter's standing. It would keep the gold backdrop, and run
        // the DJ and word alignment, for nobody.
        _auth.Changed += OnAccountChanged;
    }

    /// <summary>
    /// Someone signed in or out, so nothing known about the previous account applies any more.
    ///
    /// <para>Both directions clear the state, including the remembered end date. That date is the one thing
    /// here that outlives a session. It keeps a supporter on a train from being refused what they paid for.
    /// It is stored per machine. If it stayed after a sign-out, the next account would get the previous
    /// account's support until the server was asked. Clearing it loses nothing. Signing in needs the
    /// network, so the standing is read again straight after. The offline fallback is for a session that
    /// stays signed in.</para>
    /// </summary>
    private void OnAccountChanged()
    {
        Current = null;
        _settings.SupporterUntilUnix = 0;
        _settings.SupporterTester = false;
        Changed?.Invoke();

        // Ask about whoever has just arrived. Do it here, not on whichever screen opens first. The standing
        // decides what is shown behind the whole window. A supporter who signs in and sees the default
        // backdrop until they open Cloud settings has had their support applied in the wrong order.
        if (_auth.IsLoggedIn)
            Shell.Background.Run(() => GetAsync());
    }

    /// <param name="Supporter">The supporter features. The server sends true for paying supporters and
    /// for closed beta testers.</param>
    /// <param name="Tester">A closed beta tester who does not pay. False from a server that does not send
    /// the field.</param>
    /// <param name="StorageStop">The storage stop paid for now: free, gb100, gb250 or unlimited.</param>
    /// <param name="SupporterStore">apple or google while that store pays the longest, else null.</param>
    private sealed record MeBody(
        [property: JsonPropertyName("grSupporter")] bool Supporter,
        [property: JsonPropertyName("grSupporterUntil")] long SupporterUntil,
        [property: JsonPropertyName("grTester")] bool Tester = false,
        [property: JsonPropertyName("grStorageStop")] string? StorageStop = null,
        [property: JsonPropertyName("grSupporterStore")] string? SupporterStore = null);

    /// <summary>
    /// What is known about the account's support. Null means it could not be read at all (signed out, or
    /// offline). The UI shows that as unknown, not as "no". Saying "no" without the user having been given
    /// a real refusal would be a false claim.
    /// </summary>
    /// <param name="IsSupporter">Whether the account has the supporter features. Paying supporters and
    /// closed beta testers have them.</param>
    /// <param name="IsTester">A closed beta tester: the supporter features, 100 GB of cloud storage, no end
    /// date and no supporter's mark. <see cref="SupporterReach"/> and the settings pages read it.</param>
    /// <param name="Stop">The storage stop paid for now. Free for a tester who does not pay. Null when it is
    /// not known: a standing remembered from an earlier run has no stop, so nothing that offers a change of
    /// stop is drawn from it.</param>
    /// <param name="Store">apple or google when that store pays, else null. A store subscription is changed
    /// in the store, not here.</param>
    public sealed record Status(bool IsSupporter, DateTimeOffset? Until, bool IsTester, StorageStop? Stop, string? Store)
    {
        /// <summary>Reads the answer of <c>auth/me</c>. A storage stop that is missing or not known throws
        /// <see cref="FormatException"/>: an account whose stop is not known is not read as a free account.</summary>
        public static Status FromMe(string json)
        {
            var body = System.Text.Json.JsonSerializer.Deserialize(json, SupporterServiceJson.Default.MeBody)
                ?? throw new FormatException("The account answer is empty.");
            return new Status(
                body.Supporter,
                body.SupporterUntil > 0 ? DateTimeOffset.FromUnixTimeSeconds(body.SupporterUntil) : null,
                body.Supporter && body.Tester,
                StorageStops.FromWire(body.StorageStop),
                body.SupporterStore is "apple" or "google" ? body.SupporterStore : null);
        }
    }

    /// <summary>The last answer, or null when there has not been one this session. Anything that wants to
    /// draw the standing without waiting for a network call reads this. The cloud settings page draws from
    /// this, and then refreshes it.</summary>
    public Status? Current { get; private set; }

    /// <summary>
    /// The standing to act on, as opposed to the standing to draw.
    ///
    /// <para>This session's answer, if there is one. Otherwise it is the last answer the server gave on this
    /// machine. That answer is kept in settings and honoured until its date passes. This fallback lets a
    /// supporter run the DJ and word alignment on a train. Those features are limited here, not by a server,
    /// so "could not ask" must not count as "no". See <see cref="SupporterReach"/>.</para>
    ///
    /// <para><b>Signed out is not "could not ask".</b> Signed out means there is nobody to ask about. Support
    /// belongs to an account, and a session with no account has none, whatever the last account bought. The
    /// remembered date is cleared on sign-out too (see <see cref="OnAccountChanged"/>). This is the second half
    /// of the same rule. So no order of events can leave a signed-out window showing gold with the DJ switched
    /// on.</para>
    ///
    /// <para>It is null for an account that nobody has ever been told about, and for no account at all. This
    /// differs from <see cref="Current"/>. <see cref="Current"/> stays null until this session has really heard
    /// back. The settings page draws from <see cref="Current"/>, so it can show "unknown" and not claim a
    /// standing that it is only remembering. The gate uses this property, so it lets a remembered supporter
    /// through.</para>
    /// </summary>
    public Status? Standing =>
        Pretended ?? StandingFrom(
            _auth.IsLoggedIn, Current, _settings.SupporterUntilUnix, _settings.SupporterTester, DateTimeOffset.UtcNow);

#if DEBUG
    /// <summary>
    /// A standing to act on, used instead of the account's own. It lets both sides of each gate be tested
    /// without buying support and cancelling it again. Null uses the real account.
    ///
    /// <para>This works in Debug builds only. It is here, not at each gate, because every locally enforced
    /// feature reads <see cref="Standing"/>. One switch moves all of them, and none of them needs to know it
    /// exists. It cannot change the cloud bitrate. That is decided in the Lambda from the caller's real
    /// token, and nothing on this machine can change that decision.</para>
    /// </summary>
    public bool? Pretend
    {
        get => _settings.SupporterPretend switch { 1 => true, 2 => false, _ => null };
        set
        {
            _settings.SupporterPretend = value switch { true => 1, false => 2, _ => 0 };

            // This raises the same event that a real answer raises. Every screen that follows the standing
            // then follows this change too. There is no second path to keep in step.
            Changed?.Invoke();
        }
    }
#endif

    /// <summary>
    /// The pretended standing, or null when there is none. There is always none outside a debug build. A
    /// pretended supporter gets an end date one year away, so nothing downstream sees the support as about
    /// to run out.
    ///
    /// <para><b>Only over an account.</b> The pretend switch stands in for the server's answer about the
    /// person who is signed in. When nobody is signed in, there is nobody to answer about. So the switch
    /// pretends nothing, and the signed-out path is the real one. Without this check, the switch would
    /// defeat the very gate that a tester signs out to check. The window would stay gold with no account
    /// behind it, a state the app cannot actually reach.</para>
    /// </summary>
    private Status? Pretended =>
#if DEBUG
        _auth.IsLoggedIn && Pretend is { } pretend
            ? new Status(pretend, pretend ? DateTimeOffset.UtcNow.AddYears(1) : null, IsTester: false,
                Stop: pretend ? StorageStop.Unlimited : StorageStop.Free, Store: null)
            : null;
#else
        null;
#endif

    /// <summary>
    /// The rule behind <see cref="Standing"/>, with both of its inputs passed in: what this session heard,
    /// and what the last session wrote down. It is kept separate, so the rule can be read and tested without
    /// a settings file, a token or a network. It decides whether a supporter on a train keeps what they paid for.
    /// </summary>
    /// <param name="signedIn">Whether there is an account at all. There is no default. Support belongs to an
    /// account, so every caller must say whether there is one. A caller that forgot would give a signed-out
    /// window the last supporter's gold, DJ and word alignment.</param>
    /// <param name="asked">This session's answer from the server, or null if it has not heard back.</param>
    /// <param name="rememberedUntilUnix">The end date the server last gave on this machine. 0 means both
    /// "not a supporter" and "never told". For this rule, the two are the same.</param>
    /// <param name="rememberedTester">Whether the server last said this account is a closed beta tester.
    /// A tester has no end date, so the mark is remembered on its own and kept until the server says
    /// otherwise or the account changes.</param>
    public static Status? StandingFrom(
        bool signedIn, Status? asked, long rememberedUntilUnix, bool rememberedTester, DateTimeOffset now)
    {
        // Nobody is signed in, so there is nobody to be a supporter. This is not the same as "could not ask".
        // The remembered date below covers that case: a session that has an account but cannot reach the server.
        if (!signedIn)
            return null;

        if (asked is { } fresh)
            return fresh;

        if (rememberedTester)
            return new Status(true, null, IsTester: true, Stop: null, Store: null);

        if (rememberedUntilUnix <= 0)
            return null;

        // Expired support is kept as an answer, not as no answer. That tells an account that has lapsed apart
        // from one nobody has heard of. So a lapsed supporter is refused straight away, and is not let through
        // until the next successful read.
        var ends = DateTimeOffset.FromUnixTimeSeconds(rememberedUntilUnix);
        return new Status(ends > now, ends, IsTester: false, Stop: null, Store: null);
    }

    /// <summary>Raised when <see cref="Current"/> changes, so a page that shows it can follow.</summary>
    public event Action? Changed;

    public async Task<Status?> GetAsync(CancellationToken ct = default)
    {
        // Who is being asked about. This is checked again when the answer arrives, because the two moments
        // differ. If the user signs out while the request is in flight, this would write the leaving account's
        // support over the empty state that sign-out just wrote. That would show gold for nobody. It is the same
        // guard, for the same reason, as PeerFaces.FetchSelfAsync.
        var asked = _auth.UserId;

        try
        {
            if (await _auth.GetAccessTokenAsync() is not { Length: > 0 } token)
                return null;

            using var req = new HttpRequestMessage(HttpMethod.Get, "auth/me");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var resp = await Http.SendAsync(req, ct);
            if (!resp.IsSuccessStatusCode)
                return null;

            var status = Status.FromMe(await resp.Content.ReadAsStringAsync(ct));

            if (!string.Equals(_auth.UserId, asked, StringComparison.Ordinal))
                return null;

            return Remember(status);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// What the accounts service gave when asked for a page to pay at: an address, an account that has
    /// never paid through Stripe, or no answer. The last two are different, so a failure is never shown
    /// as "this account has no subscription".
    /// </summary>
    public abstract record PaymentPage
    {
        private PaymentPage() { }

        /// <summary>A Stripe page for the signed-in account: the checkout, or the customer portal.</summary>
        public sealed record At(string Url) : PaymentPage;

        /// <summary>The account has never started a Stripe checkout, so there is no portal to open.</summary>
        public sealed record NoPayments : PaymentPage;

        /// <summary>The account pays through a store: <c>apple</c> (the App Store) or <c>google</c> (Google
        /// Play). The subscription is managed there, and the app says so.</summary>
        public sealed record InStore(string Store) : PaymentPage
        {
            /// <summary>The string that says where to manage the subscription.</summary>
            public string NoteKey => Store == "apple" ? "Supporter_ManageInAppStore" : "Supporter_ManageInGooglePlay";
        }

        /// <summary>No page could be had: signed out, offline, or the service refused.</summary>
        public sealed record Failed : PaymentPage;

        /// <summary>
        /// Reads the service's answer. Only an <c>https</c> address is accepted, because the app opens it
        /// in the browser without asking. A 404 is the service saying the account has no Stripe payments;
        /// it names the store when a store subscription pays.
        /// </summary>
        public static PaymentPage Read(System.Net.HttpStatusCode status, string? body)
        {
            if (status == System.Net.HttpStatusCode.NotFound) return StoreIn(body) is { } store ? new InStore(store) : new NoPayments();
            if ((int)status is < 200 or > 299 || string.IsNullOrEmpty(body)) return new Failed();

            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(body);
                return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && json.RootElement.TryGetProperty("url", out var url)
                    && url.ValueKind == System.Text.Json.JsonValueKind.String
                    && Uri.TryCreate(url.GetString(), UriKind.Absolute, out var address)
                    && address.Scheme == Uri.UriSchemeHttps
                        ? new At(address.AbsoluteUri)
                        : new Failed();
            }
            catch (System.Text.Json.JsonException)
            {
                return new Failed();
            }
        }

        /// <summary>The store a 404 names, when it is one the app knows.</summary>
        private static string? StoreIn(string? body)
        {
            if (string.IsNullOrEmpty(body)) return null;
            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(body);
                return json.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object
                    && json.RootElement.TryGetProperty("store", out var store)
                    && store.ValueKind == System.Text.Json.JsonValueKind.String
                    && store.GetString() is "apple" or "google"
                        ? store.GetString()
                        : null;
            }
            catch (System.Text.Json.JsonException)
            {
                return null;
            }
        }
    }

    /// <summary>A Stripe Checkout for the monthly subscription of a paid storage stop, or the customer
    /// portal when the account already pays. The accounts service decides which.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stop"/> is Free, which is not paid for.</exception>
    public Task<PaymentPage> CheckoutAsync(StorageStop stop, CancellationToken ct = default)
    {
        if (!StorageStops.IsPaid(stop)) throw new ArgumentOutOfRangeException(nameof(stop), stop, "Free is not paid for.");
        return PaymentPageAsync("supporter/checkout", StopBody(stop), ct);
    }

    /// <summary>The Stripe customer portal, where a supporter cancels or changes the card.</summary>
    public Task<PaymentPage> ManageAsync(CancellationToken ct = default) => PaymentPageAsync("supporter/manage", "{}", ct);

    private static string StopBody(StorageStop stop) => $$"""{"stop":"{{StorageStops.WireName(stop)}}"}""";

    /// <summary>The body of a change of stop. <paramref name="up"/> is whether the app showed that the change is
    /// charged today; the server never charges a change shown as free.</summary>
    public static string ChangeBody(StorageStop stop, bool up) =>
        $$"""{"stop":"{{StorageStops.WireName(stop)}}","up":{{(up ? "true" : "false")}}""" + "}";

    private async Task<PaymentPage> PaymentPageAsync(string path, string body, CancellationToken ct)
    {
        try
        {
            if (await PostAsync(path, body, ct) is not { } answer)
                return new PaymentPage.Failed();
            return PaymentPage.Read(answer.Status, answer.Body);
        }
        catch
        {
            return new PaymentPage.Failed();
        }
    }

    /// <summary>
    /// The answer to a change of storage stop. <see cref="Up"/> is paid and applied now. <see cref="Down"/>
    /// starts when the paid month ends: the stop paid for now lasts until <c>KeepsUntil</c>. A declined card
    /// and an account with no Stripe subscription are answers of their own, so neither is shown as a failure.
    /// </summary>
    public abstract record StopChange
    {
        private StopChange() { }

        public sealed record Up(StorageStop Stop) : StopChange;
        public sealed record Down(StorageStop Stop, DateTimeOffset KeepsUntil) : StopChange;

        /// <summary>The account already pays for the stop.</summary>
        public sealed record Same : StopChange;

        /// <summary>The card was refused for a move up. Nothing changed.</summary>
        public sealed record Declined : StopChange;

        /// <summary>The account has no Stripe subscription to change, such as support given by hand.</summary>
        public sealed record NoSubscription : StopChange;

        public sealed record Failed : StopChange;

        /// <summary>Reads the service's answer. A success that names no paid stop is a failure.</summary>
        public static StopChange Read(System.Net.HttpStatusCode status, string? body)
        {
            if (status == System.Net.HttpStatusCode.PaymentRequired) return new Declined();
            if (status == System.Net.HttpStatusCode.NotFound) return new NoSubscription();
            if ((int)status is < 200 or > 299 || string.IsNullOrEmpty(body)) return new Failed();

            try
            {
                using var json = System.Text.Json.JsonDocument.Parse(body);
                var root = json.RootElement;
                if (root.ValueKind != System.Text.Json.JsonValueKind.Object) return new Failed();
                if (root.TryGetProperty("same", out var same) && same.ValueKind == System.Text.Json.JsonValueKind.True)
                    return new Same();
                if (!root.TryGetProperty("stop", out var wire) || wire.ValueKind != System.Text.Json.JsonValueKind.String
                    || !root.TryGetProperty("up", out var up))
                    return new Failed();

                var stop = StorageStops.FromWire(wire.GetString());
                if (!StorageStops.IsPaid(stop)) return new Failed();
                if (up.ValueKind == System.Text.Json.JsonValueKind.True) return new Up(stop);
                return up.ValueKind == System.Text.Json.JsonValueKind.False
                    && root.TryGetProperty("keepsUntil", out var until) && until.TryGetInt64(out var seconds)
                        ? new Down(stop, DateTimeOffset.FromUnixTimeSeconds(seconds))
                        : new Failed();
            }
            catch (Exception ex) when (ex is System.Text.Json.JsonException or FormatException)
            {
                return new Failed();
            }
        }
    }

    /// <summary>
    /// Moves the account's Stripe subscription to another paid stop, without leaving the app. After a
    /// change the account is read again, so <see cref="Current"/> and every page that follows it show the
    /// service's stop. <paramref name="up"/> is whether the app showed that the change is charged today
    /// (<see cref="SupporterOffer.Action.Change"/>).
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="stop"/> is Free: stopping is done in
    /// the Stripe portal.</exception>
    public async Task<StopChange> ChangeStopAsync(StorageStop stop, bool up, CancellationToken ct)
    {
        if (!StorageStops.IsPaid(stop)) throw new ArgumentOutOfRangeException(nameof(stop), stop, "Free is not paid for.");

        StopChange change;
        try
        {
            change = await PostAsync("supporter/change", ChangeBody(stop, up), ct) is { } answer
                ? StopChange.Read(answer.Status, answer.Body)
                : new StopChange.Failed();
        }
        catch
        {
            return new StopChange.Failed();
        }

        if (change is StopChange.Up or StopChange.Down)
            await GetAsync(ct);
        return change;
    }

    /// <summary>Posts a JSON body with the account's token. Null when there is no token.</summary>
    private async Task<(System.Net.HttpStatusCode Status, string Body)?> PostAsync(string path, string body, CancellationToken ct)
    {
        if (await _auth.GetAccessTokenAsync() is not { Length: > 0 } token)
            return null;

        using var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await Http.SendAsync(req, ct);
        return (resp.StatusCode, await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>
    /// Keeps the answer, and raises <see cref="Changed"/> if the answer is new.
    ///
    /// <para>A failed read is never remembered as "no". <see cref="Current"/> holds the last thing the server
    /// actually said. The UI shows unknown when it is null, not a stale denial.</para>
    /// </summary>
    private Status Remember(Status status)
    {
        var news = Current != status;
        Current = status;

        // Kept for the next run. It is written only from something the server said. A supporter with no end
        // date is not a shape that this account model produces, because 0 is how "not a supporter" is written.
        // So an answer with no end date is remembered as nothing, not as support that never expires.
        _settings.SupporterUntilUnix = status is { IsSupporter: true, IsTester: false, Until: { } ends }
            ? ends.ToUnixTimeSeconds()
            : 0;
        _settings.SupporterTester = status.IsTester;

        if (news) Changed?.Invoke();
        return status;
    }
    /// <summary>What the account API says about this user.
    /// A published build is Native AOT, which serializes from this, and never by reflection.</summary>
    [JsonSerializable(typeof(MeBody))]
    private sealed partial class SupporterServiceJson : JsonSerializerContext;

}
