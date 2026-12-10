namespace RPM.Core.Cloud.Linked;

/// <summary>The linked storage services, by the id the cloud API uses for them.</summary>
public static class LinkedProviders
{
    /// <summary>The service's name as people know it, for a message such as "Sign in to Dropbox again". A
    /// name is not translated, so it is kept here and not in the string tables.</summary>
    public static string Name(string? provider) => provider switch
    {
        "dropbox" => "Dropbox",
        "onedrive" => "OneDrive",
        "googledrive" => "Google Drive",
        _ => provider ?? "",
    };
}

/// <summary>How a track in the queue came to be started.</summary>
public enum TrackStart
{
    /// <summary>The listener asked for this track: a row played, Play, Next or Previous pressed.</summary>
    Asked,

    /// <summary>The queue moved on by itself: a track ended, a start failed, or the playing song was
    /// turned down.</summary>
    MovedOn,
}

/// <summary>What the player does when the cloud refuses a link to a linked track
/// (<see cref="CloudStreamRefusedException.Reason"/>).</summary>
public static class LinkedPlayback
{
    /// <summary>Whether a refused track stops the queue, with the band saying why. A track the listener
    /// asked for stops it. A track the queue moved on to is passed over like any track that cannot be
    /// played, as in the web app, so one file deleted from Dropbox does not stop an album.</summary>
    public static bool StopsQueue(string? reason, TrackStart start) => StopsPlay(reason) && start == TrackStart.Asked;

    /// <summary>Whether the refusal is an answer about the file or the account, so trying the same track
    /// again gives the same answer. The player stops and says why, and does not retry.</summary>
    public static bool StopsPlay(string? reason) => MessageKey(reason) is not null;

    /// <summary>The string key of what the player says, with the provider's name as <c>{0}</c>, or null
    /// when the reason is not one the player stops on.</summary>
    public static string? MessageKey(string? reason) => reason switch
    {
        CloudStreamRefusedException.NeedsSignin => "Linked_PlayNeedsSignin",
        CloudStreamRefusedException.Missing or CloudStreamRefusedException.Unlinked => "Linked_PlayMissing",
        _ => null,
    };
}
