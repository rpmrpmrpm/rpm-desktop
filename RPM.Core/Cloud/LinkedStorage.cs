using System.Text.Json.Serialization;

namespace RPM.Core.Cloud.Linked;

// The cloud API, which builds RPM.Core too, has its own types with these names. They live in their own
// namespace so a server file that uses RPM.Core.Cloud does not see two of each.

/// <summary>Whether the person may link storage and use the linked storage settings, as the server
/// decides.</summary>
public enum LinkAccess
{
    /// <summary>The server could not ask, or did not say.</summary>
    Unknown,
    Allowed,

    /// <summary>The person may not link. Accounts already linked stay, and can be unlinked.</summary>
    Refused,
}

/// <summary>The person's linked storage accounts, as <c>GET cloud/linked</c> answers.</summary>
/// <param name="Access"><c>allowed</c>, <c>refused</c> or <c>unknown</c>. Read it through
/// <see cref="Permission"/>.</param>
public sealed record LinkedSources(
    [property: JsonPropertyName("sources")] IReadOnlyList<LinkedSourceEntry> Sources,
    [property: JsonPropertyName("access")] string? Access = null)
{
    /// <summary><see cref="Access"/> as a value. A word this app does not know, or no word, is
    /// <see cref="LinkAccess.Unknown"/>.</summary>
    [JsonIgnore]
    public LinkAccess Permission => Access switch
    {
        "allowed" => LinkAccess.Allowed,
        "refused" => LinkAccess.Refused,
        _ => LinkAccess.Unknown,
    };
}

/// <summary>
/// One linked storage account (Dropbox or OneDrive) and what rpm holds from it.
/// </summary>
/// <param name="Provider"><c>dropbox</c> or <c>onedrive</c>.</param>
/// <param name="State"><c>linked</c>, <c>needs-signin</c>, <c>removing</c> or <c>unavailable</c> (rpm's
/// accounts service could not be asked).</param>
/// <param name="AccountName">The account's name at the provider, for "Linked as".</param>
/// <param name="Folders">The folders rpm reads.</param>
/// <param name="Scanning">A scan is running now.</param>
/// <param name="LastScanResult">How the last scan ended, as a reason code such as <c>folder-gone</c>,
/// or null before the first scan.</param>
/// <param name="Excluded">Folders inside <paramref name="Folders"/> that rpm leaves out. The folder closest to
/// a file decides, so a folder chosen inside an excluded one is read. Null when the server does not know
/// excluded folders.</param>
public sealed record LinkedSourceEntry(
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("state")] string State,
    [property: JsonPropertyName("accountName")] string? AccountName,
    [property: JsonPropertyName("canWrite")] bool CanWrite,
    [property: JsonPropertyName("folders")] IReadOnlyList<LinkedFolder> Folders,
    [property: JsonPropertyName("trackCount")] int TrackCount,
    [property: JsonPropertyName("missingCount")] int MissingCount,
    [property: JsonPropertyName("scanning")] bool Scanning,
    [property: JsonPropertyName("lastScanAt")] long LastScanAt,
    [property: JsonPropertyName("lastScanResult")] string? LastScanResult,
    [property: JsonPropertyName("excluded")] IReadOnlyList<LinkedFolder>? Excluded = null);

/// <summary>A folder rpm reads in linked storage. <paramref name="Path"/> starts with <c>/</c>.</summary>
public sealed record LinkedFolder(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("path")] string Path);

/// <summary>A folder in linked storage, for the folder picker.</summary>
public sealed record DriveFolder(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("name")] string Name);

/// <summary>An audio file in a folder in linked storage, for the folder picker. <paramref name="Number"/>
/// and <paramref name="Title"/> are read from the file name, not from the tags; <paramref name="Format"/>
/// is the extension in capitals.</summary>
public sealed record DriveAudioFile(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("size")] long Size,
    [property: JsonPropertyName("format")] string Format,
    [property: JsonPropertyName("number")] int? Number,
    [property: JsonPropertyName("title")] string Title);

/// <summary>What is directly in a folder in linked storage: its folders, its audio files, and its cover
/// as a <c>data:image/</c> address, or null when the folder has no picture.</summary>
public sealed record DriveContents(
    IReadOnlyList<DriveFolder> Folders,
    IReadOnlyList<DriveAudioFile> Files,
    string? Cover);

/// <summary>The audio files under a folder and their size in bytes. <paramref name="Complete"/> is false
/// when the server stopped counting before the end, so there are at least that many.</summary>
public sealed record FolderTally(int Tracks, long Bytes, bool Complete);

/// <summary>
/// Tag changes to a linked track, for <c>PUT cloud/linked/edits/{rpmId}</c>. These are the only fields
/// rpm can change on a linked track. Null means "not changed", and is not sent.
/// </summary>
public sealed record LinkedTrackEdits(
    [property: JsonPropertyName("title"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title = null,
    [property: JsonPropertyName("artist"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Artist = null,
    [property: JsonPropertyName("album"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Album = null,
    [property: JsonPropertyName("albumArtist"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AlbumArtist = null,
    [property: JsonPropertyName("genre"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Genre = null,
    [property: JsonPropertyName("year"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? Year = null,
    [property: JsonPropertyName("trackNumber"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TrackNumber = null,
    [property: JsonPropertyName("trackCount"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? TrackCount = null,
    [property: JsonPropertyName("discNumber"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DiscNumber = null,
    [property: JsonPropertyName("discCount"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? DiscCount = null)
{
    /// <summary>Nothing is changed, so there is nothing to send.</summary>
    [JsonIgnore]
    public bool IsEmpty =>
        Title is null && Artist is null && Album is null && AlbumArtist is null && Genre is null
        && Year is null && TrackNumber is null && TrackCount is null && DiscNumber is null && DiscCount is null;
}
