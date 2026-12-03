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

    /// <summary>The bytes of the picture on screen. Null before the first one, and for a place that shows a
    /// colour and no picture.</summary>
    public byte[]? Bytes { get; private set; }

    /// <summary>Starts an ask and gives its number.</summary>
    public int Ask() => ++_latest;

    /// <summary>Whether ask <paramref name="asked"/> is still the newest one.</summary>
    public bool IsLatest(int asked) => asked == _latest;

    /// <summary>Whether ask <paramref name="asked"/> should paint <paramref name="bytes"/>: it is the newest
    /// ask, and the picture is not the one on screen.</summary>
    public bool Differs(int asked, byte[] bytes) => IsLatest(asked) && !Same(Bytes, bytes);

    /// <summary>Records that <paramref name="bytes"/> are on screen now. Null: a colour and no picture.</summary>
    public void Shows(byte[]? bytes) => Bytes = bytes;

    /// <summary>
    /// What a place does with a picture that its newest ask has just read. A place that shows nothing puts
    /// the picture at once. A place that shows a different picture fades from it to the new one, because the
    /// reader is looking at it. A place that shows the same picture changes nothing.
    /// </summary>
    /// <param name="showing">Whether the place shows anything now, a picture or a colour.</param>
    /// <param name="shown">The bytes of the picture it shows. Null for a colour.</param>
    /// <param name="arriving">The bytes just read. Null for a colour.</param>
    public static PictureArrival Arriving(bool showing, byte[]? shown, byte[]? arriving) =>
        !showing ? PictureArrival.Put
        : Same(shown, arriving) ? PictureArrival.Skip
        : PictureArrival.Cross;

    /// <summary>Pictures are held once per address, so the same photograph is usually the same array; a
    /// copy is compared byte by byte.</summary>
    public static bool Same(byte[]? one, byte[]? other) =>
        ReferenceEquals(one, other) || (one is not null && other is not null && one.AsSpan().SequenceEqual(other));
}

/// <summary>What a place on screen does with a picture that has just been read for it. See
/// <see cref="ShownPicture.Arriving"/>.</summary>
internal enum PictureArrival
{
    /// <summary>The same picture is on screen already.</summary>
    Skip,

    /// <summary>Nothing is on screen: the picture is put there at once.</summary>
    Put,

    /// <summary>A different picture is on screen: it fades out over the new one.</summary>
    Cross,
}
