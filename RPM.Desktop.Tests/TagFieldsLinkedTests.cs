using RPM.Core.Cloud;
using RPM.Core.Library;
using RPM.Core.Models;
using RPM.Desktop.Presentation.Dialogs;

namespace RPM.Desktop.Tests;

/// <summary>
/// Which fields the editors let a person change on a linked track. An edit to a linked track reaches the
/// store only through <c>PUT cloud/linked/edits/{rpmId}</c>, so a field that route does not carry is
/// shown and cannot be changed: a change to it would be shown once and then lost.
/// </summary>
public class TagFieldsLinkedTests
{
    private static readonly TagFieldKind[] RouteFields =
    [
        TagFieldKind.Title, TagFieldKind.Artist, TagFieldKind.Album, TagFieldKind.AlbumArtist,
        TagFieldKind.Genre, TagFieldKind.Year, TagFieldKind.TrackNo, TagFieldKind.Disc, TagFieldKind.DiscCount,
    ];

    private static LibraryTrack Linked() => new()
    {
        RelativePath = "Band/Record/01 One.flac", Folder = "Band/Record", FileName = "01 One.flac",
        Extension = ".flac", CloudState = CloudState.CloudOnly, CloudProvider = "dropbox",
        Title = "One", Artist = "Band", Album = "Record", AlbumArtist = "Band", Genre = "Rock",
        Year = 1990, TrackNumber = 1, DiscNumber = 1, DiscCount = 1,
    };

    [Fact]
    public void Only_the_edit_route_fields_are_editable_for_linked_tracks()
    {
        Assert.Equal(RouteFields.Order(), TagFields.EditableForLinked.Order());

        foreach (var field in TagFields.All)
        {
            Assert.True(TagFields.Editable(field.Kind, anyLinked: false));
            Assert.Equal(RouteFields.Contains(field.Kind), TagFields.Editable(field.Kind, anyLinked: true));
        }
    }

    /// <summary>The write takes exactly the fields the editors leave open, so a field that is not sent
    /// is never changed on the row either, whatever an editor hands over.</summary>
    [Fact]
    public void A_linked_row_takes_only_the_edit_route_fields()
    {
        var row = Linked();
        var info = row.ToTrackInfo("/library");

        foreach (var field in TagFields.All)
        {
            var value = field.Numeric || field.Kind is TagFieldKind.Year ? "7" : "Changed";
            var edited = MassEdit.EditedLinked(row, field.Apply(info, value));

            Assert.Equal(RouteFields.Contains(field.Kind), edited != row);
        }
    }
}
