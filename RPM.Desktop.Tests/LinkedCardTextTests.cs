using System.Text.Json;
using RPM.Core.Cloud.Linked;
using RPM.Desktop.Presentation.Settings;
using RPM.Desktop.Services.Cloud;

namespace RPM.Desktop.Tests;

/// <summary>
/// What the linked storage card says for each provider, and which buttons it shows. An account that
/// rpm could not ask about is an error, never "Not linked".
/// </summary>
public class LinkedCardTextTests
{
    private static LinkedSourceEntry Entry(
        string state = "linked", string provider = "dropbox", string? account = "Ann", int tracks = 12,
        bool scanning = false, string? lastScan = "ok") =>
        new(provider, state, account, CanWrite: true, Folders: [new LinkedFolder("id:1", "/Music")],
            TrackCount: tracks, MissingCount: 0, Scanning: scanning, LastScanAt: 1, LastScanResult: lastScan);

    [Fact]
    public void Not_linked_shows_link()
    {
        var row = LinkedCardText.For(null, "dropbox");

        Assert.Equal("Dropbox", row.Name);
        Assert.Equal(Sentence.Of("Linked_NotLinked"), row.Status);
        Assert.Equal((true, false, false, false), (row.CanLink, row.CanSignIn, row.CanChooseFolders, row.CanUnlink));
        Assert.Equal(LinkedMark.Off, row.Mark);
        Assert.Null(row.Count);
    }

    [Fact]
    public void Linked_shows_name_count_and_scanning()
    {
        var row = LinkedCardText.For(Entry(scanning: true), "dropbox");

        Assert.Equal(Sentence.Of("Linked_LinkedAs", "Ann"), row.Status);
        Assert.Equal(Sentence.Of("Linked_Scanning", Sentence.Of("Linked_TrackCount", 12)), row.Count);
        Assert.Equal((false, false, true, true), (row.CanLink, row.CanSignIn, row.CanChooseFolders, row.CanUnlink));
        Assert.Equal(LinkedMark.Linked, row.Mark);
        Assert.Null(row.Warning);

        Assert.Equal(Sentence.Of("Linked_TrackCount", 12), LinkedCardText.For(Entry(), "dropbox").Count);
    }

    [Fact]
    public void One_track_uses_the_singular() =>
        Assert.Equal(Sentence.Of("Linked_TrackCountOne"), LinkedCardText.For(Entry(tracks: 1), "dropbox").Count);

    [Fact]
    public void Needs_signin_shows_sign_in_again()
    {
        var row = LinkedCardText.For(Entry(state: "needs-signin", provider: "onedrive"), "onedrive");

        Assert.Equal(Sentence.Of("Linked_SignInAgain", "OneDrive"), row.Warning);
        Assert.Equal((false, true, false, true), (row.CanLink, row.CanSignIn, row.CanChooseFolders, row.CanUnlink));
        Assert.Equal(LinkedMark.Warning, row.Mark);
        // The tracks stay, so the count stays.
        Assert.Equal(Sentence.Of("Linked_TrackCount", 12), row.Count);
    }

    [Theory]
    [InlineData("folder-gone")]
    [InlineData("folder-empty")]
    public void A_folder_gone_scan_says_nothing_was_removed(string reason)
    {
        var row = LinkedCardText.For(Entry(lastScan: reason), "dropbox");

        Assert.Equal(Sentence.Of("Linked_FolderUnreadable"), row.Warning);
        Assert.True(row.CanChooseFolders);
    }

    [Fact]
    public void Google_drive_is_coming_later()
    {
        var row = LinkedCardText.For(null, "googledrive");

        Assert.Equal("Google Drive", row.Name);
        Assert.Equal(Sentence.Of("Linked_ComingLater"), row.Status);
        Assert.False(row.CanLink || row.CanSignIn || row.CanChooseFolders || row.CanUnlink || row.CanRetry);
    }

    /// <summary>The accounts service could not be asked: the tracks are still there, and the card offers
    /// to try again rather than to link.</summary>
    [Fact]
    public void An_unavailable_account_is_an_error_not_not_linked()
    {
        var row = LinkedCardText.For(Entry(state: "unavailable", account: null), "dropbox");

        Assert.Equal(Sentence.Of("Linked_LoadFailed"), row.Status);
        Assert.True(row.CanRetry);
        Assert.False(row.CanLink);
    }

    /// <summary>An account being removed after a replace can be listed beside the new one. The row shows
    /// the live account; one that is only being removed reads as not linked.</summary>
    [Fact]
    public void The_live_account_is_shown_before_one_being_removed()
    {
        var removing = Entry(state: "removing", account: null);
        var live = Entry(account: "Bob");

        Assert.Same(live, LinkedCardText.EntryFor([removing, live], "dropbox"));
        Assert.Equal(Sentence.Of("Linked_NotLinked"), LinkedCardText.For(LinkedCardText.EntryFor([removing], "dropbox"), "dropbox").Status);
    }

    [Fact]
    public void Unlink_asks_with_the_track_count_and_provider()
    {
        var (title, body) = LinkedCardText.UnlinkPrompt(Entry(provider: "onedrive", tracks: 40));

        Assert.Equal(Sentence.Of("Linked_UnlinkTitle", "OneDrive"), title);
        Assert.Equal(Sentence.Of("Linked_UnlinkBody", 40, "OneDrive"), body);
    }

    /// <summary>A closed sheet says nothing; a timeout and the other failures say one plain line.</summary>
    [Fact]
    public void A_link_that_did_not_finish_says_why()
    {
        Assert.Null(LinkedCardText.LinkFailure(new LinkOutcome.Cancelled(), "dropbox"));
        Assert.Null(LinkedCardText.LinkFailure(new LinkOutcome.Linked("Ann"), "dropbox"));
        Assert.Equal(Sentence.Of("Linked_LinkTimedOut", "Dropbox"), LinkedCardText.LinkFailure(new LinkOutcome.TimedOut(), "dropbox"));
        Assert.Equal(Sentence.Of("Linked_LinkExpired"), LinkedCardText.LinkFailure(new LinkOutcome.Expired(), "dropbox"));
        Assert.Equal(Sentence.Of("Linked_LinkFailed", "OneDrive"), LinkedCardText.LinkFailure(new LinkOutcome.Refused(), "onedrive"));
        Assert.Equal(Sentence.Of("Linked_LinkFailed", "OneDrive"), LinkedCardText.LinkFailure(new LinkOutcome.Failed(), "onedrive"));
    }

    /// <summary>The keys are handed out here rather than written at a <c>Loc.Get</c> call, so they are
    /// checked against the string table. A key nobody wrote renders on screen as the key itself.</summary>
    [Fact]
    public void Every_key_is_in_the_string_table()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(SharedFiles.Path("strings.json")));
        string[] states = ["linked", "needs-signin", "removing", "unavailable"];
        var phrases = new List<Sentence>();
        foreach (var provider in LinkedCardText.Providers)
        {
            phrases.Add(LinkedCardText.For(null, provider).Status);
            foreach (var state in states)
            foreach (var scan in new[] { "ok", "folder-gone" })
            foreach (var tracks in new[] { 1, 5 })
            foreach (var scanning in new[] { true, false })
            {
                var row = LinkedCardText.For(Entry(state, provider, tracks: tracks, scanning: scanning, lastScan: scan), provider);
                phrases.AddRange([row.Status, .. new[] { row.Count, row.Warning }.OfType<Sentence>()]);
            }
        }
        var (title, body) = LinkedCardText.UnlinkPrompt(Entry());
        phrases.AddRange([title, body]);
        LinkOutcome[] outcomes = [new LinkOutcome.TimedOut(), new LinkOutcome.Expired(), new LinkOutcome.Failed()];
        phrases.AddRange(outcomes.Select(o => LinkedCardText.LinkFailure(o, "dropbox")).OfType<Sentence>());

        foreach (var key in phrases.SelectMany(Keys).Distinct())
            Assert.True(doc.RootElement.TryGetProperty(key, out _), $"{key} is not in strings.json");

        static IEnumerable<string> Keys(Sentence p) => p.Args.OfType<Sentence>().SelectMany(Keys).Prepend(p.StringKey);
    }
}
