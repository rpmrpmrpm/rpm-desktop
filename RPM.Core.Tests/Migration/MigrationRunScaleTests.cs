using System.Diagnostics;
using Microsoft.Data.Sqlite;
using RPM.Core.Import;
using RPM.Core.Library;
using RPM.Core.Migration;
using RPM.Core.Models;

namespace RPM.Core.Tests;

/// <summary>
/// The work an import run does per track must not grow with the size of the library: reading every row
/// after each track would cost the square of it.
/// </summary>
[Collection(TimingCollection.Name)]
public class MigrationRunScaleTests : IDisposable
{
    private const int Small = 500;
    private const int Large = 5_000;

    private readonly string _top = Path.Combine(Path.GetTempPath(), $"rpmscale-{Guid.NewGuid():N}");

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_top, recursive: true); } catch { }
        GC.SuppressFinalize(this);
    }

    /// <summary>
    /// Compares a large import with a small one on the same machine, so the machine's speed does not matter.
    /// Ten times the tracks need about ten times the processor time; with a read of every row after each
    /// track they need about sixty times as much. The limit is between the two. Other work of the machine
    /// can spoil one comparison, so it gets three tries, and work that grows with the library fails all of them.
    /// </summary>
    [Fact]
    public async Task A_larger_library_costs_no_more_per_track_and_counts_its_bytes()
    {
        await RunAsync(Small);   // the first run also compiles the code it uses

        var limit = 2.5 * Large / Small;
        var ratios = new List<double>();
        do
        {
            var small = await RunAsync(Small);
            var large = await RunAsync(Large);
            ratios.Add(large / small);
        }
        while (ratios[^1] >= limit && ratios.Count < 3);

        Assert.True(ratios[^1] < limit,
            $"{Large / Small} times the tracks needed {string.Join(", ", ratios.Select(r => r.ToString("F1")))} times the processor time");
    }

    /// <summary>Runs an import of <paramref name="count"/> tracks into an empty library and returns the
    /// milliseconds of processor time it needed. Every file is missing, so each track is one quick note, and what
    /// is measured is the run's own work per track. Elapsed time would mostly measure the disk, which the
    /// record waits for after each track.</summary>
    private async Task<double> RunAsync(int count)
    {
        var root = Path.Combine(_top, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var tracks = Enumerable.Range(0, count).Select(i => Missing(root, i)).ToArray();
        var library = new SourceLibrary(SourceKind.MusicBee, "lib-1", "MusicBee", tracks, [], []);
        MigrationProgress? last = null;

        using var db = new LibraryDatabase(MirrorLocation.InFolder(root));
        var record = db.OpenMigration(library, MigrationDestination.ThisComputer);
        var rules = new FilingRules(NamingTemplate.ArtistAlbumNumberedTitle, OrganizeMode.Copy, MergedDiscs: true, root);
        var run = new MigrationRun(db, library, record, rules, null, new MigrationRunTests.FakeCloud(), Path.Combine(root, "staging"))
        {
            LibraryChanged = () => { },
        };

        var before = ProcessorTime();
        var end = await run.RunAsync(
            new MigrationRunTests.SyncProgress(p => { if (p.Stage == MigrationStage.Tracks) last = p; }), CancellationToken.None);
        var taken = ProcessorTime() - before;

        Assert.Equal(RunEnd.Finished, end);
        Assert.Equal(count, record.Counts().NotImported);
        Assert.Equal(tracks.Sum(t => t.SizeBytes), last!.BytesDone);
        return taken.TotalMilliseconds;
    }

    private static TimeSpan ProcessorTime()
    {
        using var process = Process.GetCurrentProcess();
        return process.TotalProcessorTime;
    }

    private static SourceTrack Missing(string root, int i)
    {
        var (album, title, track) = ($"Album {i / 100}", $"Song {i}", i % 100 + 1);
        var path = Path.Combine(root, "musicbee", "Band", album, $"{track:D2} {title}.wav");
        return new SourceTrack($"m{i}", new LocalFile(path), title, "Band", album, "Band", track, 1, 0, "", 1.0, 16_044, 0, false, 0, null, null);
    }
}
