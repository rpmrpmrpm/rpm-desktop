using RPM.Core.Cloud;

namespace RPM.Desktop.Presentation.Main.LeftPane;

/// <summary>
/// The online dot's heartbeat: while the reader is signed in and has "Show when I'm online" on, this computer
/// tells the server every two minutes (and once straight away) that they are using rpm. The server calls them
/// online for five minutes after the last beat, so a computer that stops beating goes grey on its own.
///
/// <list type="bullet">
/// <item>The switch is read from the reader's own profile once they are signed in (again two minutes later
/// when that fails), and set by the settings page (<see cref="Learn"/>). Until it is known, nothing is
/// sent.</item>
/// <item>Signing out and quitting clear the dot at once (<c>DELETE profile/presence</c>), best effort, at
/// most two seconds, never holding either up.</item>
/// <item>Failures are silent; the next beat is the only retry.</item>
/// </list>
///
/// <para>Each send asks the governor first (network lane, last wave, not before the app is ready), as the
/// other profile reporters do. All state is touched on the UI thread, except the sign-out, which only
/// reads the switch and cancels the beat.</para>
/// </summary>
internal sealed class PresenceBeat
{
    private static readonly TimeSpan Every = TimeSpan.FromMinutes(2);

    /// <summary>How long the sign-out and the quit wait for the server to clear the dot.</summary>
    internal static readonly TimeSpan LeaveCap = TimeSpan.FromSeconds(2);

    private static RpmCommunityClient Community => App.Services.GetRequiredService<RpmCommunityClient>();
    private static AuthService Auth => App.Services.GetRequiredService<AuthService>();

    private readonly Microsoft.UI.Dispatching.DispatcherQueue _ui;

    private readonly Services.Shell.Sweep _sweep = App.Services.GetRequiredService<Services.Shell.Governor>()
        .Pass("presence", Services.Shell.Lane.Network, Services.Shell.Wave.Last, notBefore: Services.Shell.Phase.Ready);

    /// <summary>The account the switch below belongs to; null while signed out.</summary>
    private string? _for;

    /// <summary>The reader's own switch, as last read or set; null until it is known.</summary>
    private bool? _shares;

    /// <summary>The read of the switch for this sign-in, cancelled by the next sign-in or a sign-out.</summary>
    private CancellationTokenSource? _account;

    /// <summary>The beat, while it runs.</summary>
    private CancellationTokenSource? _beating;

    /// <summary>Made on the UI thread, by the main page, after the first screen.</summary>
    public PresenceBeat()
    {
        _ui = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread();
        Current = this;
        Auth.Changed += () => _ui.TryEnqueue(OnAccount);
        Auth.SigningOut += OnSigningOut;
        OnAccount();
    }

    /// <summary>The one beat, for the settings page and the quit. Null until the main page makes it.</summary>
    public static PresenceBeat? Current { get; private set; }

    /// <summary>The reader's switch was read or changed. Raised on the UI thread; the reader's own page draws
    /// its dot again.</summary>
    public static event Action? SwitchChanged;

    /// <summary>The signed-in reader's own switch: true, false, or null while it is not known yet. Read on
    /// the UI thread.</summary>
    public static bool? Shares =>
        Current is { } beat && beat._for is { } id && id == Auth.UserId ? beat._shares : null;

    /// <summary>The switch, as the server now holds it: from the settings page after a change, or from a
    /// read of the own profile. On starts the beat (one straight away), off stops it. On the UI thread.</summary>
    public void Learn(bool on)
    {
        if (Auth.UserId is not { Length: > 0 } id)
            return;
        if (id != _for)
        {
            _for = id;
            _account?.Cancel();
            _account = null;
        }
        var was = _shares;
        _shares = on;
        if (on)
            Start();
        else
            StopBeating();
        if (was != on)
        {
            ListeningShare.Say($"presence {(on ? "on" : "off")}");
            SwitchChanged?.Invoke();
        }
    }

    /// <summary>The app is closing: clears the dot when this computer was keeping it green. The caller
    /// waits for the task, for no longer than <see cref="LeaveCap"/>. On the UI thread.</summary>
    public static Task Leave()
    {
        if (Current is not { } beat || beat._shares is not true)
            return Task.CompletedTask;
        beat._beating?.Cancel();
        return Clear();
    }

    private void OnAccount()
    {
        var id = Auth.UserId is { Length: > 0 } signedIn ? signedIn : null;
        if (id == _for)
            return;
        _for = id;
        _shares = null;
        _account?.Cancel();
        _account = null;
        StopBeating();
        if (id is not null)
        {
            var account = _account = new CancellationTokenSource();
            _ = ReadAsync(account.Token);
        }
        SwitchChanged?.Invoke();
    }

    /// <summary>Reads the switch from the own profile, again every two minutes until it is known.</summary>
    private async Task ReadAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _shares is null)
        {
            try
            {
                RpmPersonProfile? own;
                using (var slot = await _sweep.Next(ct))
                {
                    if (!slot.Go)
                        return;
                    own = await Community.GetOwnPersonAsync(ct);
                }
                if (ct.IsCancellationRequested || _shares is not null)
                    return;
                if (own is not null)
                {
                    Learn(own.SharesPresence);
                    return;
                }
            }
            catch (Exception ex) when (Quiet(ex))
            {
                // Asked again at the next beat.
            }
            if (!await WaitAsync(ct))
                return;
        }
    }

    private void Start()
    {
        if (_beating is not null)
            return;
        var beating = _beating = new CancellationTokenSource();
        _ = BeatAsync(beating.Token);
    }

    private void StopBeating()
    {
        _beating?.Cancel();
        _beating = null;
    }

    private async Task BeatAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var slot = await _sweep.Next(ct);
                if (!slot.Go)
                    return;
                await Community.BeatPresenceAsync(ct);
            }
            catch (Exception ex) when (Quiet(ex))
            {
                // The next beat is the retry.
            }
            if (!await WaitAsync(ct))
                return;
        }
    }

    private static async Task<bool> WaitAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Every, ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>On the way out of the account, while the token still works. <see cref="AuthService.Logout"/>
    /// waits for this on its own thread, usually the UI thread, so the call runs on the pool.</summary>
    private Task OnSigningOut()
    {
        if (_shares is not true)
            return Task.CompletedTask;
        _beating?.Cancel();
        return Clear();
    }

    /// <summary>Clears the dot, within <see cref="LeaveCap"/>, on the pool. Never throws.</summary>
    private static Task Clear() => Task.Run(async () =>
    {
        using var cap = new CancellationTokenSource(LeaveCap);
        try
        {
            await Community.ClearPresenceAsync(cap.Token).ConfigureAwait(false);
            ListeningShare.Say("presence cleared");
        }
        catch (Exception ex) when (Quiet(ex))
        {
            // The dot goes grey on its own five minutes after the last beat.
        }
    });

    private static bool Quiet(Exception ex) =>
        ex is HttpRequestException or OperationCanceledException or RpmCommunityRejectedException
            or InvalidOperationException or System.Text.Json.JsonException;
}
