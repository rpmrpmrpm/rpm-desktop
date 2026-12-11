using System.Globalization;
using RPM.Core.Cloud.Linked;
using RPM.Desktop.Presentation.Settings;

namespace RPM.Desktop.Tests;

/// <summary>
/// What the folder picker says about the folders it shows: the total of the ticked folders, the count on
/// a ticked row, the line under the chosen folder, and which folder the right pane shows. The web app has
/// the same rules (src/linked/picker.ts).
/// </summary>
public class LinkedPickerTextTests
{
    private static readonly LinkedFolder Music = new("m", "/Music");
    private static readonly LinkedFolder OutKast = new("o", "/Music/OutKast");
    private static readonly LinkedFolder Tracks = new("t", "/Documents/User Tracks");

    private static TallyState Counted(int tracks, long bytes, bool complete = true) =>
        new TallyState.Counted(new FolderTally(tracks, bytes, complete));

    private static string Number(double value, string format) => value.ToString(format, CultureInfo.CurrentCulture);

    [Fact]
    public void Nothing_ticked_says_rpm_reads_every_folder()
    {
        Assert.Equal(new PickerTotal.All(), LinkedPickerText.Total([], new Dictionary<string, TallyState>()));
        Assert.Equal([Sentence.Of("Linked_ReadsAll")], LinkedPickerText.TotalText(new PickerTotal.All()));
    }

    [Fact]
    public void A_folder_inside_a_ticked_folder_adds_only_to_the_folder_count()
    {
        var tallies = new Dictionary<string, TallyState>
        {
            ["m"] = Counted(62, 1_500_000_000), ["o"] = Counted(13, 500_000_000), ["t"] = Counted(11, 400_000_000),
        };

        Assert.Equal(new PickerTotal.Sum(73, AtLeast: false, Folders: 3, Bytes: 1_900_000_000),
            LinkedPickerText.Total([Music, OutKast, Tracks], tallies));
    }

    [Fact]
    public void The_total_is_counting_until_every_outer_folder_is_counted_and_unknown_when_one_failed()
    {
        Assert.Equal(new PickerTotal.Counting(2), LinkedPickerText.Total(
            [Music, OutKast], new Dictionary<string, TallyState> { ["o"] = Counted(13, 5), ["m"] = new TallyState.Counting() }));
        Assert.Equal(new PickerTotal.Counting(1), LinkedPickerText.Total([Music], new Dictionary<string, TallyState>()));
        Assert.Equal(new PickerTotal.Failed(), LinkedPickerText.Total(
            [Music, Tracks], new Dictionary<string, TallyState> { ["m"] = Counted(62, 5), ["t"] = new TallyState.Failed() }));
        Assert.Equal(new PickerTotal.Sum(2011, AtLeast: true, Folders: 2, Bytes: 10), LinkedPickerText.Total(
            [Music, Tracks], new Dictionary<string, TallyState> { ["m"] = Counted(2000, 5, complete: false), ["t"] = Counted(11, 5) }));
    }

    [Fact]
    public void The_total_in_words()
    {
        Assert.Equal(
            [Sentence.Of("Linked_TrackCount", 84), Sentence.Of("Linked_FolderCountOne"), Sentence.Of("Unit_GB", Number(1.4, "0.##"))],
            LinkedPickerText.TotalText(new PickerTotal.Sum(84, false, 1, (long)(1.4 * 1024 * 1024 * 1024))));
        Assert.Equal(
            [Sentence.Of("Linked_TrackCountOne"), Sentence.Of("Linked_FolderCount", 2)],
            LinkedPickerText.TotalText(new PickerTotal.Sum(1, false, 2, 0)));
        Assert.Equal(Sentence.Of("Linked_TrackCountAtLeast", 2011), LinkedPickerText.TotalText(new PickerTotal.Sum(2011, true, 2, 10))[0]);
        Assert.Equal([Sentence.Of("Linked_Counting"), Sentence.Of("Linked_FolderCount", 2)], LinkedPickerText.TotalText(new PickerTotal.Counting(2)));
        Assert.Equal([Sentence.Of("Linked_CountFailed")], LinkedPickerText.TotalText(new PickerTotal.Failed()));
    }

    [Fact]
    public void A_ticked_row_shows_its_count_once_it_is_counted()
    {
        Assert.Equal(Sentence.Of("Linked_TrackCount", 84), LinkedPickerText.RowCount(Counted(84, 1)));
        Assert.Equal(Sentence.Of("Linked_TrackCountAtLeast", 500), LinkedPickerText.RowCount(Counted(500, 1, complete: false)));
        Assert.Null(LinkedPickerText.RowCount(new TallyState.Counting()));
        Assert.Null(LinkedPickerText.RowCount(new TallyState.Failed()));
        Assert.Null(LinkedPickerText.RowCount(null));
    }

    [Fact]
    public void Sizes_use_the_unit_that_keeps_the_number_small()
    {
        Assert.Equal(Sentence.Of("Unit_Bytes", "512"), LinkedPickerText.Bytes(512));
        Assert.Equal(Sentence.Of("Unit_KB", "2"), LinkedPickerText.Bytes(2048));
        Assert.Equal(Sentence.Of("Unit_MB", Number(12.3, "0.#")), LinkedPickerText.Bytes((long)(12.25 * 1024 * 1024)));
        Assert.Equal(Sentence.Of("Unit_GB", Number(1.23, "0.##")), LinkedPickerText.Bytes((long)(1.234 * 1024 * 1024 * 1024)));
    }

    private static LinkedSourceEntry Saved(params LinkedFolder[] folders) =>
        new("onedrive", "linked", null, false, folders, 0, 0, false, 0, null);

    /// <summary>The fallback is the folders saved when the window opened, not the ticks: ticking a folder in
    /// the pane must not move the pane into it.</summary>
    [Fact]
    public void The_right_pane_shows_the_chosen_folder_else_the_first_saved_else_the_first_suggested_else_the_root()
    {
        var picked = new DriveFolder("p", "/Photos", "Photos");
        DriveFolder[] suggested = [new("s1", "/Vinyl rips", "Vinyl rips")];
        var saved = Saved(new LinkedFolder("t1", "/Music/OutKast"));

        Assert.Equal(picked, LinkedPickerText.Chosen(picked, saved, suggested));
        Assert.Equal(new DriveFolder("t1", "/Music/OutKast", "OutKast"), LinkedPickerText.Chosen(null, saved, suggested));
        Assert.Equal(suggested[0], LinkedPickerText.Chosen(null, Saved(), suggested));
        Assert.Null(LinkedPickerText.Chosen(null, Saved(), null));
        Assert.Null(LinkedPickerText.Chosen(null, Saved(), []));
    }

    [Fact]
    public void A_folder_is_read_once_at_a_time_and_a_good_read_is_kept()
    {
        var reads = new FolderReads();
        var contents = new DriveContents([], [], null);

        Assert.True(reads.Start("a"));
        Assert.IsType<FolderRead.Reading>(reads["a"]);
        Assert.False(reads.Start("a"));

        reads.Finish("a", new FolderRead.Failed());
        Assert.True(reads.Start("a"));
        reads.Finish("a", new FolderRead.Done(contents));
        Assert.False(reads.Start("a"));
        Assert.Equal(new FolderRead.Done(contents), reads["a"]);
        Assert.Null(reads["b"]);
    }

    private static DriveContents Contents(int folders, params (string Format, long Size)[] files) => new(
        [.. Enumerable.Range(0, folders).Select(i => new DriveFolder($"f{i}", $"/A/f{i}", $"f{i}"))],
        [.. files.Select((f, i) => new DriveAudioFile($"{i}", $"{i}.x", f.Size, f.Format, i + 1, $"{i}"))],
        null);

    [Fact]
    public void The_line_under_the_folder_names_where_it_is_and_what_it_holds()
    {
        Assert.Equal(
            ["OutKast", Sentence.Of("Linked_TrackCount", 3), "FLAC, MP3", Sentence.Of("Unit_MB", "3")],
            LinkedPickerText.Summary(Contents(0, ("FLAC", 1024 * 1024), ("FLAC", 1024 * 1024), ("MP3", 1024 * 1024)), "OutKast"));
        Assert.Equal([Sentence.Of("Linked_FolderCount", 4)], LinkedPickerText.Summary(Contents(4), null));
        Assert.Equal(
            [Sentence.Of("Linked_FolderCountOne"), Sentence.Of("Linked_TrackCountOne"), "MP3", Sentence.Of("Unit_Bytes", "10")],
            LinkedPickerText.Summary(Contents(1, ("MP3", 10)), null));
        Assert.Empty(LinkedPickerText.Summary(Contents(0), null));
    }
}
