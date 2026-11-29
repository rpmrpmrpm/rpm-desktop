using System.Net;
using System.Text;
using RPM.Core.Cloud;
using Xunit;

namespace RPM.Core.Tests;

/// <summary>Usernames, display names, @mentions, reporting a person and the check for words that may
/// offend: the rules as the server and the phones hold them, and what the client sends and reads.</summary>
public sealed class RpmCommunityNamesTests
{
    // ── usernames ──

    [Theory]
    [InlineData("  @Ann.Lee ", "ann.lee")]
    [InlineData("@@bo", "bo")]
    [InlineData("CAN_72", "can_72")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void A_typed_username_is_trimmed_lowered_and_loses_its_at(string? typed, string normal)
        => Assert.Equal(normal, RpmUsername.Normal(typed));

    [Theory]
    [InlineData("ann", true)]
    [InlineData("a1_", true)]
    [InlineData("7up", true)]
    [InlineData("ann.lee", true)]
    [InlineData("abcdefghijklmno", true)]
    [InlineData("ab", false)]
    [InlineData("abcdefghijklmnop", false)]
    [InlineData("_ann", false)]
    [InlineData(".ann", false)]
    [InlineData("ann.", false)]
    [InlineData("Ann", false)]
    [InlineData("an n", false)]
    [InlineData("ann\n", false)]
    [InlineData("anné", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_username_follows_the_servers_rules(string? normal, bool valid)
        => Assert.Equal(valid, RpmUsername.IsValid(normal));

    [Theory]
    [InlineData("Ann Lee!", "annlee")]
    [InlineData("@bo.k_9", "bo.k_9")]
    [InlineData("abcdefghijklmnopqrstu", "abcdefghijklmno")]
    [InlineData("ÄNN", "nn")]
    public void The_field_keeps_only_what_a_username_can_hold(string typed, string kept)
        => Assert.Equal(kept, RpmUsername.Filter(typed));

    [Fact]
    public void The_field_says_what_it_can_before_and_after_asking()
    {
        Assert.Equal(RpmUsernameCheck.Unchecked, RpmUsername.Before(""));
        Assert.Equal(RpmUsernameCheck.Invalid, RpmUsername.Before("ab"));
        Assert.Equal(RpmUsernameCheck.Checking, RpmUsername.Before("ann"));

        Assert.Equal(RpmUsernameCheck.Unknown, RpmUsername.Of(null));
        Assert.Equal(RpmUsernameCheck.Free, RpmUsername.Of(new RpmNameAvailability(true)));
        Assert.Equal(RpmUsernameCheck.Taken, RpmUsername.Of(new RpmNameAvailability(false, "taken")));
        Assert.Equal(RpmUsernameCheck.Offensive, RpmUsername.Of(new RpmNameAvailability(false, "offensive")));
        Assert.Equal(RpmUsernameCheck.Invalid, RpmUsername.Of(new RpmNameAvailability(false, "invalid")));
        Assert.Equal(RpmUsernameCheck.Taken, RpmUsername.Of(new RpmNameAvailability(false, "a word from a newer server")));
    }

    [Fact]
    public void A_page_saves_with_the_username_empty_free_or_unknown_but_not_taken()
    {
        Assert.True(RpmUsername.MaySave(chosen: "", "", RpmUsernameCheck.Unchecked));
        Assert.True(RpmUsername.MaySave(chosen: "", "ann", RpmUsernameCheck.Free));
        Assert.True(RpmUsername.MaySave(chosen: "", "ann", RpmUsernameCheck.Unknown));
        Assert.False(RpmUsername.MaySave(chosen: "", "ann", RpmUsernameCheck.Checking));
        Assert.False(RpmUsername.MaySave(chosen: "", "ann", RpmUsernameCheck.Taken));
        Assert.False(RpmUsername.MaySave(chosen: "", "ann", RpmUsernameCheck.Offensive));
        Assert.False(RpmUsername.MaySave(chosen: null, "ab", RpmUsernameCheck.Unknown));
        // Chosen once, the field is not offered: whatever it holds does not stop a save.
        Assert.True(RpmUsername.MaySave(chosen: "bo", "ab", RpmUsernameCheck.Invalid));
    }

    // ── display names ──

    [Fact]
    public void A_display_name_changes_once_every_fourteen_days_and_the_first_change_is_free()
    {
        const long changed = 1_700_000_000_000;
        var next = changed + 14L * 24 * 60 * 60 * 1000;

        Assert.Equal(0, RpmDisplayName.NextChangeAt(0));
        Assert.Equal(next, RpmDisplayName.NextChangeAt(changed));
        Assert.True(RpmDisplayName.Locked(changed, next - 1));
        Assert.False(RpmDisplayName.Locked(changed, next));
        Assert.False(RpmDisplayName.Locked(0, changed));

        Assert.False(RpmDisplayName.IsValid("A"));
        Assert.True(RpmDisplayName.IsValid("Al"));
        Assert.True(RpmDisplayName.IsValid(new string('x', 40)));
        Assert.False(RpmDisplayName.IsValid(new string('x', 41)));
    }

    [Fact]
    public async Task The_own_profile_reads_the_username_the_last_name_change_and_the_developer_mark()
    {
        var handler = new Answering(HttpStatusCode.OK,
            """
            { "userId": "u1", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0,
              "username": "ann", "displayNameChangedAt": 1700000000000, "developer": true }
            """);

        var mine = await Client(handler, "t").GetOwnPersonAsync();
        var profile = await Client(handler, "t").GetProfileAsync();

        Assert.NotNull(mine);
        Assert.Equal("ann", mine.Username);
        Assert.True(mine.Developer);
        Assert.Equal(1700000000000 + (long)RpmDisplayName.Every.TotalMilliseconds, mine.NameNextChangeAt);
        Assert.Equal("ann", profile.Username);
        Assert.True(profile.Developer);
        Assert.Equal(mine.NameNextChangeAt, profile.NameNextChangeAt);
    }

    [Fact]
    public async Task Posts_replies_and_reviews_carry_the_developer_mark()
    {
        var handler = new Answering(HttpStatusCode.OK,
            """
            { "items": [
              { "kind": "post", "createdAt": 2,
                "post": { "ownerId": "u1", "postId": "p1", "authorName": "Ann", "hasAvatar": false, "body": "Hi",
                          "createdAt": 2, "ups": 0, "downs": 0, "score": 0, "myVote": 0, "replyCount": 0,
                          "authorDeveloper": true } },
              { "kind": "review", "createdAt": 1,
                "review": { "albumId": "a1", "userId": "u2", "authorName": "Bo", "hasAvatar": false, "rating": 8,
                            "body": "", "createdAt": 1, "updatedAt": 1, "ups": 0, "downs": 0, "score": 0, "myVote": 0,
                            "authorDeveloper": true } } ] }
            """);

        var page = await Client(handler).GetFeedAsync(null, 20);

        Assert.True(page!.Known[0].Post!.AuthorDeveloper);
        Assert.True(page.Known[1].Review!.AuthorDeveloper);
        Assert.False(page.Known[0].Post!.AuthorSupporter);
    }

    // ── refused names: 409 and 400 ──

    [Theory]
    [InlineData(true, 409, RpmNameRefusedException.TakenKey)]
    [InlineData(true, 400, RpmNameRefusedException.NotAllowedKey)]
    [InlineData(false, 409, RpmNameRefusedException.TooSoonKey)]
    [InlineData(false, 400, RpmNameRefusedException.NotAllowedKey)]
    public void A_refused_name_has_its_sentence(bool forUsername, int status, string key)
        => Assert.Equal(key, RpmNameRefusedException.KeyFor(forUsername, status));

    [Fact]
    public async Task A_username_is_put_once_and_a_taken_one_is_refused_as_taken()
    {
        var handler = new Answering(HttpStatusCode.Conflict, """{ "error": "that username is taken", "reason": "taken" }""");

        var refused = await Assert.ThrowsAsync<RpmNameRefusedException>(() => Client(handler, "t").SetUsernameAsync("ann"));

        Assert.Equal("PUT", handler.Method);
        Assert.Equal("/profile/username", handler.Asked);
        Assert.Equal("""{"username":"ann"}""", handler.Sent);
        Assert.True(refused.ForUsername);
        Assert.Equal(409, refused.Status);
        Assert.Equal("taken", refused.Reason);
        Assert.Equal("Profile_NameTaken", refused.MessageKey);
    }

    [Fact]
    public async Task An_offensive_username_is_refused_as_not_allowed()
    {
        var handler = new Answering(HttpStatusCode.BadRequest, """{ "error": "that username is not allowed", "reason": "offensive" }""");

        var refused = await Assert.ThrowsAsync<RpmNameRefusedException>(() => Client(handler, "t").SetUsernameAsync("ann"));

        Assert.Equal(400, refused.Status);
        Assert.Equal("offensive", refused.Reason);
        Assert.Equal("Profile_NameNotAllowed", refused.MessageKey);
    }

    [Fact]
    public async Task A_display_name_changed_too_soon_is_refused_as_too_soon_not_as_taken()
    {
        var handler = new Answering(HttpStatusCode.Conflict,
            """{ "error": "the display name can be changed once every 14 days", "nextChangeAt": 1700001209600000 }""");

        var refused = await Assert.ThrowsAsync<RpmNameRefusedException>(() => Client(handler, "t").SetDisplayNameAsync("Ann"));

        Assert.Equal("/profile", handler.Asked);
        Assert.Equal("""{"displayName":"Ann"}""", handler.Sent);
        Assert.False(refused.ForUsername);
        Assert.Equal(1700001209600000, refused.NextChangeAt);
        Assert.Equal("Profile_NameTooSoon", refused.MessageKey);
    }

    [Fact]
    public async Task A_refusal_without_a_body_still_says_which_refusal_it_is()
    {
        var refused = await Assert.ThrowsAsync<RpmNameRefusedException>(
            () => Client(new Answering(HttpStatusCode.BadRequest, ""), "t").SetDisplayNameAsync("A"));

        Assert.Null(refused.Reason);
        Assert.Equal("Profile_NameNotAllowed", refused.MessageKey);
    }

    [Fact]
    public async Task A_username_saved_answers_the_profile()
    {
        var handler = new Answering(HttpStatusCode.OK,
            """{ "userId": "u1", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0, "username": "ann" }""");

        var profile = await Client(handler, "t").SetUsernameAsync("ann");

        Assert.Equal("ann", profile.Username);
    }

    [Fact]
    public async Task Availability_is_asked_by_name_and_an_unanswered_question_is_null()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "available": false, "reason": "taken" }""");
        var said = await Client(handler, "t").GetUsernameAvailabilityAsync("ann.lee");

        Assert.Equal("/profile/username-available?username=ann.lee", handler.Asked);
        Assert.Equal(RpmUsernameCheck.Taken, RpmUsername.Of(said));

        // A server without the route answers 404; one that fails answers 500. Neither blocks the save.
        Assert.Null(await Client(new Answering(HttpStatusCode.NotFound, null), "t").GetUsernameAvailabilityAsync("ann"));
        Assert.Null(await Client(new Answering(HttpStatusCode.InternalServerError, ""), "t").GetUsernameAvailabilityAsync("ann"));
    }

    [Fact]
    public async Task A_mention_asks_whose_username_it_is_and_nobodys_is_null()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "userId": "u9", "username": "ann", "displayName": "Ann", "hasAvatar": true }""");
        var found = await Client(handler).GetPersonByUsernameAsync("Ann");

        Assert.Equal("/people/by-username/ann", handler.Asked);
        Assert.Equal("u9", found?.UserId);
        Assert.Null(await Client(new Answering(HttpStatusCode.NotFound, null)).GetPersonByUsernameAsync("ann"));

        // A name that cannot be a username is not asked for.
        var unasked = new Answering(HttpStatusCode.OK, "{}");
        Assert.Null(await Client(unasked).GetPersonByUsernameAsync("a"));
        Assert.Null(unasked.Asked);
    }

    // ── mentions ──

    [Fact]
    public void Mentions_are_found_as_the_server_reads_them()
    {
        const string text = "Hi @Ann.Lee, and @bob. Mail me at x@ann.com. @ab is short, @_no starts wrong, @verylongusername1 is long, @cee_.";

        var found = RpmMentions.In(text);

        Assert.Equal(["ann.lee", "bob", "cee_"], found.Select(m => m.Username));
        // The "@" is part of the mention; a full stop after the name is not.
        Assert.Equal("@Ann.Lee", text.Substring(found[0].Start, found[0].Length));
        Assert.Equal("@bob", text.Substring(found[1].Start, found[1].Length));
        Assert.Equal("@cee_", text.Substring(found[2].Start, found[2].Length));
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("no names here")]
    [InlineData("word@ann")]
    [InlineData("@@ann")]
    public void Text_without_a_mention_has_none(string? text) => Assert.Empty(RpmMentions.In(text));

    [Fact]
    public void A_mention_can_start_the_text_and_follow_punctuation()
    {
        Assert.Equal(["ann", "bob"], RpmMentions.In("@ann (@bob)").Select(m => m.Username));
    }

    // ── reporting a person ──

    [Fact]
    public async Task A_person_is_reported_as_a_user_with_the_post_that_led_to_it()
    {
        var handler = new Answering(HttpStatusCode.NoContent, null);

        await Client(handler, "t").ReportUserAsync("u9", RpmReportReason.Harassment, ownerId: "u9", postId: "p1");

        Assert.Equal("POST", handler.Method);
        Assert.Equal("/reports", handler.Asked);
        Assert.Equal("""{"targetType":"user","targetId":"u9","ownerId":"u9","postId":"p1","reason":"harassment"}""", handler.Sent);
    }

    [Fact]
    public async Task A_person_reported_from_their_page_names_no_post()
    {
        var handler = new Answering(HttpStatusCode.NoContent, null);

        await Client(handler, "t").ReportUserAsync("u9", RpmReportReason.Impersonation);

        Assert.Equal("""{"targetType":"user","targetId":"u9","reason":"impersonation"}""", handler.Sent);
    }

    // ── posts that may offend ──

    [Fact]
    public async Task A_checked_post_that_may_offend_is_held_back()
    {
        var handler = new Answering((HttpStatusCode)422, """{ "error": "this may offend", "mayOffend": true, "words": ["darn"] }""");

        var held = await Assert.ThrowsAsync<RpmMayOffendException>(
            () => Client(handler, "t").CreatePostAsync("darn it", null, check: true));

        Assert.Contains("\"check\":true", handler.Sent, StringComparison.Ordinal);
        Assert.Equal(["darn"], held.Words);
    }

    [Fact]
    public async Task A_post_sent_anyway_has_no_check()
    {
        var handler = new Answering(HttpStatusCode.OK,
            """
            { "ownerId": "u", "postId": "p", "authorName": "Ann", "hasAvatar": false, "body": "darn it", "createdAt": 1,
            "ups": 0, "downs": 0, "score": 0, "myVote": 0, "replyCount": 0 }
            """);

        await Client(handler, "t").CreatePostAsync("darn it", null);

        Assert.DoesNotContain("check", handler.Sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_checked_reply_that_may_offend_is_held_back_too()
    {
        var handler = new Answering((HttpStatusCode)422, """{ "mayOffend": true, "words": [] }""");

        await Assert.ThrowsAsync<RpmMayOffendException>(
            () => Client(handler, "t").ReplyAsync("o", "p", null, "darn", check: true));

        Assert.Equal("/profiles/o/posts/p/replies", handler.Asked);
        Assert.Contains("\"check\":true", handler.Sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_422_that_is_not_about_offence_fails_as_any_other_status()
    {
        var handler = new Answering((HttpStatusCode)422, """{ "error": "something else" }""");

        await Assert.ThrowsAsync<HttpRequestException>(() => Client(handler, "t").CreatePostAsync("hi", null, check: true));
    }

    [Fact]
    public async Task A_mention_notice_is_a_kind_the_list_keeps()
    {
        var handler = new Answering(HttpStatusCode.OK,
            """
            { "items": [ { "id": "1", "kind": "mention", "fromUserId": "u", "fromName": "Ann", "fromHasAvatar": false,
                           "ownerId": "u", "postId": "p", "replyId": "r" } ], "unread": 1 }
            """);

        var page = await Client(handler, "t").GetNoticesAsync(null);

        var notice = Assert.Single(page.Items!);
        Assert.True(notice.Known);
        Assert.Equal(RpmNotice.MentionKind, notice.Kind);
        Assert.Equal("p", notice.PostId);
    }

    private static RpmCommunityClient Client(HttpMessageHandler handler, string? token = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") },
            _ => Task.FromResult(token));

    /// <summary>Answers every request with <paramref name="status"/> and <paramref name="json"/> (no body
    /// when it is null), and notes what was asked and sent.</summary>
    private sealed class Answering(HttpStatusCode status, string? json) : HttpMessageHandler
    {
        public string? Asked { get; private set; }

        public string? Method { get; private set; }

        public string? Sent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.RequestUri?.PathAndQuery;
            Method = request.Method.Method;
            Sent = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            var answer = new HttpResponseMessage(status);
            if (json is not null)
                answer.Content = new StringContent(json, Encoding.UTF8, "application/json");
            return answer;
        }
    }
}
