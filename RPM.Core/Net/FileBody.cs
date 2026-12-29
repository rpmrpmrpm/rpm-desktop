using System.Buffers;
using System.Net;

namespace RPM.Core.Net;

/// <summary>
/// A file on this computer as the body of a request. It is read from the disk while it is sent, so a file
/// of any size takes one small buffer, and it can be sent again: every attempt reads the file from its
/// start.
///
/// <para>The file must stay as it is until the request has ended.</para>
/// </summary>
/// <param name="path">The file.</param>
/// <param name="sent">Told the size of every part that was handed to the connection. A second attempt tells
/// it again for the same parts, because they are sent again.</param>
public sealed class FileBody(string path, Action<long> sent) : HttpContent
{
    private const int PartBytes = 128 * 1024;

    /// <summary>The same file for another attempt, without the headers.</summary>
    internal FileBody Again() => new(path, sent);

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        SerializeToStreamAsync(stream, context, CancellationToken.None);

    protected override async Task SerializeToStreamAsync(
        Stream stream, TransportContext? context, CancellationToken ct)
    {
        await using var file = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 0,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var part = ArrayPool<byte>.Shared.Rent(PartBytes);
        try
        {
            int read;
            while ((read = await file.ReadAsync(part.AsMemory(0, PartBytes), ct).ConfigureAwait(false)) > 0)
            {
                await stream.WriteAsync(part.AsMemory(0, read), ct).ConfigureAwait(false);
                sent(read);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(part);
        }
    }

    /// <summary>Always known, so the request states its length. Without one, .NET sends the body in chunks,
    /// which the storage service refuses.</summary>
    protected override bool TryComputeLength(out long length)
    {
        length = new FileInfo(path).Length;
        return true;
    }
}
