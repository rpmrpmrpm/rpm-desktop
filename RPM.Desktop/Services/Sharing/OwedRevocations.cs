using System.Text.Json;
using System.Text.Json.Serialization;
using RPM.Core.Sharing;

namespace RPM.Desktop.Services.Sharing;

/// <summary>
/// The cloud shares this install still has to take back, written down. A share is taken back when a friend's
/// computer leaves the book (<see cref="PeerTrust.RevocationFor"/>). The request can fail, and the app can quit
/// before it is sent, so it is kept here until <see cref="PeerTrust.NextStep"/> says it is sent or no longer
/// wanted. The file is <c>share-revocations.json</c> in the data folder.
///
/// <para>Read and written as <see cref="PeerBook"/> is: a file that is there and cannot be read is never treated
/// as an empty list, so nothing is written over it until it has been read.</para>
/// </summary>
public sealed partial class OwedRevocations
{
    private readonly object _gate = new();
    private IReadOnlyList<OwedRevocation> _owed = [];

    /// <summary>Whether the file has been read. See <see cref="PeerBook"/>.</summary>
    private bool _loaded;

    private static string Path => System.IO.Path.Combine(LocalData.Dir, "share-revocations.json");

    /// <summary>Every revocation that is owed, oldest first.</summary>
    public IReadOnlyList<OwedRevocation> All
    {
        get
        {
            lock (_gate)
            {
                if (!_loaded)
                {
                    var read = RPM.Core.Files.StoreFile.Load<IReadOnlyList<OwedRevocation>>(Path, text =>
                        JsonSerializer.Deserialize(text, OwedJson.Default.ListOwedRevocation));
                    _owed = read.Value ?? [];
                    _loaded = read.MayWrite;
                }
                return _owed;
            }
        }
    }

    /// <summary>Adds one. The same two accounts are written once.</summary>
    public void Add(OwedRevocation owed)
    {
        ArgumentNullException.ThrowIfNull(owed);
        lock (_gate)
        {
            if (All.Any(o => Same(o, owed)))
                return;
            _owed = [.. All, owed];
            Write();
        }
    }

    /// <summary>Takes one off the list: it was sent, or a pairing in the book still wants the share.</summary>
    public void Remove(OwedRevocation owed)
    {
        ArgumentNullException.ThrowIfNull(owed);
        lock (_gate)
        {
            var next = All.Where(o => !Same(o, owed)).ToList();
            if (next.Count == _owed.Count)
                return;
            _owed = next;
            Write();
        }
    }

    private static bool Same(OwedRevocation a, OwedRevocation b) =>
        string.Equals(a.Mine, b.Mine, StringComparison.OrdinalIgnoreCase)
        && string.Equals(a.Theirs, b.Theirs, StringComparison.OrdinalIgnoreCase);

    /// <summary>Called under the lock.</summary>
    private void Write()
    {
        if (!_loaded)
            return;
        try
        {
            Directory.CreateDirectory(LocalData.Dir);
            File.WriteAllText(Path, JsonSerializer.Serialize(_owed, OwedJson.Default.IReadOnlyListOwedRevocation));
        }
        catch
        {
            // The list is still held in memory, and the next change writes it again. A revocation that is lost
            // at a quit is the one case this file is for, and a data folder that cannot be written loses it.
        }
    }

    /// <summary>The format of the file. A published build is Native AOT, which serialises from this and never by
    /// reflection.</summary>
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(List<OwedRevocation>))]
    [JsonSerializable(typeof(IReadOnlyList<OwedRevocation>))]
    private sealed partial class OwedJson : JsonSerializerContext;
}
