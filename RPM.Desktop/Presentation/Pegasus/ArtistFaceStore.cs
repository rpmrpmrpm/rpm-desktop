namespace RPM.Desktop.Presentation.Pegasus;

/// <summary>
/// The photographs the Pegasus screens have fetched, by act name: the cut-down bytes, or null for an act the
/// catalogues have no photograph of. Kept across builds, so a visit after an import does not fetch every face
/// again. UI thread only.
///
/// <para><b>A face is kept only by the ask that is still current.</b> A photograph chosen from a partial
/// artwork answer is chosen again when the whole answer is kept (ArtistPortraits.Rechosen). That can be
/// handled before a load that started earlier has finished: the load then holds the partial picture. Each
/// load takes an <see cref="Ask"/> before its first await, and <see cref="Keep"/> refuses an ask made before
/// the act was chosen again. So the partial picture is never kept, in whichever order the two arrive.</para>
/// </summary>
/// <param name="most">The most faces kept. At the limit the whole store is cleared; the set is small.</param>
internal sealed class ArtistFaceStore(int most)
{
    private readonly Dictionary<string, byte[]?> _faces = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> _rounds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>One load of one act's face, and how many times the act had been chosen again when it
    /// started.</summary>
    public readonly record struct Ask(string Name, int Round);

    /// <summary>Starts a load of <paramref name="name"/>'s face. Call it before the first await.</summary>
    public Ask Start(string name) => new(name, Round(name));

    /// <summary>Whether the act has not been chosen again since <paramref name="ask"/> started. A load that is
    /// not current asks again rather than showing what it read.</summary>
    public bool Current(Ask ask) => ask.Round == Round(ask.Name);

    /// <summary>The face kept for the act, if one is.</summary>
    public bool TryGet(string name, out byte[]? bytes) => _faces.TryGetValue(name, out bytes);

    /// <summary>Keeps the face <paramref name="ask"/> read, unless the act was chosen again since it
    /// started.</summary>
    public void Keep(Ask ask, byte[]? bytes)
    {
        if (!Current(ask))
            return;
        if (_faces.Count >= most)
            _faces.Clear();
        _faces[ask.Name] = bytes;
    }

    /// <summary>The act was chosen again from the whole answer: its kept face is dropped, and every load that
    /// started before now is no longer current.</summary>
    public void Rechosen(string name)
    {
        _faces.Remove(name);
        _rounds[name] = Round(name) + 1;
    }

    private int Round(string name) => _rounds.TryGetValue(name, out var round) ? round : 0;
}
