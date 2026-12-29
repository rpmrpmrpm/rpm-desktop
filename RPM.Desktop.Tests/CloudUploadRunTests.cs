using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using RPM.Core.Cloud;
using RPM.Core.Library;
using RPM.Core.Metadata;
using RPM.Desktop.Services.Account;
using RPM.Desktop.Services.Cloud;
using RPM.Desktop.Services.Library;
using RPM.Desktop.Services.Shell;
using RPM.Fingerprint;

namespace RPM.Desktop.Tests;

/// <summary>
/// A whole upload run (<see cref="CloudSyncService.KickAsync"/>), with a real library of real files. Only the
/// server is a stand-in: it answers in the shapes the cloud API has, and counts what it was sent.
/// </summary>
public sealed class CloudUploadRunTests : IDisposable
{
    private static readonly TimeSpan Soon = TimeSpan.FromSeconds(20);

    private static readonly Lazy<bool> HasFfmpeg = new(() =>
    {
        try { return Make("anullsrc=d=0.1", Path.Combine(Path.GetTempPath(), $"rpm-probe-{Guid.NewGuid():N}.flac"), keep: false); }
        catch (System.ComponentModel.Win32Exception) { return false; }
    });

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rpm-upload-run-tests", Guid.NewGuid().ToString("n"));
    private readonly Store _store = new();
    private readonly Kept _log = new();
    private readonly LibraryService _library;
    private readonly CloudJobService _jobs;
    private readonly CloudSyncService _sync;

    public CloudUploadRunTests()
    {
        Directory.CreateDirectory(_dir);
        var auth = TestSessions.SignedOut();
        auth.SeedSession(new AuthService.Session(
            UserId: "u1", Email: "someone@example.com", DisplayName: "Someone",
            AccessToken: "access", RefreshToken: "refresh", ExpiresUtc: DateTime.UtcNow.AddHours(1)));

        _library = new LibraryService(auth);
        var cloud = new RpmCloudClient(
            new HttpClient(_store) { BaseAddress = new Uri("https://api.test/") }, new HttpClient(_store),
            _ => Task.FromResult<string?>("access"));

        // The reports of the uploads run one at a time, as they do on the UI thread.
        var ui = new Lock();
        _jobs = new CloudJobService(_library, report => { lock (ui) report(); });
        _sync = new CloudSyncService(
            _library, auth, new SettingsService(new SettingsService.Model(null, CloudMode: CloudSyncMode.All)), cloud, _jobs,
            new CloudMirrorService(_library, auth, cloud, new Quiet<CloudMirrorService>())
            {
                NetworkAllows = _ => ValueTask.FromResult(false),
            },
            Governor.Unattended, _log)
        {
            NetworkAllows = _ => ValueTask.FromResult(true),
        };
    }

    public void Dispose()
    {
        _library.Dispose();
        _sync.Dispose();
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    // ── the runs ──

    [Fact]
    public async Task A_library_goes_up_several_tracks_at_once_and_is_confirmed_in_batches()
    {
        if (!HasFfmpeg.Value) return;
        Open(tracks: 24);

        await RunAsync();

        Assert.Equal(24, Db.CountByCloudState(CloudState.Synced));
        Assert.Equal(24, _store.Confirmed.Count);
        Assert.Equal(24, _store.Confirmed.Select(c => c.GetProperty("rpmId").GetString()).Distinct().Count());
        Assert.All(_store.Confirmed, c => Assert.True(c.GetProperty("wantsRendition").GetBoolean()));

        // Several at once, and no more than the lanes give. The run is too short for a lane to be added.
        Assert.InRange(_store.MostPuts, 2, UploadLanes.Start);
        Assert.True(_store.Count("POST /cloud/upload/complete/batch") < 24, "every track was confirmed on its own");
        Assert.Equal(1, _store.MostConfirmations);

        // This computer makes no small copy, and does not ask for one a second time.
        Assert.DoesNotContain(_store.Seen, r => r.Contains("/cloud/rendition/", StringComparison.Ordinal));
        Assert.Equal(0, _store.Count("POST /cloud/transcode"));
        Assert.Empty(Db.CloudTracksWithLocalFiles(100));

        // Two albums, one cover each at most, and the counts of the chip.
        Assert.Equal((24, 24), (_jobs.Total, 24 - _jobs.Failed));
        Assert.Empty(_jobs.Working);
        Assert.Equal((false, 0, null, _store.Used), (_sync.Status.Running, _sync.Status.Failed, _sync.Status.CurrentTitle, _sync.Status.UsedBytes));
        Assert.Empty(Directory.Exists(Copies) ? Directory.GetFiles(Copies, "canon-*").Where(f => File.GetCreationTimeUtc(f) >= _started) : []);
    }

    [Fact]
    public async Task A_full_store_stops_the_run_and_leaves_the_rest_in_the_queue()
    {
        if (!HasFfmpeg.Value) return;
        Open(tracks: 12);
        _store.Room = track => 5 * track + track / 2;
        var told = 0;
        _sync.StorageFull += () => Interlocked.Increment(ref told);

        await RunAsync();

        // Every track has the same size, so five fit. Each was sent once, and none of the others was sent to
        // be refused.
        Assert.Equal(5, Db.CountByCloudState(CloudState.Synced));
        Assert.Equal(5, _store.Blobs);
        Assert.Equal(0, Db.CountByCloudState(CloudState.Error));
        Assert.Equal(0, Db.CountByCloudState(CloudState.Uploading));
        Assert.Equal(1, told);
        Assert.Equal(0, _jobs.Failed);
    }

    [Fact]
    public async Task One_track_that_fails_does_not_stop_the_others()
    {
        if (!HasFfmpeg.Value) return;
        Open(tracks: 8);
        _store.Refuse = title => title == "Song 3";

        await RunAsync();

        Assert.Equal(7, Db.CountByCloudState(CloudState.Synced));
        var failed = Assert.Single(Db.QueryByCloudState(CloudState.Error));
        Assert.Equal("Song 3", failed.Title);
        Assert.Equal(1, failed.CloudAttempts);
        Assert.Equal(1, _jobs.Failed);
    }

    [Fact]
    public async Task A_pause_puts_the_tracks_under_way_back_and_a_resume_sends_them_all()
    {
        if (!HasFfmpeg.Value) return;
        Open(tracks: 10);
        _store.Hold = new TaskCompletionSource();

        await _sync.ResumeAsync();
        await Until(() => _store.PutsNow >= 2);
        _sync.Pause();
        await Until(() => !_sync.Status.Running);

        Assert.Equal(10, Db.CountByCloudState(CloudState.Queued));
        Assert.Equal(CloudJobState.Paused, _jobs.State);
        Assert.Equal(0, _jobs.Failed);

        _store.Hold.SetResult();
        _store.Hold = null;
        await _sync.ResumeAsync();
        await Until(() => Db.CountByCloudState(CloudState.Synced) == 10 && !_sync.Status.Running);
        Assert.Equal(10, _store.Confirmed.Select(c => c.GetProperty("rpmId").GetString()).Distinct().Count());
    }

    [Fact]
    public async Task Tracks_without_the_small_copy_are_asked_for_and_a_track_the_store_denies_goes_up_again()
    {
        if (!HasFfmpeg.Value) return;
        Open(tracks: 4);
        foreach (var track in Db.Query())
        {
            Db.SetCloudState(track.Id, CloudState.Uploading);
            Assert.True(Db.MarkSynced(track.Id, "sha-" + track.Id, 1000, DateTime.UtcNow.Ticks));
        }
        var lost = Db.Query().First(t => t.Title == "Song 2");
        _store.Unknown = [lost.RpmId!];

        await RunAsync();

        Assert.Equal(1, _store.Count("POST /cloud/verify"));
        Assert.Equal(1, _store.Count("POST /cloud/transcode"));
        Assert.Equal(3, _store.AskedFor.Count);
        Assert.DoesNotContain(lost.RpmId, _store.AskedFor);
        Assert.Equal(CloudState.Local, Db.FindById(lost.Id)!.CloudState);

        // The next run sends the one that was lost, and asks nothing about the others.
        await RunAsync();
        Assert.Equal(CloudState.Synced, Db.FindById(lost.Id)!.CloudState);
        Assert.Equal(lost.RpmId, Assert.Single(_store.Confirmed).GetProperty("rpmId").GetString());
        Assert.Equal(1, _store.Count("POST /cloud/transcode"));
        Assert.Equal(1, _store.Blobs);
    }

    // ── the library ──

    private static string Copies => Path.Combine(Path.GetTempPath(), "rpm-cloud");
    private readonly DateTime _started = DateTime.UtcNow;

    private LibraryDatabase Db => _library.Db;

    /// <summary>A library of short files that differ in their audio, on two albums. The sync service does not
    /// hear of it before the test starts a run.</summary>
    private void Open(int tracks)
    {
        _sync.Pause();
        _library.Open(_dir);
        for (var i = 1; i <= tracks; i++)
        {
            var folder = Path.Combine(_dir, "Band", i % 2 == 0 ? "Even" : "Odd");
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, $"{i:00} Song {i}.wav");
            Assert.True(Make($"sine=frequency={200 + i * 10}:duration=1:sample_rate=8000", path, keep: true,
                "-metadata", $"title=Song {i}"));
            var id = Guid.NewGuid().ToString("D");
            Db.Upsert(LibraryDatabase.FromTrackInfo(TagReader.Read(path), _dir) with
            {
                RpmId = id, Title = $"Song {i}", Artist = "Band", Album = i % 2 == 0 ? "Even" : "Odd",
            });
        }
        Assert.Equal(tracks, Db.Query().Count);
    }

    private async Task RunAsync()
    {
        await _sync.ResumeAsync();
        await Until(() => !_sync.Status.Running && _jobs.State != CloudJobState.Running
            && Db.CountByCloudState(CloudState.Uploading) == 0);
        await _sync.RunEnded.WaitAsync(Soon);
        Assert.Empty(_log.Errors);
    }

    private async Task Until(Func<bool> done)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.Elapsed < Soon, $"it did not happen in time: {_sync.Status}, chip {_jobs.State}, " +
                $"puts {_store.PutsNow}, last {string.Join(", ", _store.Seen.TakeLast(5))}, log {string.Join("; ", _log.Errors)}");
            await Task.Delay(10);
        }
    }

    private static bool Make(string source, string path, bool keep, params string[] more)
    {
        var start = new ProcessStartInfo(ToolPaths.Ffmpeg)
        {
            RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
        };
        foreach (var arg in (string[])["-v", "error", "-y", "-f", "lavfi", "-i", source, .. more, path])
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        process.StandardError.ReadToEnd();
        process.WaitForExit();
        var made = process.ExitCode == 0 && File.Exists(path);
        if (!keep) File.Delete(path);
        return made;
    }

    // ── the stand-in for the API and the store ──

    private sealed class Store : HttpMessageHandler
    {
        private readonly Lock _gate = new();
        private readonly Dictionary<string, long> _sizes = [];
        private int _confirmations;

        public List<string> Seen { get; } = [];
        public List<JsonElement> Confirmed { get; } = [];
        public List<string> AskedFor { get; } = [];
        public int PutsNow { get; private set; }
        public int MostPuts { get; private set; }
        public int MostConfirmations { get; private set; }
        public int Blobs { get; private set; }
        public long Used { get; private set; }

        /// <summary>The account's limit, from the size of a track. Null for unlimited room.</summary>
        public Func<long, long>? Room { get; set; }
        public Func<string?, bool> Refuse { get; set; } = _ => false;
        public TaskCompletionSource? Hold { get; set; }
        public HashSet<string> Unknown { get; set; } = [];

        public int Count(string request) { lock (_gate) return Seen.Count(s => s == request); }

        private long Limit => Room is { } room && _sizes.Count > 0 ? room(_sizes.Values.First()) : 1_000_000_000;

        private string Quota() =>
            $$"""{"usedBytes":{{Used}},"quotaBytes":{{Limit}},"fileCount":{{Confirmed.Count}},"unlimited":{{(Room is null ? "true" : "false")}}}""";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var name = $"{request.Method} {path}";
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
            lock (_gate) Seen.Add(name);

            if (request.RequestUri.Host == "bucket.test")
                return await PutAsync(path, ct);

            JsonElement Sent() => JsonDocument.Parse(body).RootElement;
            switch (name)
            {
                case "GET /cloud/quota":
                    lock (_gate) return Json(Quota());

                case "POST /cloud/upload/init":
                    var init = Sent();
                    if (Refuse(init.GetProperty("title").GetString()))
                        return new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent("refused") };
                    lock (_gate) _sizes[init.GetProperty("rpmId").GetString()!] = init.GetProperty("canonicalSize").GetInt64();
                    return Json("""{"status":"upload","sidecarUrl":"https://bucket.test/sidecar","blobUrl":"https://bucket.test/blob"}""");

                case "POST /cloud/upload/complete/batch":
                    return await ConfirmAsync(Sent(), ct);

                case "POST /cloud/verify":
                    var files = Sent().GetProperty("rpmIds").EnumerateArray().Select(id => id.GetString()!).Select(id =>
                        Unknown.Contains(id)
                            ? $$"""{"rpmId":"{{id}}","ok":false,"reason":"no row"}"""
                            : $$"""{"rpmId":"{{id}}","ok":true}""");
                    return Json($$"""{"files":[{{string.Join(",", files)}}]}""");

                case "POST /cloud/transcode":
                    lock (_gate) AskedFor.AddRange(Sent().GetProperty("rpmIds").EnumerateArray().Select(id => id.GetString()!));
                    return Json($$"""{"kilobits":128,"ready":0,"queued":{{AskedFor.Count}}}""");

                default:
                    // Everything the run does beside the uploads, such as the playlists and the listing.
                    return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent("") };
            }
        }

        private async Task<HttpResponseMessage> PutAsync(string path, CancellationToken ct)
        {
            lock (_gate)
            {
                PutsNow++;
                MostPuts = Math.Max(MostPuts, PutsNow);
                if (path == "/blob") Blobs++;
            }
            try
            {
                await (Hold?.Task.WaitAsync(ct) ?? Task.Delay(30, ct));
            }
            finally
            {
                lock (_gate) PutsNow--;
            }
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
        }

        private async Task<HttpResponseMessage> ConfirmAsync(JsonElement request, CancellationToken ct)
        {
            lock (_gate) MostConfirmations = Math.Max(MostConfirmations, ++_confirmations);
            await Task.Delay(60, ct);
            lock (_gate)
            {
                _confirmations--;
                var items = new List<string>();
                foreach (var item in request.GetProperty("items").EnumerateArray())
                {
                    var id = item.GetProperty("rpmId").GetString()!;
                    var fits = Room is null || Used + _sizes[id] <= Limit;
                    if (fits)
                    {
                        Used += _sizes[id];
                        Confirmed.Add(item.Clone());
                    }
                    items.Add($$"""{"rpmId":"{{id}}","status":{{(fits ? 200 : 413)}}}""");
                }
                return Json($$"""{"items":[{{string.Join(",", items)}}],"quota":{{Quota()}}}""");
            }
        }

        private static HttpResponseMessage Json(string text) =>
            new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };
    }

    private sealed class Quiet<T> : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => false;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) { }
    }

    /// <summary>Keeps the errors. The run logs one when it stops for a reason nobody planned.</summary>
    private sealed class Kept : ILogger<CloudSyncService>
    {
        private readonly List<string> _errors = [];
        public IReadOnlyList<string> Errors { get { lock (_errors) return [.. _errors]; } }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel < LogLevel.Error) return;
            lock (_errors) _errors.Add(formatter(state, exception) + " " + exception);
        }
    }
}
