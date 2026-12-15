using System.Globalization;
using RPM.Core.Cloud.Linked;

namespace RPM.Desktop.Presentation.Settings;

/// <summary>The count of one ticked folder, as the folder picker knows it.</summary>
public abstract record TallyState
{
    private TallyState() { }

    /// <summary>The server is counting the folder.</summary>
    public sealed record Counting : TallyState;

    /// <summary>The count failed. The folder's tracks are not known.</summary>
    public sealed record Failed : TallyState;

    /// <summary>The folder is counted. A count that stopped early is not complete, and its numbers are the
    /// least there are.</summary>
    public sealed record Counted(FolderTally Tally) : TallyState;
}

/// <summary>The read of one folder in the folder picker.</summary>
public abstract record FolderRead
{
    private FolderRead() { }

    public sealed record Reading : FolderRead;

    public sealed record Failed : FolderRead;

    public sealed record Done(DriveContents Contents) : FolderRead;
}

/// <summary>
/// The reads of the folders in the folder picker, by key. A read is started only through
/// <see cref="Start"/>, which refuses a folder that is being read or was read: two Try again buttons for one
/// folder start one read, and a later failure can never replace a good read.
/// </summary>
public sealed class FolderReads
{
    private readonly Dictionary<string, FolderRead> _reads = [];

    /// <summary>The read of <paramref name="key"/>, or null when it was never started.</summary>
    public FolderRead? this[string key] => _reads.GetValueOrDefault(key);

    public IEnumerable<FolderRead> All => _reads.Values;

    /// <summary>Marks the read of <paramref name="key"/> as running. False when it is running or done, and
    /// then the caller does not read.</summary>
    public bool Start(string key)
    {
        if (_reads.GetValueOrDefault(key) is FolderRead.Reading or FolderRead.Done)
            return false;
        _reads[key] = new FolderRead.Reading();
        return true;
    }

    /// <summary>Keeps the answer of a read that <see cref="Start"/> started.</summary>
    public void Finish(string key, FolderRead read)
    {
        if (read is FolderRead.Reading)
            throw new ArgumentException("A finished read is done or failed.", nameof(read));
        _reads[key] = read;
    }
}

/// <summary>What the foot of the folder picker says about the ticked folders.</summary>
public abstract record PickerTotal
{
    private PickerTotal() { }

    /// <summary>Nothing is ticked, so rpm reads nothing.</summary>
    public sealed record Nothing : PickerTotal;

    /// <summary>A ticked folder is still being counted.</summary>
    public sealed record Counting(int Folders) : PickerTotal;

    /// <summary>A count failed, so the total is not known.</summary>
    public sealed record Failed : PickerTotal;

    /// <summary>Every ticked folder is counted. <paramref name="AtLeast"/> is true when a count stopped
    /// early.</summary>
    public sealed record Sum(int Tracks, bool AtLeast, int Folders, long Bytes) : PickerTotal;
}

/// <summary>
/// What the folder picker of a linked storage account says about the folders it shows: the total of the
/// ticked folders at the foot, the count on a ticked row, the line under the chosen folder's name, and
/// which folder the right pane shows. The web app has the same rules (src/linked/picker.ts); change both.
/// </summary>
public static class LinkedPickerText
{
    /// <summary>
    /// The count of a ticked folder without the folders left out of it, or null while one of these counts
    /// was not started. A left-out folder that a closer ticked folder holds is taken off there. One count
    /// that failed makes the whole unknown: a wrong number would look exact.
    /// </summary>
    public static TallyState? TallyOf(
        LinkedFolder folder, IReadOnlyList<LinkedFolder> ticked, IReadOnlyList<LinkedFolder> leftOut,
        IReadOnlyDictionary<string, TallyState> tallies)
    {
        var own = tallies.GetValueOrDefault(folder.Id);
        var without = leftOut
            .Where(f => IsInside(f.Path, folder.Path)
                && !ticked.Any(t => IsInside(t.Path, folder.Path) && IsInside(f.Path, t.Path)))
            .Select(f => tallies.GetValueOrDefault(f.Id))
            .ToList();
        if (own is TallyState.Failed || without.Any(count => count is TallyState.Failed)) return new TallyState.Failed();
        if (own is null || without.Contains(null)) return null;

        if (own is not TallyState.Counted { Tally: var tally }) return own;
        int tracks = tally.Tracks;
        long bytes = tally.Bytes;
        var complete = tally.Complete;
        foreach (var count in without)
        {
            if (count is not TallyState.Counted { Tally: var less }) return new TallyState.Counting();
            tracks -= less.Tracks;
            bytes -= less.Bytes;
            complete &= less.Complete;
        }
        // A count that stopped early can be smaller than the count of a folder inside it.
        return new TallyState.Counted(new FolderTally(Math.Max(0, tracks), Math.Max(0, bytes), complete));
    }

    /// <summary>The total of the ticked folders, without the folders left out of them. One count that failed
    /// makes the total unknown: a smaller number would look exact and be wrong.</summary>
    public static PickerTotal Total(
        IReadOnlyList<LinkedFolder> ticked, IReadOnlyList<LinkedFolder> leftOut, IReadOnlyDictionary<string, TallyState> tallies)
    {
        if (ticked.Count == 0) return new PickerTotal.Nothing();
        var counts = ticked.Select(folder => TallyOf(folder, ticked, leftOut, tallies)).ToList();
        if (counts.Any(count => count is TallyState.Failed)) return new PickerTotal.Failed();

        int tracks = 0;
        long bytes = 0;
        var atLeast = false;
        foreach (var count in counts)
        {
            if (count is not TallyState.Counted { Tally: var tally }) return new PickerTotal.Counting(ticked.Count);
            tracks += tally.Tracks;
            bytes += tally.Bytes;
            atLeast |= !tally.Complete;
        }
        return new PickerTotal.Sum(tracks, atLeast, ticked.Count, bytes);
    }

    /// <summary>The total in words, one piece per fact, to be joined with a middle dot.</summary>
    public static IReadOnlyList<Sentence> TotalText(PickerTotal total) => total switch
    {
        PickerTotal.Nothing => [Sentence.Of("Linked_ReadsNone")],
        PickerTotal.Counting counting => [Sentence.Of("Linked_Counting"), Folders(counting.Folders)],
        PickerTotal.Failed => [Sentence.Of("Linked_CountFailed")],
        PickerTotal.Sum sum => sum.Bytes > 0
            ? [Tracks(sum.Tracks, sum.AtLeast), Folders(sum.Folders), Bytes(sum.Bytes)]
            : [Tracks(sum.Tracks, sum.AtLeast), Folders(sum.Folders)],
        _ => throw new ArgumentOutOfRangeException(nameof(total)),
    };

    /// <summary>The count on the row of a ticked folder, or null while it is not known.</summary>
    public static Sentence? RowCount(TallyState? tally) =>
        tally is TallyState.Counted { Tally: var counted } ? Tracks(counted.Tracks, !counted.Complete) : null;

    /// <summary>A size in the unit that keeps the number small, as the track lists write it. The unit is a
    /// string key because French uses octets (Ko, Mo, Go).</summary>
    public static Sentence Bytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => Sentence.Of("Unit_GB", Number(bytes / (1024d * 1024 * 1024), "0.##")),
        >= 1024 * 1024 => Sentence.Of("Unit_MB", Number(bytes / (1024d * 1024), "0.#")),
        >= 1024 => Sentence.Of("Unit_KB", Number(bytes / 1024d, "0")),
        _ => Sentence.Of("Unit_Bytes", Number(bytes, "0")),
    };

    /// <summary>The last part of a path: <c>OutKast</c> for <c>/Music/OutKast</c>.</summary>
    public static string NameOf(string path)
    {
        var trimmed = path.TrimEnd('/');
        var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
        return name.Length > 0 ? name : path;
    }

    /// <summary>
    /// The folder the right pane shows: the one the person chose, else the first folder saved for the
    /// account. Null is the root of the drive. It takes the saved folders from the account, which do not
    /// change while the window is open, and not the selection: selecting a folder in the pane must not move
    /// the pane into it.
    /// </summary>
    public static DriveFolder? Chosen(DriveFolder? picked, LinkedSourceEntry account)
    {
        if (picked is not null) return picked;
        var saved = account.Folders;
        return saved.Count > 0 ? new DriveFolder(saved[0].Id, saved[0].Path, NameOf(saved[0].Path)) : null;
    }

    /// <summary>
    /// The line under the chosen folder's name: the folder it is in, how many folders and tracks it holds,
    /// their formats and their size. Each piece is left out when there is nothing to say. A piece is a
    /// <see cref="Sentence"/>, or a string that is shown as it is.
    /// </summary>
    public static IReadOnlyList<object> Summary(DriveContents contents, string? parentName)
    {
        var pieces = new List<object>();
        if (!string.IsNullOrEmpty(parentName)) pieces.Add(parentName);
        if (contents.Folders.Count > 0) pieces.Add(Folders(contents.Folders.Count));
        if (contents.Files.Count > 0)
        {
            pieces.Add(Tracks(contents.Files.Count, atLeast: false));
            pieces.Add(string.Join(", ", contents.Files.Select(f => f.Format).Where(f => f.Length > 0).Distinct()));
            var bytes = contents.Files.Sum(f => f.Size);
            if (bytes > 0) pieces.Add(Bytes(bytes));
        }
        return pieces;
    }

    // Whether path is inside the folder at outer. Providers compare paths without regard to case.
    internal static bool IsInside(string path, string outer) =>
        path.StartsWith(outer.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase);

    private static Sentence Tracks(int tracks, bool atLeast) =>
        atLeast ? Sentence.Of("Linked_TrackCountAtLeast", tracks)
        : tracks == 1 ? Sentence.Of("Linked_TrackCountOne")
        : Sentence.Of("Linked_TrackCount", tracks);

    private static Sentence Folders(int folders) =>
        folders == 1 ? Sentence.Of("Linked_FolderCountOne") : Sentence.Of("Linked_FolderCount", folders);

    private static string Number(double value, string format) => value.ToString(format, CultureInfo.CurrentCulture);
}
