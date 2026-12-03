using RPM.Core.Library;

using RPM.Desktop.Strings;

namespace RPM.Desktop.Presentation.Common;

/// <summary>
/// The article that goes with a decade list: what the decade was known for in music, or what one genre did in
/// it.
///
/// <para><b>The first paragraph is a lead that stands alone.</b> It is one or two sentences, written to be
/// shown by itself under the list's name, on the playlist page and under the list's card on the home screen.
/// The whole article opens from "Read more" on the playlist page.</para>
///
/// <para>The text is in <c>strings.json</c>, under <see cref="DecadeCanon.ArticleKey"/>, in every language the
/// app speaks. Every decade list the library offers has one: <c>gen_decade_canon.py</c> refuses a list
/// without it.</para>
/// </summary>
public static class DecadeArticleText
{
    /// <summary>The whole article, or null for a list that is not a decade's own list.</summary>
    public static string? Of(SmartPlaylistId id)
    {
        if (id.Kind != SmartPlaylistKind.Decade || !id.IsWithinDecade)
            return null;

        var key = DecadeCanon.ArticleKey(id.Decade, id.Genre);
        var text = Loc.Get(key);

        // A key with no text comes back as the key. That would be a build whose strings are older than its
        // lists, and a key on screen says nothing to a listener.
        return string.IsNullOrWhiteSpace(text) || text == key ? null : text.Trim();
    }

    /// <summary>The article's first paragraph, or null where there is no article.</summary>
    public static string? Lead(SmartPlaylistId id) => Of(id) is { } article ? LeadOf(article) : null;

    /// <summary>The first paragraph of an article. Paragraphs are separated by a blank line.</summary>
    public static string LeadOf(string article)
    {
        ArgumentNullException.ThrowIfNull(article);
        var normal = article.Replace("\r\n", "\n", StringComparison.Ordinal);
        var end = normal.IndexOf("\n\n", StringComparison.Ordinal);
        return (end < 0 ? normal : normal[..end]).Trim();
    }

    /// <summary>Whether the article says more than its lead.</summary>
    public static bool HasMore(string article) => LeadOf(article).Length < article.Trim().Length;
}
