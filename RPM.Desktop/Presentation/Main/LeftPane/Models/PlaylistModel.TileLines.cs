using RPM.Core.Library;

namespace RPM.Desktop.Presentation.Main.LeftPane.Models;

/// <summary>The line under each name on the grid (<see cref="PlaylistTreeItem.TileLine"/>).</summary>
public sealed partial class PlaylistModel
{
    /// <summary>The name of the person whose collection is shown, or null (see
    /// <see cref="ListLineText.Owner"/>). UI thread.</summary>
    internal string? ShelfOwner() => ListLineText.Owner(IsBorrowed);

    /// <summary>
    /// The line under one tile's name (see <see cref="ListLine"/>, which decides what it says).
    ///
    /// <para>A generated list says how much it holds from the sizes this model already read for the tree. A
    /// borrowed copy of the owner's generated list (a playlist drawn as one, <see cref="PlaylistTreeItem.Face"/>)
    /// is a mood or a decade: the lists about listening are not lent to anybody. If one ever were, it has no
    /// size here, so it is named as a list somebody made.</para>
    /// </summary>
    /// <param name="owner">From <see cref="ShelfOwner"/>, asked once for the whole grid.</param>
    internal string TileLineFor(PlaylistTreeItem item, string? owner)
    {
        if (RightPane.PlaylistIcons.OpensAsFolder(item.Kind))
            return ListLineText.For(ListLine.Folder) ?? "";

        switch (item.Kind)
        {
            case PlaylistRowKind.Smart:
            {
                var id = item.SmartId;
                var line = ListLine.Of(id, owner);
                if (ListLineText.For(line) is { } words)
                    return words;
                var (tracks, seconds, _) = Totals(id);
                return ListLineText.Holding(tracks, seconds);
            }

            case PlaylistRowKind.Playlist:
            {
                var line = ListLine.Of(item.Face, owner);
                return ListLineText.For(line) ?? ListLineText.For(ListLine.Of(null, owner)) ?? "";
            }

            default:
                return "";
        }
    }
}
