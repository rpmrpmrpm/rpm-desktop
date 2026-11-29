using System.Net;
using System.Text;
using RPM.Core.Cloud;
using Xunit;

namespace RPM.Core.Tests;

/// <summary>The profile description (bio) and the reasons a report gives: the rules as the server holds
/// them, and what the client sends and reads.</summary>
public sealed class RpmCommunityBioReportsTests
{
    // ── the description ──

    [Fact]
    public async Task A_description_is_put_as_bio_and_the_cleaned_text_comes_back()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "bio": "Records\nand tapes" }""");

        var kept = await Client(handler, "t").SetBioAsync("Records\nand tapes");

        Assert.Equal("PUT", handler.Method);
        Assert.Equal("/profile/bio", handler.Asked);
        Assert.Equal("""{"bio":"Records\nand tapes"}""", handler.Sent);
        Assert.Equal("Records\nand tapes", kept);
    }

    [Fact]
    public async Task An_empty_description_is_sent_to_remove_it()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "bio": "" }""");

        var kept = await Client(handler, "t").SetBioAsync("");

        Assert.Equal("""{"bio":""}""", handler.Sent);
        Assert.Equal("", kept);
    }

    [Fact]
    public async Task A_description_that_is_not_allowed_is_refused_with_the_name_sentence()
    {
        var handler = new Answering(HttpStatusCode.BadRequest,
            """{ "error": "that description is not allowed", "reason": "offensive" }""");

        var refused = await Assert.ThrowsAsync<RpmBioRefusedException>(() => Client(handler, "t").SetBioAsync("darn"));

        Assert.Equal("offensive", refused.Reason);
        Assert.Equal("Profile_NameNotAllowed", refused.MessageKey);
    }

    [Fact]
    public async Task A_description_needs_a_token()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "bio": "" }""");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Client(handler).SetBioAsync("hi"));
        Assert.Null(handler.Asked);
    }

    [Fact]
    public async Task A_persons_page_reads_their_description()
    {
        var handler = new Answering(HttpStatusCode.OK,
            """
            { "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 1,
              "bio": "Jazz on Sundays\nwith @bob" }
            """);

        var person = await Client(handler).GetPersonAsync("u");

        Assert.Equal("Jazz on Sundays\nwith @bob", person!.Bio);
    }

    [Fact]
    public async Task The_own_profile_reads_the_description_too()
    {
        var handler = new Answering(HttpStatusCode.OK,
            """{ "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 1, "bio": "Hi" }""");

        Assert.Equal("Hi", (await Client(handler, "t").GetProfileAsync()).Bio);
        Assert.Equal("Hi", (await Client(handler, "t").GetOwnPersonAsync())!.Bio);
    }

    [Fact]
    public async Task A_profile_without_a_description_reads_as_none()
    {
        var handler = new Answering(HttpStatusCode.OK,
            """{ "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 1 }""");

        Assert.True(string.IsNullOrEmpty((await Client(handler).GetPersonAsync("u"))!.Bio));
    }

    [Theory]
    [InlineData("one\ntwo\nthree\nfour", "one\ntwo\nthree\nfour")]
    [InlineData("one\ntwo\nthree\nfour\nfive", "one\ntwo\nthree\nfour")]
    [InlineData("one\rtwo\rthree\rfour\rfive\rsix", "one\rtwo\rthree\rfour")]
    [InlineData("one\r\ntwo\r\nthree\r\nfour\r\nfive", "one\r\ntwo\r\nthree\r\nfour")]
    [InlineData("a\n\n\n\n", "a\n\n\n")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void The_field_keeps_four_lines(string? typed, string kept) => Assert.Equal(kept, RpmBio.Fit(typed));

    [Fact]
    public void The_field_keeps_160_characters_and_counts_a_break_pair_as_one()
    {
        var longText = new string('a', 200);
        Assert.Equal(new string('a', RpmBio.Most), RpmBio.Fit(longText));

        var paired = new string('a', 158) + "\r\nbcd";
        Assert.Equal(new string('a', 158) + "\r\nb", RpmBio.Fit(paired));
        Assert.Equal(RpmBio.Most, RpmBio.Count(RpmBio.Fit(paired)));
        Assert.Equal(3, RpmBio.Count("a\r\nb"));
        Assert.Equal(3, RpmBio.Count("a\rb"));
        Assert.Equal(0, RpmBio.Count(null));
    }

    [Theory]
    [InlineData("  Hello  ", "Hello")]
    [InlineData("\r\n\r\nOne  \r\n\r\n\r\nTwo\r\n\r\n", "One\n\nTwo")]
    [InlineData("One\rTwo", "One\nTwo")]
    [InlineData("A\tB", "AB")]
    [InlineData(null, "")]
    public void A_description_is_cleaned_as_the_server_cleans_it(string? typed, string clean)
        => Assert.Equal(clean, RpmBio.Clean(typed));

    [Fact]
    public void Only_a_different_text_is_a_change()
    {
        Assert.False(RpmBio.Differs("Hello\r", "Hello"));
        Assert.False(RpmBio.Differs("", null));
        Assert.False(RpmBio.Differs("One\rTwo", "One\nTwo"));
        Assert.True(RpmBio.Differs("Hello there", "Hello"));
        Assert.True(RpmBio.Differs("", "Hello"));
    }

    // ── report reasons ──

    [Fact]
    public void The_reasons_are_the_servers_words_in_the_dialogs_order()
    {
        Assert.Equal(
            ["spam", "harassment", "hate", "sexual", "violence", "impersonation", "selfharm", "other"],
            RpmReportReason.All);
        Assert.Equal("selfharm", RpmReportReason.SelfHarm);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData("   \r\n ", null)]
    [InlineData("  It is an advert  ", "It is an advert")]
    public void A_note_is_trimmed_and_left_out_when_empty(string? typed, string? sent)
        => Assert.Equal(sent, RpmReportReason.Note(typed));

    [Fact]
    public void A_note_is_cut_at_the_longest_the_server_takes()
        => Assert.Equal(RpmReportReason.LongestNote, RpmReportReason.Note(new string('n', 2500))!.Length);

    [Fact]
    public async Task A_post_report_carries_the_reason_and_the_note()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "reportId": "r1" }""");

        await Client(handler, "t").ReportPostAsync("o", "p", null, RpmReportReason.Spam, " Sells pills ");

        Assert.Equal("/reports", handler.Asked);
        Assert.Equal(
            """{"targetType":"post","ownerId":"o","postId":"p","targetId":"p","reason":"spam","note":"Sells pills"}""",
            handler.Sent);
    }

    [Fact]
    public async Task A_reply_report_without_a_note_leaves_the_note_out()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "reportId": "r1" }""");

        await Client(handler, "t").ReportPostAsync("o", "p", "r", RpmReportReason.Hate, "  ");

        Assert.Equal(
            """{"targetType":"reply","ownerId":"o","postId":"p","targetId":"r","reason":"hate"}""",
            handler.Sent);
    }

    [Fact]
    public async Task A_person_report_carries_the_reason_the_note_and_the_post()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "reportId": "r1" }""");

        await Client(handler, "t").ReportUserAsync("u9", RpmReportReason.Violence, "Threats", ownerId: "u9", postId: "p1");

        Assert.Equal(
            """{"targetType":"user","targetId":"u9","ownerId":"u9","postId":"p1","reason":"violence","note":"Threats"}""",
            handler.Sent);
    }

    [Fact]
    public async Task A_review_or_comment_report_carries_the_reason_and_the_note()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "reportId": "r1" }""");

        await Client(handler, "t").ReportAsync("comment", "a1", "c1", RpmReportReason.Sexual, "See the link");

        Assert.Equal(
            """{"targetType":"comment","albumId":"a1","targetId":"c1","reason":"sexual","note":"See the link"}""",
            handler.Sent);
    }

    [Fact]
    public async Task A_wall_report_carries_the_reason_and_leaves_an_empty_note_out()
    {
        var handler = new Answering(HttpStatusCode.OK, """{ "reportId": "r1" }""");

        await Client(handler, "t").ReportWallPostAsync("ar1", "e1", RpmReportReason.Other, "");

        Assert.Equal(
            """{"targetType":"wallpost","artistId":"ar1","targetId":"e1","reason":"other"}""",
            handler.Sent);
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
