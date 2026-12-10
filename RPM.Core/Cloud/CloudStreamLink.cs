using System.Net;

namespace RPM.Core.Cloud;

/// <summary>Where to stream a cloud track from, the rate served (0 for the original), and how many
/// seconds the address may be used. 0 means the API did not say.</summary>
public sealed record CloudStreamLink(string Url, int Kilobits, int ExpiresInSeconds);

/// <summary>
/// The stream route said why it gives no address for a track: the linked file is gone from the
/// provider (<see cref="Missing"/>), its account is no longer linked (<see cref="Unlinked"/>), or the
/// provider refused rpm's sign-in (<see cref="NeedsSignin"/>). A
/// <see cref="HttpRequestException"/>, so a caller that catches those by status still does.
/// </summary>
public sealed class CloudStreamRefusedException(string reason, HttpStatusCode status)
    : HttpRequestException($"The stream was refused: {reason}.", null, status)
{
    public const string Missing = "missing";
    public const string Unlinked = "unlinked";
    public const string NeedsSignin = "needs-signin";

    public string Reason { get; } = reason;
}
