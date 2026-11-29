namespace RPM.Core.Cloud;

/// <summary>
/// The rules for a profile description (the "bio" under a person's badges on their page), as the server holds
/// them: at most <see cref="Most"/> characters on at most <see cref="MostLines"/> lines. The server trims the
/// text, drops runs of blank lines and keeps no control character but the line break (<see cref="Clean"/>
/// does the same here). Empty removes the description.
///
/// <para>A text box gives its line breaks as "\r" (WinUI) or "\r\n"; the server reads every one of them as
/// one break, "\n". So a "\r\n" pair counts as one character and one break in <see cref="Fit"/> and
/// <see cref="Count"/>.</para>
/// </summary>
public static class RpmBio
{
    /// <summary>The longest description, in characters.</summary>
    public const int Most = 160;

    /// <summary>The most lines a description has.</summary>
    public const int MostLines = 4;

    /// <summary>What the field keeps of the typed text: the first <see cref="MostLines"/> lines and the first
    /// <see cref="Most"/> characters. What is typed beyond either is cut. The line breaks are kept as they
    /// were typed, so the field's caret stays where it was.</summary>
    public static string Fit(string? typed)
    {
        var text = typed ?? "";
        var breaks = 0;
        var count = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var isBreak = text[i] is '\r' or '\n';
            if (isBreak && ++breaks == MostLines)
                return text[..i];
            if (++count > Most)
                return text[..i];
            // A "\r\n" pair is one break.
            if (text[i] == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                i++;
        }
        return text;
    }

    /// <summary>How many characters the server counts in <paramref name="typed"/>: a "\r\n" pair is one.</summary>
    public static int Count(string? typed) => (typed ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Length;

    /// <summary>The description as the server keeps it: one "\n" for each break, no control characters, no
    /// spaces at the end of a line, no blank line at the start or the end and never two in a row, trimmed. It
    /// is what the page compares with the stored description to know whether it changed.</summary>
    public static string Clean(string? typed)
    {
        var lines = (typed ?? "").Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n')
            .Select(line => new string(line.Where(c => !char.IsControl(c)).ToArray()).TrimEnd());
        var kept = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length == 0 && (kept.Count == 0 || kept[^1].Length == 0))
                continue;
            kept.Add(line);
        }
        while (kept.Count > 0 && kept[^1].Length == 0)
            kept.RemoveAt(kept.Count - 1);
        return string.Join("\n", kept).Trim();
    }

    /// <summary>Whether <paramref name="typed"/> is a different description from <paramref name="stored"/>
    /// once both are cleaned: a space or a blank line added at the end is no change.</summary>
    public static bool Differs(string? typed, string? stored) =>
        !string.Equals(Clean(typed), Clean(stored), StringComparison.Ordinal);
}

/// <summary>
/// The server refused a profile description (400): too long, or with a word rpm does not allow
/// (<see cref="Reason"/> "offensive"). The field never sends one too long, so the page says the words are
/// not allowed (<see cref="MessageKey"/>), as it does for a name.
/// </summary>
public sealed class RpmBioRefusedException(string? reason)
    : Exception($"The server refused the description{(reason is null ? "" : " (" + reason + ")")}.")
{
    /// <summary>The server's word, when it sent one: "offensive".</summary>
    public string? Reason { get; } = reason;

    /// <summary>The sentence to show, as a key of the head's string table.</summary>
    public string MessageKey => RpmNameRefusedException.NotAllowedKey;
}
