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

/// <summary>What the player does when the cloud refuses a link to a linked track
/// (<see cref="CloudStreamRefusedException.Reason"/>).</summary>
public static class LinkedPlayback
{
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
