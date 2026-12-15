namespace RPM.Core.Models;

/// <summary>What filing does with a file: moves or copies it into the library folder, or leaves it where
/// it is.</summary>
public enum OrganizeMode
{
    Move,
    Copy,

    /// <summary>The file stays where it is. Its tags and its rpm id are written into it there. The library
    /// row records where it is (<c>LibraryTrack.OutsidePath</c>).</summary>
    Leave,

    /// <summary>The file stays where it is and nothing is written into it. Edits are kept in the library
    /// row.</summary>
    LeaveUntagged,
}

public static class OrganizeModes
{
    /// <summary>Whether the mode leaves the file where it is (<see cref="OrganizeMode.Leave"/> or
    /// <see cref="OrganizeMode.LeaveUntagged"/>).</summary>
    public static bool LeavesFile(this OrganizeMode mode) =>
        mode is OrganizeMode.Leave or OrganizeMode.LeaveUntagged;
}

/// <summary>Outcome of applying one suggestion.</summary>
public sealed record ApplyResult
{
    public required string SourcePath { get; init; }

    /// <summary>The file's place by the naming template in the library folder. Its folder is the album's
    /// folder, where the album's pictures are written. For a file left where it is, no file is here: see
    /// <see cref="FilePath"/>.</summary>
    public required string DestinationPath { get; init; }

    /// <summary>Where the audio file is after the apply: <see cref="DestinationPath"/> after a move or a
    /// copy, <see cref="SourcePath"/> for a file left where it is or one that was not filed. Code that reads
    /// the landed file reads it here.</summary>
    public required string FilePath { get; init; }

    public bool Success { get; init; }
    public string? Error { get; init; }

    /// <summary>The copy or move failed because the disk is full. A batch stops at the first one.</summary>
    public bool DiskFull { get; init; }
}
