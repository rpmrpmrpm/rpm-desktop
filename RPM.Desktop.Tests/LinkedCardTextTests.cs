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
    public void Rows_for_an_allowed_account_list_every_provider()
    {
        var sources = new[] { Entry() };

        var rows = LinkedCardText.Rows(sources, LinkAccess.Allowed);

        Assert.Equal(["dropbox", "onedrive", "googledrive"], rows.Select(r => r.Provider));
        Assert.Equal(LinkedCardText.For(Entry(), "dropbox"), rows[0].Row);
        Assert.Equal(LinkedCardText.For(null, "onedrive"), rows[1].Row);
    }

    [Theory]
    [InlineData("linked")]
    [InlineData("needs-signin")]
    [InlineData("unavailable")]
    public void Rows_for_an_unknown_answer_list_only_the_accounts_already_linked(string state)
    {
        var rows = LinkedCardText.Rows(
            [Entry(state: state), Entry(provider: "onedrive", state: "removing")], LinkAccess.Unknown);

        var (provider, row) = Assert.Single(rows);
        Assert.Equal("dropbox", provider);
        Assert.Equal(LinkedCardText.For(Entry(state: state), "dropbox"), row);
        Assert.Empty(LinkedCardText.Rows([], LinkAccess.Unknown));
    }

    [Theory]
    [InlineData("linked")]
    [InlineData("needs-signin")]
    public void Rows_for_a_refused_account_list_only_providers_with_an_account_and_offer_only_unlink(string state)
    {
        var rows = LinkedCardText.Rows([Entry(state: state)], LinkAccess.Refused);

        var (provider, row) = Assert.Single(rows);
        Assert.Equal("dropbox", provider);
        Assert.Equal(Sentence.Of("Linked_LinkedAs", "Ann"), row.Status);
        Assert.Equal((false, false, false, true, false, false),
            (row.CanLink, row.CanSignIn, row.CanChooseFolders, row.CanUnlink, row.CanRetry, row.CanRefresh));
    }

    [Fact]
    public void Rows_for_a_refused_account_do_not_ask_it_to_sign_in_again()
    {
        var (_, row) = Assert.Single(LinkedCardText.Rows([Entry(state: "needs-signin")], LinkAccess.Refused));

        Assert.False(row.CanSignIn);
        Assert.Null(row.Warning);
    }

    [Fact]
    public void Rows_for_a_refused_account_with_nothing_linked_are_empty()
    {
        Assert.Empty(LinkedCardText.Rows([], LinkAccess.Refused));
        Assert.Empty(LinkedCardText.Rows([Entry(state: "removing")], LinkAccess.Refused));
    }

    [Fact]
    public void The_card_is_shown_with_the_answer_when_the_server_decides()
    {
        Assert.Null(LinkedCardText.ShownWith(null, LinkAccess.Allowed));
        Assert.Null(LinkedCardText.ShownWith(new LinkedCardState.SignedOut(), LinkAccess.Allowed));
        Assert.Equal(LinkAccess.Allowed, LinkedCardText.ShownWith(new LinkedCardState.Ready([], LinkAccess.Allowed), null));
        Assert.Null(LinkedCardText.ShownWith(new LinkedCardState.Ready([], LinkAccess.Refused), LinkAccess.Allowed));
        Assert.Equal(LinkAccess.Refused, LinkedCardText.ShownWith(new LinkedCardState.Ready([Entry()], LinkAccess.Refused), null));
    }

    [Fact]
    public void A_card_that_was_not_shown_stays_hidden_when_the_server_cannot_answer()
    {
        Assert.Null(LinkedCardText.ShownWith(new LinkedCardState.Failed(), null));
        // An account that had the card last time starts with an unknown access: a failed read keeps the card,
        // and an answer without links and without permission takes it away.
        Assert.Equal(LinkAccess.Unknown, LinkedCardText.ShownWith(new LinkedCardState.Failed(), LinkAccess.Unknown));
        Assert.Null(LinkedCardText.ShownWith(new LinkedCardState.Ready([], LinkAccess.Unknown), LinkAccess.Unknown));
        Assert.Null(LinkedCardText.ShownWith(new LinkedCardState.Ready([], LinkAccess.Unknown), null));
    }

    [Fact]
    public void An_unknown_answer_shows_the_accounts_already_linked() =>
        Assert.Equal(LinkAccess.Unknown,
            LinkedCardText.ShownWith(new LinkedCardState.Ready([Entry()], LinkAccess.Unknown), null));

    [Fact]
    public void A_card_that_was_shown_keeps_its_access_when_the_server_cannot_answer()
    {
        Assert.Equal(LinkAccess.Allowed, LinkedCardText.ShownWith(new LinkedCardState.Failed(), LinkAccess.Allowed));
        Assert.Equal(LinkAccess.Allowed,
            LinkedCardText.ShownWith(new LinkedCardState.Ready([], LinkAccess.Unknown), LinkAccess.Allowed));
        Assert.Equal(LinkAccess.Refused,
            LinkedCardText.ShownWith(new LinkedCardState.Ready([Entry()], LinkAccess.Unknown), LinkAccess.Refused));
        Assert.Null(LinkedCardText.ShownWith(new LinkedCardState.Ready([], LinkAccess.Unknown), LinkAccess.Refused));
    }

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
    public void Linked_with_folders_offers_refresh_while_no_scan_runs()
    {
        Assert.True(LinkedCardText.For(Entry(), "dropbox").CanRefresh);
        Assert.False(LinkedCardText.For(Entry(scanning: true), "dropbox").CanRefresh);
        Assert.False(LinkedCardText.For(Entry() with { Folders = [] }, "dropbox").CanRefresh);
    }

    [Fact]
    public void Refresh_is_offered_only_for_an_account_rpm_can_read()
    {
        Assert.False(LinkedCardText.For(Entry(state: "needs-signin"), "dropbox").CanRefresh);
        Assert.False(LinkedCardText.For(Entry(state: "unavailable"), "dropbox").CanRefresh);
        Assert.False(LinkedCardText.For(null, "dropbox").CanRefresh);
        Assert.False(LinkedCardText.For(Entry(provider: "googledrive"), "googledrive").CanRefresh);
    }

    [Fact]
    public void One_track_uses_the_singular() =>
        Assert.Equal(Sentence.Of("Linked_TrackCountOne"), LinkedCardText.For(Entry(tracks: 1), "dropbox").Count);

    [Fact]
    public void The_tracks_already_on_this_computer_are_said_under_the_count()
    {
        Assert.Null(LinkedCardText.For(Entry(), "dropbox").Held);
        Assert.Equal(Sentence.Of("Linked_Held", 5), LinkedCardText.For(Entry(), "dropbox", held: 5).Held);
        Assert.Equal(Sentence.Of("Linked_HeldOne"), LinkedCardText.For(Entry(), "dropbox", held: 1).Held);

        // The library can be read before the account's count catches up. The line never says more.
        Assert.Equal(Sentence.Of("Linked_Held", 12), LinkedCardText.For(Entry(), "dropbox", held: 40).Held);

        // An account that is not linked says nothing about it.
        Assert.Null(LinkedCardText.For(null, "dropbox", held: 5).Held);
    }

    [Fact]
    public void A_scan_that_ends_is_seen_once()
    {
        LinkedCardState Read(params LinkedSourceEntry[] sources) => new LinkedCardState.Ready(sources, LinkAccess.Allowed);

        var scanning = Read(Entry(), Entry(provider: "onedrive", scanning: true));
        var done = Read(Entry(), Entry(provider: "onedrive"));

        Assert.True(LinkedCardText.ScanEnded(scanning, done));
        Assert.False(LinkedCardText.ScanEnded(done, done));
        Assert.False(LinkedCardText.ScanEnded(scanning, scanning));
        Assert.False(LinkedCardText.ScanEnded(done, scanning));

        // The first read, and a read that failed, say nothing about a scan.
        Assert.False(LinkedCardText.ScanEnded(null, done));
        Assert.False(LinkedCardText.ScanEnded(scanning, new LinkedCardState.Failed()));

        // An account that went away while it was scanning is not a scan that finished.
        Assert.False(LinkedCardText.ScanEnded(scanning, Read(Entry())));
    }

    [Fact]
    public void Rows_take_each_provider_s_held_count()
    {
        var rows = LinkedCardText.Rows(
            [Entry(), Entry(provider: "onedrive", tracks: 40)], LinkAccess.Allowed,
            new Dictionary<string, int> { ["onedrive"] = 26 });

        Assert.Null(rows[0].Row.Held);
        Assert.Equal(Sentence.Of("Linked_Held", 26), rows[1].Row.Held);
    }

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

    [Fact]
    public void An_account_with_no_folders_says_it_adds_no_music_and_offers_its_folders()
    {
        var row = LinkedCardText.For(Entry(tracks: 0) with { Folders = [] }, "dropbox");

        Assert.Equal(Sentence.Of("Linked_LinkedAs", "Ann"), row.Status);
        Assert.Equal(Sentence.Of("Linked_TrackCount", 0), row.Count);
        Assert.Equal(Sentence.Of("Linked_NoFolders", "Dropbox"), row.Warning);
        Assert.Equal(LinkedMark.Warning, row.Mark);
        Assert.True(row.CanChooseFolders);
        Assert.True(row.CanUnlink);
        Assert.False(row.CanRefresh);
        Assert.Equal(
            Sentence.Of("Linked_NoFolders", "OneDrive"),
            LinkedCardText.For(Entry(provider: "onedrive") with { Folders = [] }, "onedrive").Warning);
    }

    [Fact]
    public void No_folders_is_said_while_the_last_tracks_are_removed_and_before_an_old_scan_result()
    {
        Assert.Equal(
            Sentence.Of("Linked_NoFolders", "Dropbox"),
            LinkedCardText.For(Entry(scanning: true) with { Folders = [] }, "dropbox").Warning);
        Assert.Equal(
            Sentence.Of("Linked_NoFolders", "Dropbox"),
            LinkedCardText.For(Entry(lastScan: "folder-gone") with { Folders = [] }, "dropbox").Warning);
    }

    [Fact]
    public void Sign_in_again_is_said_before_no_folders_which_wait_for_the_sign_in()
    {
        var row = LinkedCardText.For(Entry(state: "needs-signin") with { Folders = [] }, "dropbox");

        Assert.Equal(Sentence.Of("Linked_SignInAgain", "Dropbox"), row.Warning);
        Assert.False(row.CanChooseFolders);
    }

    [Fact]
    public void No_folders_is_said_to_an_account_that_may_no_longer_link()
    {
        var (_, row) = Assert.Single(LinkedCardText.Rows([Entry() with { Folders = [] }], LinkAccess.Refused));

        Assert.Equal(Sentence.Of("Linked_NoFolders", "Dropbox"), row.Warning);
        Assert.False(row.CanChooseFolders);
    }

    [Fact]
    public void An_account_with_folders_has_no_warning()
    {
        var row = LinkedCardText.For(Entry(), "dropbox");

        Assert.Null(row.Warning);
        Assert.Equal(LinkedMark.Linked, row.Mark);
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
        Assert.Equal(Sentence.Of("Linked_NoDrive", "OneDrive"), LinkedCardText.LinkFailure(new LinkOutcome.NoDrive(), "onedrive"));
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
            foreach (var held in new[] { 0, 1, 3 })
            foreach (var folders in new[] { true, false })
            {
                var entry = Entry(state, provider, tracks: tracks, scanning: scanning, lastScan: scan);
                var row = LinkedCardText.For(folders ? entry : entry with { Folders = [] }, provider, held);
                phrases.AddRange([row.Status, .. new[] { row.Count, row.Warning, row.Held }.OfType<Sentence>()]);
            }
        }
        var (title, body) = LinkedCardText.UnlinkPrompt(Entry());
        phrases.AddRange([title, body]);
        LinkOutcome[] outcomes = [new LinkOutcome.TimedOut(), new LinkOutcome.Expired(), new LinkOutcome.Failed(), new LinkOutcome.NoDrive()];
        phrases.AddRange(outcomes.Select(o => LinkedCardText.LinkFailure(o, "dropbox")).OfType<Sentence>());

        foreach (var key in phrases.SelectMany(Keys).Distinct())
            Assert.True(doc.RootElement.TryGetProperty(key, out _), $"{key} is not in strings.json");

        static IEnumerable<string> Keys(Sentence p) => p.Args.OfType<Sentence>().SelectMany(Keys).Prepend(p.StringKey);
    }
}
