using RPM.Core.Cloud.Linked;
using RPM.Desktop.Services.Cloud;
using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Settings;

/// <summary>A sentence from the string table: its key, and what fills its placeholders. An argument may
/// itself be a <see cref="Sentence"/>, which is put in as its own text.</summary>
public sealed record Sentence(string StringKey, IReadOnlyList<object> Args)
{
    public static Sentence Of(string key, params object[] args) => new(key, args);

    /// <summary>The sentence in the app's language.</summary>
    public string Text => Args.Count == 0
        ? Loc.Get(StringKey)
        : Loc.Format(StringKey, [.. Args.Select(a => a is Sentence inner ? inner.Text : a)]);

    public bool Equals(Sentence? other) =>
        other is not null && StringKey == other.StringKey && Args.SequenceEqual(other.Args);

    public override int GetHashCode() => StringKey.GetHashCode(StringComparison.Ordinal);

    public override string ToString() => $"{StringKey}({string.Join(", ", Args)})";
}

/// <summary>The mark beside a provider's name.</summary>
public enum LinkedMark
{
    /// <summary>Not linked, or rpm could not ask.</summary>
    Off,

    /// <summary>Linked and readable.</summary>
    Linked,

    /// <summary>Linked, and something needs the person: sign in again, or a folder could not be read.</summary>
    Warning,
}

/// <summary>What the card shows for one provider.</summary>
/// <param name="Name">The provider's name, which is not translated.</param>
/// <param name="Status">Beside the name: not linked, linked as, coming later, or could not be loaded.</param>
/// <param name="Count">How many tracks rpm holds from the account, with "(scanning)" while a scan runs.</param>
/// <param name="Warning">Something the person needs to do or know, or null.</param>
/// <param name="CanRetry">The account could not be asked about. The card offers to try again, never to
/// link.</param>
/// <param name="CanRefresh">The account is read and has folders, and no scan runs. The card offers to scan
/// its folders now.</param>
/// <param name="Held">Under the count: how many of the account's tracks are already on this computer, so
/// the library shows each of them once, as the local track. Null when there are none.</param>
public sealed record LinkedRowText(
    string Name, Sentence Status, Sentence? Count, Sentence? Warning, LinkedMark Mark,
    bool CanLink, bool CanSignIn, bool CanChooseFolders, bool CanUnlink, bool CanRetry, bool CanRefresh,
    Sentence? Held = null);

/// <summary>
/// The words and buttons of the linked storage card, as data, so they are read and tested without the
/// page.
/// </summary>
public static class LinkedCardText
{
    /// <summary>The rows of the card, in order. Google Drive is listed as coming later.</summary>
    public static readonly IReadOnlyList<string> Providers = ["dropbox", "onedrive", "googledrive"];

    /// <summary>The providers that can be linked now.</summary>
    public static bool CanBeLinked(string provider) => provider is "dropbox" or "onedrive";

    /// <summary>The entry the row for <paramref name="provider"/> shows. After a replace, the account being
    /// removed can be listed beside the new one, and the new one is shown.</summary>
    public static LinkedSourceEntry? EntryFor(IReadOnlyList<LinkedSourceEntry> sources, string provider) =>
        sources.Where(s => s.Provider == provider).OrderBy(s => s.State == "removing").FirstOrDefault();

    /// <summary>
    /// The rows to draw, in order. An account that may link gets every provider. An account that may not
    /// link gets only the providers it has linked, with only Unlink, so it can still take rpm's access
    /// away. When the server could not say (<see cref="LinkAccess.Unknown"/>), only the providers the
    /// account has linked are drawn, with their usual buttons: an account with a link was allowed to make
    /// it, and an account without one must not see the card. An empty list means the card is not shown.
    /// </summary>
    /// <param name="held">For each provider, how many of its tracks are already on this computer
    /// (<c>CloudMirrorService.LinkedHeld</c>), or null.</param>
    public static IReadOnlyList<(string Provider, LinkedRowText Row)> Rows(
        IReadOnlyList<LinkedSourceEntry> sources, LinkAccess access, IReadOnlyDictionary<string, int>? held = null)
    {
        LinkedRowText For(LinkedSourceEntry? entry, string provider) =>
            LinkedCardText.For(entry, provider, held?.GetValueOrDefault(provider) ?? 0);

        if (access == LinkAccess.Allowed)
            return [.. Providers.Select(p => (p, For(EntryFor(sources, p), p)))];

        var withEntry = Providers.Select(p => (Provider: p, Entry: EntryFor(sources, p)));

        if (access == LinkAccess.Unknown)
            return
            [
                .. withEntry
                    .Where(x => x.Entry?.State is "linked" or "needs-signin" or "unavailable")
                    .Select(x => (x.Provider, For(x.Entry, x.Provider))),
            ];

        return
        [
            .. withEntry
                .Where(x => x.Entry?.State is "linked" or "needs-signin")
                .Select(x =>
                {
                    var row = For(x.Entry, x.Provider);
                    return (x.Provider, row with
                    {
                        // The account cannot sign in again, so it is not asked to.
                        Warning = x.Entry!.State == "needs-signin" ? null : row.Warning,
                        // A scan is refused to an account that may no longer link, as a link is.
                        CanLink = false, CanSignIn = false, CanChooseFolders = false, CanRetry = false, CanRefresh = false,
                    });
                }),
        ];
    }

    /// <summary>
    /// The access the card is drawn with, or null when the card is hidden. The server decides who may
    /// link, so the card waits for its answer: it is hidden before the first answer, when nobody is signed
    /// in, and when there are no rows.
    /// <para>An answer that could not decide (<see cref="LinkAccess.Unknown"/>) and a list that could not be
    /// read never show the card to an account that was not shown it. <paramref name="before"/> is the
    /// access the card was last shown with for the same account, or null. An unknown answer is drawn with
    /// it, so a short failure on the server does not change the card. A failed list shows the card, with
    /// Retry, only when it was shown before.</para>
    /// </summary>
    public static LinkAccess? ShownWith(LinkedCardState? state, LinkAccess? before)
    {
        switch (state)
        {
            case LinkedCardState.Failed:
                return before;

            case LinkedCardState.Ready ready:
                var access = ready.Access == LinkAccess.Unknown ? before ?? LinkAccess.Unknown : ready.Access;
                return Rows(ready.Sources, access).Count > 0 ? access : null;

            default:
                return null;
        }
    }

    /// <param name="held">How many of the account's tracks are already on this computer.</param>
    public static LinkedRowText For(LinkedSourceEntry? entry, string provider, int held = 0)
    {
        var name = LinkedProviders.Name(provider);

        if (!CanBeLinked(provider))
            return new(name, Sentence.Of("Linked_ComingLater"), null, null, LinkedMark.Off,
                CanLink: false, CanSignIn: false, CanChooseFolders: false, CanUnlink: false, CanRetry: false, CanRefresh: false);

        switch (entry?.State)
        {
            // rpm could not ask the accounts service. The tracks are still in the library.
            case "unavailable":
                return new(name, Sentence.Of("Linked_LoadFailed"), null, null, LinkedMark.Off,
                    CanLink: false, CanSignIn: false, CanChooseFolders: false, CanUnlink: false, CanRetry: true, CanRefresh: false);

            case "linked":
            case "needs-signin":
                var signIn = entry.State == "needs-signin";
                var count = TrackCount(entry.TrackCount);
                Sentence? warning = signIn
                    ? Sentence.Of("Linked_SignInAgain", name)
                    : entry.LastScanResult is "folder-gone" or "folder-empty" ? Sentence.Of("Linked_FolderUnreadable") : null;
                return new(
                    name, Sentence.Of("Linked_LinkedAs", entry.AccountName ?? ""),
                    entry.Scanning ? Sentence.Of("Linked_Scanning", count) : count,
                    warning, warning is null ? LinkedMark.Linked : LinkedMark.Warning,
                    // The folders are read with the account's sign-in, so they wait until it works again. A scan
                    // reads only the chosen folders. While one runs, the card already reads the list again.
                    CanLink: false, CanSignIn: signIn, CanChooseFolders: !signIn, CanUnlink: true, CanRetry: false,
                    CanRefresh: !signIn && !entry.Scanning && entry.Folders.Count > 0,
                    // The library is read on its own schedule, so it can be ahead of the count for a moment.
                    Held: HeldCount(Math.Min(held, entry.TrackCount)));

            // Not linked, or only an old account whose tracks are being removed.
            default:
                return new(name, Sentence.Of("Linked_NotLinked"), null, null, LinkedMark.Off,
                    CanLink: true, CanSignIn: false, CanChooseFolders: false, CanUnlink: false, CanRetry: false, CanRefresh: false);
        }
    }

    /// <summary>
    /// True when a provider that was scanning in <paramref name="before"/> is not scanning in
    /// <paramref name="after"/>, so its tracks have changed in the catalogue. The library reads the
    /// catalogue on a slow timer, so the page asks for a read at once and the tracks, their covers and the
    /// line about tracks already on this computer appear without waiting for it.
    /// </summary>
    public static bool ScanEnded(LinkedCardState? before, LinkedCardState? after) =>
        before is LinkedCardState.Ready { Sources: var was }
        && after is LinkedCardState.Ready { Sources: var now }
        && was.Any(w => w.Scanning && EntryFor(now, w.Provider) is { Scanning: false, State: not "removing" });

    /// <summary>"12 tracks", or "1 track".</summary>
    public static Sentence TrackCount(int count) =>
        count == 1 ? Sentence.Of("Linked_TrackCountOne") : Sentence.Of("Linked_TrackCount", count);

    /// <summary>"3 doubles omitted", or null for none.</summary>
    public static Sentence? HeldCount(int count) => count switch
    {
        <= 0 => null,
        1 => Sentence.Of("Linked_HeldOne"),
        _ => Sentence.Of("Linked_Held", count),
    };

    /// <summary>What Unlink asks first.</summary>
    public static (Sentence Title, Sentence Body) UnlinkPrompt(LinkedSourceEntry entry)
    {
        var name = LinkedProviders.Name(entry.Provider);
        return (Sentence.Of("Linked_UnlinkTitle", name), Sentence.Of("Linked_UnlinkBody", entry.TrackCount, name));
    }

    /// <summary>The line the card shows after a link that did not finish, or null for nothing to say: a
    /// closed sheet is the person's own choice.</summary>
    public static Sentence? LinkFailure(LinkOutcome outcome, string provider) => outcome switch
    {
        LinkOutcome.Linked or LinkOutcome.Cancelled or LinkOutcome.OtherAccount => null,
        LinkOutcome.TimedOut => Sentence.Of("Linked_LinkTimedOut", LinkedProviders.Name(provider)),
        LinkOutcome.Expired => Sentence.Of("Linked_LinkExpired"),
        LinkOutcome.NoDrive => Sentence.Of("Linked_NoDrive", LinkedProviders.Name(provider)),
        _ => Sentence.Of("Linked_LinkFailed", LinkedProviders.Name(provider)),
    };
}

/// <summary>How much of a folder is selected in the folder picker.</summary>
public enum FolderSelection
{
    /// <summary>Neither the folder nor any folder inside it is selected.</summary>
    None,

    /// <summary>The folder is not selected, and a folder inside it is.</summary>
    Partial,

    /// <summary>The folder is selected, or it is inside a selected folder.</summary>
    Full,
}

/// <summary>
/// The folders selected in the folder picker, and what Save asks before it sends them.
/// <para>A selected folder includes every folder inside it, so the list never holds a folder and one inside
/// it. Selecting a folder takes the selected folders inside it out of the list. The cloud keeps a list of
/// folders and cannot leave one out, so deselecting a folder inside a selected one puts every other folder
/// on that level in the list in its place.</para>
/// </summary>
public sealed class LinkedFolderChoice
{
    private readonly List<LinkedFolder> _ticked;

    /// <param name="chosen">The folders rpm reads now.</param>
    public LinkedFolderChoice(IReadOnlyList<LinkedFolder> chosen) => _ticked = Outermost(chosen);

    /// <summary>The folders to send, in the order they were ticked.</summary>
    public IReadOnlyList<LinkedFolder> Ticked => _ticked;

    /// <summary>The most folders the cloud reads in one account. It refuses a longer list.</summary>
    public const int MaxFolders = 50;

    public bool IsTicked(string id) => _ticked.Any(f => f.Id == id);

    /// <summary>How much of <paramref name="folder"/> is selected.</summary>
    public FolderSelection Of(DriveFolder folder) =>
        IsTicked(folder.Id) || Around(folder) is not null ? FolderSelection.Full
        : _ticked.Any(f => LinkedPickerText.IsInside(f.Path, folder.Path)) ? FolderSelection.Partial
        : FolderSelection.None;

    /// <summary>The selected folder that <paramref name="folder"/> is inside, or null. A folder is not inside
    /// itself.</summary>
    public LinkedFolder? Around(DriveFolder folder) =>
        _ticked.FirstOrDefault(f => f.Id != folder.Id && LinkedPickerText.IsInside(folder.Path, f.Path));

    /// <summary>Selects <paramref name="folder"/>, which then stands for the selected folders inside it.
    /// False, with nothing changed, when it would be a folder past <see cref="MaxFolders"/>.</summary>
    public bool Select(DriveFolder folder)
    {
        if (Of(folder) == FolderSelection.Full)
            return true;
        if (_ticked.Count(f => !LinkedPickerText.IsInside(f.Path, folder.Path)) >= MaxFolders)
            return false;
        _ticked.RemoveAll(f => LinkedPickerText.IsInside(f.Path, folder.Path));
        _ticked.Add(new LinkedFolder(folder.Id, folder.Path));
        return true;
    }

    /// <summary>
    /// Deselects <paramref name="folder"/>. When it is inside a selected folder, the other folders on each
    /// level between the two are selected in place of that outer folder.
    /// <para>False, with nothing changed, when that would be more than <see cref="MaxFolders"/>, when a level
    /// is not read yet, or when a level has audio files beside its folders: those files are in no folder that
    /// could be selected, so they would leave the library without a word.</para>
    /// </summary>
    /// <param name="read">What is directly in a folder, by its id, or null when it is not read.</param>
    public bool Deselect(DriveFolder folder, Func<string, DriveContents?> read)
    {
        if (_ticked.RemoveAll(f => f.Id == folder.Id) > 0 || Around(folder) is not { } outer)
            return true;

        var others = new List<LinkedFolder>();
        var level = outer.Id;
        while (true)
        {
            if (read(level) is not { Files.Count: 0 } contents)
                return false;
            others.AddRange(contents.Folders
                .Where(f => f.Id != folder.Id && !LinkedPickerText.IsInside(folder.Path, f.Path))
                .Select(f => new LinkedFolder(f.Id, f.Path)));
            if (contents.Folders.Any(f => f.Id == folder.Id))
                break;
            if (contents.Folders.FirstOrDefault(f => LinkedPickerText.IsInside(folder.Path, f.Path)) is not { } next)
                return false;
            level = next.Id;
        }
        if (_ticked.Count - 1 + others.Count > MaxFolders)
            return false;

        var at = _ticked.IndexOf(outer);
        _ticked.RemoveAt(at);
        _ticked.InsertRange(at, others);
        return true;
    }

    /// <summary>The folders in <paramref name="before"/> that are no longer selected as a whole. Part of one
    /// can still be selected (<see cref="Within"/>).</summary>
    public IReadOnlyList<LinkedFolder> Removed(IReadOnlyList<LinkedFolder> before) =>
        [.. Outermost(before).Where(f => Of(new DriveFolder(f.Id, f.Path, "")) != FolderSelection.Full)];

    /// <summary>The selected folders inside <paramref name="outer"/>. Their tracks stay when
    /// <paramref name="outer"/> is removed.</summary>
    public IReadOnlyList<LinkedFolder> Within(LinkedFolder outer) =>
        [.. _ticked.Where(f => LinkedPickerText.IsInside(f.Path, outer.Path))];

    /// <summary><paramref name="folders"/> without the ones that are inside another of them.</summary>
    private static List<LinkedFolder> Outermost(IReadOnlyList<LinkedFolder> folders) =>
        [.. folders.Where(f => !folders.Any(other => LinkedPickerText.IsInside(f.Path, other.Path)))];

    /// <summary>What Save asks before it sends, or null to send at once.</summary>
    /// <param name="removed">Each folder no longer ticked, with how many tracks the library holds from
    /// it.</param>
    /// <param name="allTracks">How many tracks the library holds from the account.</param>
    public static Sentence? Question(
        IReadOnlyList<LinkedFolder> ticked, IReadOnlyList<(LinkedFolder Folder, int Tracks)> removed,
        int allTracks, string providerName)
    {
        if (ticked.Count == 0)
            return allTracks > 0 ? Sentence.Of("Linked_RemoveAllBody", allTracks, providerName) : null;

        var taking = removed.Where(r => r.Tracks > 0).ToList();
        return taking.Count == 0
            ? null
            : Sentence.Of(
                "Linked_RemoveFolderBody",
                taking.Sum(r => r.Tracks),
                string.Join(", ", taking.Select(r => r.Folder.Path)));
    }
}

/// <summary>
/// What the folders window shows about its reads. <paramref name="Failed"/>: the one line at the top that
/// says a read failed, with Try again for every read that failed. <paramref name="Tree"/>: the whole
/// drive, left out when its top level could not be read.
/// </summary>
public sealed record LinkedFoldersView(bool Failed, bool Tree)
{
    public static LinkedFoldersView For(int failedReads, bool rootFailed) =>
        new(failedReads > 0, Tree: !rootFailed);
}
