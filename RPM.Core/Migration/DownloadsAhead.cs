using System.Security.Cryptography;
using System.Text;
using RPM.Core.Import;

namespace RPM.Core.Migration;

/// <summary>What the download of one track's file gave.</summary>
internal abstract record Download
{
    private Download() { }

    /// <summary>The whole file, in the staging folder. Whoever takes it moves or deletes it.</summary>
    public sealed record Ready(string Path) : Download;

    /// <summary>The server gave no answer at all: it is switched off, asleep, or the network is down.</summary>
    public sealed record NoAnswer : Download;

    /// <summary>This computer's disk has no room for the file.</summary>
    public sealed record DiskFull : Download;

    /// <summary>The server no longer accepts the sign-in.</summary>
    public sealed record SignInExpired : Download;

    /// <summary>The server refused the file, or sent a part of it. This counts against the track.</summary>
    public sealed record Failed : Download;
}

/// <summary>
/// Downloads the files of a media server into the staging folder, a few at the same time, for an import that
/// files them one by one.
///
/// <para>The import asks for a track when it has its turn (<see cref="TakeAsync"/>). The next tracks of
/// <paramref name="coming"/> download at the same time. The file that was asked for always starts. A file
/// ahead of it starts only when <paramref name="mayStart"/> says that the disk has room.</para>
///
/// <para>A download writes nothing to the record or the library. It gives an outcome, and the import notes
/// it when the track has its turn, so the order in which the downloads end does not matter.</para>
///
/// <para>"No answer" and "disk full" say something about a moment, not about the file. A download ahead that
/// ended that way starts again at the next <see cref="TakeAsync"/>. So the import only waits for a server
/// that is away when the track has its turn.</para>
///
/// <para>Used from one thread at a time: the import's own loop. Disposing it stops the downloads that are
/// under way and deletes the files nobody took.</para>
/// </summary>
/// <param name="server">Null for a source without a server. Asking for a file is then an error.</param>
/// <param name="folder">The staging folder.</param>
/// <param name="coming">The tracks that need a download, in the order the import asks for them. It is read
/// one track at a time, when the next download can start.</param>
/// <param name="most">The most files that download, or wait to be taken, at once.</param>
/// <param name="mayStart">Whether the disk has room for this many more bytes: the next file and the files
/// that are under way.</param>
internal sealed class DownloadsAhead(
    IMediaServer? server, string folder, IEnumerable<SourceTrack> coming, int most, Func<long, bool> mayStart, CancellationToken ct)
    : IAsyncDisposable
{
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
    private readonly IEnumerator<SourceTrack> _coming = coming.GetEnumerator();
    private readonly Dictionary<string, (RemoteFile File, Task<Download> Task)> _begun = new(StringComparer.Ordinal);
    private readonly HashSet<string> _asked = new(StringComparer.Ordinal);

    // The next track of the list, read already but not started because the disk had no room for it.
    private SourceTrack? _held;

    /// <summary>The file of <paramref name="track"/>, once it is there. After <see cref="Download.NoAnswer"/>
    /// the same track can be asked for again.</summary>
    public async Task<Download> TakeAsync(SourceTrack track, RemoteFile file)
    {
        _asked.Add(track.SourceId);
        foreach (var (id, one) in _begun.ToList())
            if (one.Task.IsCompletedSuccessfully && one.Task.Result is Download.NoAnswer or Download.DiskFull)
                Begin(id, one.File);
        if (!_begun.ContainsKey(track.SourceId))
            Begin(track.SourceId, file);
        BeginAhead();

        try
        {
            return await _begun[track.SourceId].Task;
        }
        finally
        {
            _begun.Remove(track.SourceId);
        }
    }

    private void Begin(string id, RemoteFile file) =>
        _begun[id] = (file, Task.Run(() => FetchAsync(id, file, _stop.Token)));

    private void BeginAhead()
    {
        while (_begun.Count < most)
        {
            if (_held is null && !_coming.MoveNext())
                return;
            var next = _held ?? _coming.Current;
            _held = null;
            if (next.File is not RemoteFile file || _asked.Contains(next.SourceId) || _begun.ContainsKey(next.SourceId))
                continue;
            if (!mayStart(file.Size + _begun.Values.Where(b => !b.Task.IsCompleted).Sum(b => b.File.Size)))
            {
                _held = next;
                return;
            }
            Begin(next.SourceId, file);
        }
    }

    /// <summary>Downloads to a <c>.part</c> file, which gets its real name only when its length is the size
    /// the server gave. So a stop never leaves half a file under the real name.</summary>
    private async Task<Download> FetchAsync(string id, RemoteFile file, CancellationToken stop)
    {
        if (server is null)
            throw new InvalidOperationException("A media server track needs the server to download it.");

        Directory.CreateDirectory(folder);
        var final = Path.Combine(folder, Name(id) + file.Extension);
        var part = final + ".part";
        try
        {
            await using (var source = await server.OpenAsync(file, stop))
            await using (var target = File.Create(part))
                await source.CopyToAsync(target, stop);

            if (file.Size > 0 && new FileInfo(part).Length != file.Size)
                return new Download.Failed();
            File.Move(part, final, overwrite: true);
            return new Download.Ready(final);
        }
        catch (MediaServerSignInExpired)
        {
            return new Download.SignInExpired();
        }
        catch (Exception e) when (Unanswered(e, stop))
        {
            return new Download.NoAnswer();
        }
        catch (IOException e) when (OrganizeApplier.IsDiskFull(e))
        {
            return new Download.DiskFull();
        }
        catch (Exception e) when (e is HttpRequestException or IOException)
        {
            return new Download.Failed();
        }
        finally
        {
            Delete(part);   // not there after a whole download
        }
    }

    /// <summary>A request that got no answer from the server: no connection, or no reply in time. A
    /// reply with an error status is an answer, and counts against the track.</summary>
    private static bool Unanswered(Exception e, CancellationToken stop) => e switch
    {
        HttpRequestException { StatusCode: null } => true,
        TaskCanceledException when !stop.IsCancellationRequested => true,   // HttpClient's timeout
        _ => false,
    };

    private static string Name(string sourceId) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sourceId)))[..24];

    /// <summary>Deletes what a run that was killed left in the staging folder.</summary>
    public static void Clean(string folder)
    {
        if (!Directory.Exists(folder))
            return;
        foreach (var file in Directory.EnumerateFiles(folder))
            Delete(file);
    }

    private static void Delete(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        foreach (var (_, task) in _begun.Values)
        {
            try
            {
                if (await task is Download.Ready ready)
                    Delete(ready.Path);
            }
            catch (Exception)
            {
                // Stopped, or an error on a track that never had its turn. The next run downloads it again.
            }
        }
        _begun.Clear();
        _coming.Dispose();
        _stop.Dispose();
    }
}
