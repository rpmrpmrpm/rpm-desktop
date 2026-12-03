namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// The picture one place on screen shows, and which ask for it is the newest. A place that shows a picture
/// from a partial answer asks again when the whole answer is kept, while its first ask may still be running.
/// The asks can answer in any order, so each ask takes a number and only the newest one may paint.
///
/// <para>Use: <c>var asked = shown.Ask();</c> before the load, <see cref="Differs"/> after it,
/// <see cref="IsLatest"/> again after every later await, and <see cref="Shows"/> when the picture is put on
/// screen. Called on the UI thread only.</para>
/// </summary>
internal sealed class ShownPicture
{
    private int _latest;

    /// <summary>The bytes of the picture on screen, or null before the first one.</summary>
    public byte[]? Bytes { get; private set; }

    /// <summary>Starts an ask and gives its number.</summary>
    public int Ask() => ++_latest;

    /// <summary>Whether ask <paramref name="asked"/> is still the newest one.</summary>
    public bool IsLatest(int asked) => asked == _latest;

    /// <summary>Whether ask <paramref name="asked"/> should paint <paramref name="bytes"/>: it is the newest
    /// ask, and the picture is not the one on screen.</summary>
    public bool Differs(int asked, byte[] bytes) => IsLatest(asked) && !Same(Bytes, bytes);

    /// <summary>Records that <paramref name="bytes"/> are on screen now.</summary>
    public void Shows(byte[] bytes) => Bytes = bytes;

    /// <summary>Pictures are held once per address, so the same photograph is usually the same array; a
    /// copy is compared byte by byte.</summary>
    public static bool Same(byte[]? one, byte[]? other) =>
        ReferenceEquals(one, other) || (one is not null && other is not null && one.AsSpan().SequenceEqual(other));
}
