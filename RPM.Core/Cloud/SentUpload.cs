using System.Text.Json.Serialization;

namespace RPM.Core.Cloud;

/// <summary>
/// A track whose bytes are in the store, and which is not in the account yet. Only
/// <see cref="RpmCloudClient.SendUploadAsync"/> makes one, so a track cannot be confirmed before it was sent.
/// </summary>
public sealed class SentUpload
{
    internal SentUpload(bool deduplicated, RpmCloudClient.UploadCompleteRequest request) =>
        (Deduplicated, Request) = (deduplicated, request);

    /// <summary>The track's id in the store.</summary>
    public string RpmId => Request.RpmId;

    /// <summary>Whether the store had this audio already, so no audio was sent.</summary>
    public bool Deduplicated { get; }

    internal RpmCloudClient.UploadCompleteRequest Request { get; }
}

/// <summary>The answer for one upload of a confirmation.</summary>
/// <param name="Status">An HTTP status for this track alone. 200 means that it is in the account.</param>
/// <param name="Message">What the server said about a refusal. It is not translated and not meant for
/// showing to users.</param>
public sealed record ConfirmedUpload(
    [property: JsonPropertyName("rpmId")] string RpmId,
    [property: JsonPropertyName("status")] int Status,
    [property: JsonPropertyName("message")] string? Message = null);

/// <param name="Items">One answer for each upload, in the order they were sent.</param>
/// <param name="Quota">The account's usage after all of them.</param>
public sealed record ConfirmedUploads(
    [property: JsonPropertyName("items")] IReadOnlyList<ConfirmedUpload> Items,
    [property: JsonPropertyName("quota")] CloudQuota Quota);
