using System.Xml.Linq;
using RPM.Desktop.Presentation.Main.Library.Models;

namespace RPM.Desktop.Tests;

/// <summary>
/// The summary under a record's cover, such as "13 songs, 48 minutes". One song and one minute each take
/// their singular form.
/// </summary>
public class AlbumSummaryTests
{
    [Theory]
    [InlineData(1, 1, "Library_SongAndMinuteOne")]
    [InlineData(1, 0, "Library_SongsAndTimeOne")]
    [InlineData(1, 4, "Library_SongsAndTimeOne")]
    [InlineData(3, 1, "Library_SongsAndMinuteOne")]
    [InlineData(2, 0, "Library_SongsAndTime")]
    [InlineData(13, 48, "Library_SongsAndTime")]
    public void Each_count_takes_its_own_form(int songs, long minutes, string key)
        => Assert.Equal(key, AlbumListEntry.SummaryKey(songs, minutes));

    [Fact]
    public void Every_form_is_in_the_string_table()
    {
        var table = XDocument.Load(Path.Combine(RepoRoot(), "RPM.Desktop", "Strings", "en", "Resources.resw"));
        var names = table.Root!.Elements("data").Select(d => (string?)d.Attribute("name")).ToHashSet();

        foreach (var (songs, minutes) in new[] { (1, 1L), (1, 0L), (3, 1L), (2, 0L) })
            Assert.Contains(AlbumListEntry.SummaryKey(songs, minutes), names);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "RPM.Desktop")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new DirectoryNotFoundException("repo root not found from the test binary");
    }
}
