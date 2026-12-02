using System.Net;
using System.Text;
using RPM.Core.Cloud;
using Xunit;

namespace RPM.Core.Tests;

/// <summary>Reading everyone's feed: the shapes the server sends, and the address the client asks.</summary>
public sealed class RpmCommunityFeedTests
{
    private const string Page =
        """
        {
          "items": [
            { "kind": "post", "createdAt": 1700000002000,
              "post": { "ownerId": "u1", "postId": "p1", "authorName": "Ann", "hasAvatar": true,
                        "body": "Hello", "song": { "artist": "Can", "title": "Vitamin C", "album": "Ege Bamyasi" },
                        "createdAt": 1700000002000, "ups": 3, "downs": 1, "score": 2, "myVote": 1,
                        "replyCount": 4, "authorDeleted": false, "authorSupporter": true } },
            { "kind": "review", "createdAt": 1700000001000,
              "review": { "albumId": "a1", "userId": "u2", "authorName": "Bo", "hasAvatar": false,
                          "rating": 9, "body": "Great", "createdAt": 1700000001000, "updatedAt": 1700000001000,
                          "ups": 0, "downs": 0, "score": 0, "myVote": 0,
                          "albumArtist": "Can", "albumTitle": "Tago Mago", "albumYear": 1971 } },
            { "kind": "poll", "createdAt": 1700000000500 },
            { "kind": "post", "createdAt": 1700000000000 }
          ],
          "next": 1700000000000
        }
        """;

    [Fact]
    public async Task A_page_keeps_posts_and_reviews_and_leaves_out_what_it_cannot_draw()
    {
        var handler = new Answering(Page);
        var client = Client(handler);

        var page = await client.GetFeedAsync(before: null, limit: 20);

        Assert.NotNull(page);
        Assert.Equal(1700000000000, page.Next);
        Assert.Equal(2, page.Known.Count);

        var post = page.Known[0].Post!;
        Assert.Equal("p1", post.PostId);
        Assert.True(post.AuthorSupporter);
        Assert.Equal("Vitamin C", post.Song?.Title);
        Assert.Equal(4, post.ReplyCount);

        var review = page.Known[1].Review!;
        Assert.Equal("Tago Mago", review.AlbumTitle);
        Assert.Equal(1971, review.AlbumYear);
        Assert.Equal(4.5, review.Stars);
        Assert.False(review.AuthorSupporter);

        Assert.Equal("/feed?limit=20", handler.Asked);
    }

    [Fact]
    public async Task The_next_page_is_asked_from_before_and_the_limit_is_capped()
    {
        var handler = new Answering("""{ "items": [] }""");
        var page = await Client(handler).GetFeedAsync(before: 1234, limit: 500);

        Assert.NotNull(page);
        Assert.Empty(page.Known);
        Assert.Null(page.Next);
        Assert.Equal($"/feed?limit={RpmCommunityClient.LongestFeedPage}&before=1234", handler.Asked);
    }

    [Fact]
    public async Task A_server_without_a_feed_answers_null()
    {
        var page = await Client(new Answering(null)).GetFeedAsync(before: null, limit: 20);
        Assert.Null(page);
    }

    [Fact]
    public async Task A_person_page_reads_the_profile_with_its_banner_counts_listening_and_badge()
    {
        var handler = new Answering(
            """
            { "userId": "u1", "displayName": "Ann", "hasAvatar": true, "avatarUpdatedAt": 5, "createdAt": 1700000000000,
              "supporter": true, "hasBanner": true, "bannerUpdatedAt": 9,
              "listening": { "artist": "Can", "title": "Vitamin C", "album": "Ege Bamyasi", "at": 1700000001000 },
              "counts": { "albums": 1610, "tracks": 23329, "updatedAt": 1 },
              "friendship": "self", "blocked": false, "bannerSource": "photo",
              "badges": ["first-spin", "rock"], "badge": "rock", "badgeColour": "#2563EB" }
            """);

        var person = await Client(handler).GetPersonAsync("u1");

        Assert.NotNull(person);
        Assert.Equal("/profiles/u1", handler.Asked);
        Assert.True(person.Supporter);
        Assert.Equal(1610, person.Counts?.Albums);
        Assert.Equal("Vitamin C", person.Listening?.Title);
        Assert.Equal("rock", person.Badge);
        Assert.Equal(["first-spin", "rock"], person.Badges);
        Assert.Equal("profiles/u1/banner?v=9", RpmCommunityClient.BannerPath("u1", person.BannerUpdatedAt));
    }

    [Fact]
    public async Task A_profile_without_the_page_fields_still_reads()
    {
        var person = await Client(new Answering(
            """{ "userId": "u1", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0 }"""))
            .GetPersonAsync("u1");

        Assert.NotNull(person);
        Assert.Null(person.Counts);
        Assert.Null(person.Listening);
        Assert.False(person.HasBanner);
    }

    [Fact]
    public async Task A_person_feed_is_asked_by_id_with_its_own_cap()
    {
        var handler = new Answering("""{ "items": [], "next": null }""");
        await Client(handler).GetPersonFeedAsync("a b", before: 77, limit: 100);

        Assert.Equal($"/profiles/a%20b/feed?limit={RpmCommunityClient.LongestPersonFeedPage}&before=77", handler.Asked);
    }

    [Fact]
    public void A_vote_answer_moves_the_counts_onto_the_feed_review()
    {
        var shown = new RpmFeedReview("a1", "u2", "Bo", false, 9, "Great", 1, 1, 0, 0, 0, 0,
            AlbumTitle: "Tago Mago");
        var answer = new RpmReview("a1", "u2", "Bo", false, 9, "Great", 1, 1, 1, 0, 1, 1);

        var changed = shown.With(answer);

        Assert.Equal(1, changed.Ups);
        Assert.Equal(1, changed.MyVote);
        Assert.Equal("Tago Mago", changed.AlbumTitle);
    }

    // ── the profile page's tabs ──

    private const string PostFields =
        """
        "authorName": "Ann", "hasAvatar": false, "createdAt": 5, "ups": 0, "downs": 0, "score": 0,
        "myVote": 0, "replyCount": 0
        """;

    [Fact]
    public async Task A_recommendation_is_kept_and_a_kind_this_build_cannot_draw_is_left_out()
    {
        var handler = new Answering(
            $$"""
            { "items": [
              { "kind": "recommendation", "createdAt": 5,
                "post": { "ownerId": "u", "postId": "r1", "body": "", {{PostFields}},
                          "recommend": { "kind": "album", "album": { "artist": "Can", "title": "Tago Mago", "year": 1971, "albumKey": "k" } } } },
              { "kind": "recommendation", "createdAt": 4,
                "post": { "ownerId": "u", "postId": "r2", "body": "Listen", {{PostFields}},
                          "recommend": { "kind": "playlist", "playlist": { "ownerId": "u", "playlistId": "p", "name": "Mix", "trackCount": 3 } } } },
              { "kind": "recommendation", "createdAt": 3,
                "post": { "ownerId": "u", "postId": "r3", "body": "", {{PostFields}},
                          "recommend": { "kind": "hologram" } } },
              { "kind": "recommendation", "createdAt": 2,
                "post": { "ownerId": "u", "postId": "r4", "body": "", {{PostFields}},
                          "recommend": { "kind": "station", "station": { "uuid": "s", "name": "FIP", "streamUrl": "http://fip",
                          "homepage": null, "favicon": "http://fip/logo.png", "country": "France", "countryCode": "FR",
                          "language": null, "tags": [], "codec": "MP3", "bitrateKbps": 128, "isHls": false } } } },
              { "kind": "recommendation", "createdAt": 1,
                "post": { "ownerId": "u", "postId": "r5", "body": "no attachment", {{PostFields}} } }
            ], "next": null }
            """);

        var page = await Client(handler).GetPersonFeedAsync("u", null, 20);

        Assert.NotNull(page);
        Assert.Equal(["r1", "r4"], page.Known.Select(i => i.Post!.PostId));
        Assert.Equal("Tago Mago", page.Known[0].Post!.Recommend!.Album!.Title);
        Assert.Equal(1971, page.Known[0].Post!.Recommend!.Album!.Year);
        Assert.Equal("http://fip", page.Known[1].Post!.Recommend!.Station!.StreamUrl);
    }

    [Fact]
    public async Task A_person_feed_names_the_tab_it_shows_and_leaves_all_out()
    {
        var handler = new Answering("""{ "items": [] }""");
        var client = Client(handler);

        await client.GetPersonFeedAsync("u", before: 9, limit: 20, show: RpmFeedShow.Reviews);
        Assert.Equal("/profiles/u/feed?limit=20&before=9&show=reviews", handler.Asked);

        await client.GetPersonFeedAsync("u", before: null, limit: 20, show: RpmFeedShow.Recommendations);
        Assert.Equal("/profiles/u/feed?limit=20&show=recommendations", handler.Asked);

        await client.GetPersonFeedAsync("u", before: null, limit: 20, show: RpmFeedShow.All);
        Assert.Equal("/profiles/u/feed?limit=20", handler.Asked);
    }

    [Fact]
    public void A_server_that_ignores_show_is_filtered_and_ends_the_recommendations()
    {
        var post = new RpmPost("u", "p", "Ann", false, "Hi", null, 3, 0, 0, 0, 0, 0);
        var review = new RpmFeedReview("a", "u", "Ann", false, 8, "Good", 2, 2, 0, 0, 0, 0);
        var mixed = new RpmFeedPage(
            [new RpmFeedItem("post", 3, post), new RpmFeedItem("review", 2, Review: review)], Next: 2);

        var reviews = mixed.Only(RpmFeedItem.ReviewKind);
        Assert.Single(reviews.Known);
        Assert.Equal(2, reviews.Next);

        var recommendations = mixed.Only(RpmFeedItem.RecommendationKind, endWhenMixed: true);
        Assert.Empty(recommendations.Known);
        Assert.Null(recommendations.Next);

        var only = new RpmFeedPage([RpmFeedItem.Of(post with { Recommend = RpmRecommend.Of(new RpmSong("Can", "Halleluwah", "Tago Mago")) })], Next: 1);
        Assert.Equal(1, only.Only(RpmFeedItem.RecommendationKind, endWhenMixed: true).Next);
        Assert.Equal(RpmFeedItem.RecommendationKind, only.Known[0].Kind);
    }

    [Fact]
    public async Task A_recommendation_is_sent_with_its_note_and_no_song()
    {
        var handler = new Answering(
            $$"""
            { "ownerId": "u", "postId": "p", "body": "", {{PostFields}},
              "recommend": { "kind": "song", "song": { "artist": "Can", "title": "Halleluwah", "album": "Tago Mago" } } }
            """);

        var post = await Client(handler, "t").CreatePostAsync("", null, check: true,
            recommend: RpmRecommend.Of(new RpmSong("Can", "Halleluwah", "Tago Mago")));

        Assert.Equal("/profile/posts", handler.Asked);
        Assert.Contains("\"recommend\":{\"kind\":\"song\",\"song\":{\"artist\":\"Can\"", handler.Sent, StringComparison.Ordinal);
        Assert.DoesNotContain("\"album\":null", handler.Sent, StringComparison.Ordinal);
        Assert.DoesNotContain("\"station\"", handler.Sent, StringComparison.Ordinal);
        Assert.Contains("\"check\":true", handler.Sent, StringComparison.Ordinal);
        Assert.Equal("Halleluwah", post.Recommend?.Song?.Title);
    }

    [Fact]
    public async Task A_plain_post_sends_no_recommendation()
    {
        var handler = new Answering($$"""{ "ownerId": "u", "postId": "p", "body": "Hi", {{PostFields}} }""");
        var post = await Client(handler, "t").CreatePostAsync("Hi", null);

        Assert.DoesNotContain("recommend", handler.Sent, StringComparison.Ordinal);
        Assert.Null(post.Recommend);
    }

    [Fact]
    public async Task A_person_replies_read_with_their_posts_and_leave_out_deleted_ones()
    {
        var handler = new Answering(
            $$"""
            { "items": [
              { "ownerId": "o", "reply": { "postId": "p", "replyId": "r1", "parentId": "q", "userId": "u", "authorName": "Ann",
                  "hasAvatar": false, "body": "Agreed", "createdAt": 9, "ups": 2, "downs": 0, "score": 2, "myVote": 1 },
                "post": { "ownerId": "o", "postId": "p", "body": "New record", {{PostFields}} },
                "parent": { "userId": "b", "authorName": "Bo", "authorDeleted": false } },
              { "ownerId": "o", "reply": { "postId": "p", "replyId": "r2", "parentId": "p", "userId": "u", "authorName": "Ann",
                  "hasAvatar": false, "body": "", "createdAt": 8, "ups": 0, "downs": 0, "score": 0, "myVote": 0, "deleted": true },
                "post": { "ownerId": "o", "postId": "p", "body": "New record", {{PostFields}} } },
              { "ownerId": "o", "reply": { "postId": "p", "replyId": "r3", "parentId": "p", "userId": "u", "authorName": "Ann",
                  "hasAvatar": false, "body": "Yes", "createdAt": 7, "ups": 0, "downs": 0, "score": 0, "myVote": 0 },
                "post": { "ownerId": "o", "postId": "p", "body": "New record", {{PostFields}} } }
            ], "next": 7 }
            """);

        var page = await Client(handler).GetPersonRepliesAsync("a b", before: 10);

        Assert.NotNull(page);
        Assert.Equal("/profiles/a%20b/replies?limit=20&before=10", handler.Asked);
        Assert.Equal(7, page.Next);
        Assert.Equal(["r1", "r3"], page.Known.Select(i => i.Reply!.ReplyId));
        Assert.Equal("Bo", page.Known[0].AnswersName);
        Assert.Equal("Ann", page.Known[1].AnswersName);
        Assert.Equal(1, page.Known[0].Reply!.MyVote);
    }

    [Fact]
    public async Task A_server_without_the_tab_routes_answers_null()
    {
        var client = Client(new Answering(null));

        Assert.Null(await client.GetPersonRepliesAsync("u", null));
        Assert.Null(await client.GetPersonFavoritesAsync("u"));
        Assert.Null(await client.GetPersonFavoriteSongsAsync("u", null));
    }

    [Fact]
    public async Task Favourites_read_in_three_sections()
    {
        var handler = new Answering(
            """
            { "shown": true,
              "songs": { "items": [ { "artist": "Can", "title": "Halleluwah", "album": "Tago Mago", "addedAt": 3 } ], "next": 3 },
              "albums": { "items": [ { "artist": "Can", "title": "Ege Bamyasi", "year": 1972, "albumKey": "k", "addedAt": 2 } ], "next": null },
              "stations": { "items": [ { "station": { "uuid": "s", "name": "FIP", "streamUrl": "http://fip", "homepage": null,
                 "favicon": null, "country": "France", "countryCode": "FR", "language": null, "tags": null, "codec": null,
                 "bitrateKbps": 0, "isHls": false }, "addedAt": 1 } ], "next": null } }
            """);
        var client = Client(handler);

        var favorites = await client.GetPersonFavoritesAsync("u");

        Assert.NotNull(favorites);
        Assert.Equal("/profiles/u/favorites", handler.Asked);
        Assert.True(favorites.Shown);
        Assert.False(favorites.Empty);
        Assert.Equal(3, favorites.Songs?.Next);
        Assert.Equal(1972, favorites.Albums?.Items?[0].Year);
        Assert.Equal("FIP", favorites.Stations?.Items?[0].Station?.ToStation()?.Name);

        await client.GetPersonFavoriteSongsAsync("u", before: 3, limit: 500);
        Assert.Equal($"/profiles/u/favorites/songs?limit={RpmCommunityClient.LongestFavoritesPage}&before=3", handler.Asked);
    }

    [Fact]
    public async Task Hidden_favourites_read_as_not_shown()
    {
        var favorites = await Client(new Answering("""{ "shown": false }""")).GetPersonFavoritesAsync("u");

        Assert.NotNull(favorites);
        Assert.False(favorites.Shown);
        Assert.True(favorites.Empty);
    }

    [Fact]
    public async Task Favourite_changes_and_the_switch_are_sent()
    {
        var handler = new Answering("""{ "stored": 2 }""");
        var client = Client(handler, "t");

        var stored = await client.SendFavoritesAsync(
        [
            new RpmFavoriteChange(RpmFavoriteChange.SongKind, true, 10, 9, "Can", "Halleluwah", "Tago Mago"),
            new RpmFavoriteChange(RpmFavoriteChange.AlbumKind, false, 11, 0, "Can", "Ege Bamyasi", Year: 1972),
        ]);

        Assert.Equal(2, stored);
        Assert.Equal("PUT", handler.Method);
        Assert.Equal("/profile/favorites", handler.Asked);
        Assert.Contains("\"items\":[{\"kind\":\"song\",\"on\":true,\"changedAt\":10,\"addedAt\":9", handler.Sent, StringComparison.Ordinal);
        Assert.DoesNotContain("albumId", handler.Sent, StringComparison.Ordinal);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => client.SendFavoritesAsync(
            [.. Enumerable.Range(0, RpmCommunityClient.LongestFavoritesSend + 1)
                .Select(i => new RpmFavoriteChange(RpmFavoriteChange.SongKind, true, i, i, "A", $"T{i}"))]));

        var profile = new Answering(
            """{ "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0, "sharesFavorites": true, "favoritesSince": 77 }""");
        var own = await Client(profile, "t").SetSharesFavoritesAsync(true);
        Assert.Equal("/profile/favorites-sharing", profile.Asked);
        Assert.Contains("\"sharesFavorites\":true", profile.Sent, StringComparison.Ordinal);
        Assert.Equal(77, own?.FavoritesSince);
    }

    [Fact]
    public void A_song_key_folds_case_and_space_as_the_album_key_does()
    {
        var key = AlbumArt.SongKeyFor(" Can ", "HALLELUWAH", "tago mago");

        Assert.Equal(key, AlbumArt.SongKeyFor("can", "Halleluwah", "Tago Mago"));
        Assert.Equal(32, key.Length);
        Assert.NotEqual(key, AlbumArt.SongKeyFor("can", "Halleluwah", ""));
        Assert.Equal(
            new RpmFavoriteChange(RpmFavoriteChange.SongKind, true, 1, 1, "Can", "Halleluwah", "Tago Mago").Key,
            new RpmFavoriteChange(RpmFavoriteChange.SongKind, false, 2, 1, "CAN", "halleluwah", "TAGO MAGO").Key);
    }

    private static RpmCommunityClient Client(HttpMessageHandler handler, string? token = null) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") },
            _ => Task.FromResult(token));

    private static RpmReply Reply(string id, string parent) =>
        new("p", id, parent, "u", "Ann", false, id, 0, 0, 0, 0, 0);

    [Fact]
    public void A_reply_tree_puts_each_reply_under_its_parent_and_keeps_orphans()
    {
        // b answers a; c answers the post; d answers a reply that is not in the list.
        var tree = new RpmReplyTree("p", [Reply("a", "p"), Reply("b", "a"), Reply("c", "p"), Reply("d", "gone")]);

        Assert.Equal(["a:0", "b:1", "c:0", "d:0"], tree.Lines.Select(l => $"{l.Reply.ReplyId}:{l.Depth}"));
    }

    [Fact]
    public async Task A_post_is_sent_with_its_song()
    {
        var handler = new Answering(
            """
            { "ownerId": "u", "postId": "p", "authorName": "Ann", "hasAvatar": false, "body": "Hi", "createdAt": 1,
            "ups": 0, "downs": 0, "score": 0, "myVote": 0, "replyCount": 0 }
            """);
        var post = await Client(handler, "t").CreatePostAsync("Hi", new RpmSong("Can", "Vitamin C", "Ege Bamyasi"));

        Assert.Equal("p", post.PostId);
        Assert.Equal("POST", handler.Method);
        Assert.Equal("/profile/posts", handler.Asked);
        Assert.Contains("\"body\":\"Hi\"", handler.Sent, StringComparison.Ordinal);
        Assert.Contains("\"song\":{\"artist\":\"Can\"", handler.Sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_reply_names_its_parent_and_a_report_names_the_post()
    {
        var handler = new Answering(
            """
            { "postId": "p", "replyId": "r", "parentId": "q", "userId": "u", "authorName": "Ann", "hasAvatar": false,
            "body": "Yes", "createdAt": 1, "ups": 0, "downs": 0, "score": 0, "myVote": 0 }
            """);
        var client = Client(handler, "t");

        var reply = await client.ReplyAsync("o w", "p", "q", "Yes");
        Assert.Equal("r", reply.ReplyId);
        Assert.Equal("/profiles/o%20w/posts/p/replies", handler.Asked);
        Assert.Contains("\"parentId\":\"q\"", handler.Sent, StringComparison.Ordinal);

        await client.ReportPostAsync("o", "p", "r", "spam");
        Assert.Equal("/reports", handler.Asked);
        Assert.Contains("\"targetType\":\"reply\"", handler.Sent, StringComparison.Ordinal);
        Assert.Contains("\"ownerId\":\"o\"", handler.Sent, StringComparison.Ordinal);
        Assert.Contains("\"targetId\":\"r\"", handler.Sent, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_notice_page_keeps_the_kinds_it_knows()
    {
        var handler = new Answering(
            """
            { "items": [
            { "id": "1", "kind": "reply", "fromUserId": "u", "fromName": "Ann", "fromHasAvatar": true, "postId": "p" },
            { "id": "2", "kind": "poke", "fromUserId": "u", "fromName": "Ann", "fromHasAvatar": true },
            { "id": "3", "kind": "badge", "fromUserId": "me", "fromName": "Me", "fromHasAvatar": false, "badgeId": "rock" } ],
            "unread": 2, "next": "3" }
            """);
        var page = await Client(handler, "t").GetNoticesAsync(null);

        Assert.Equal(2, page.Unread);
        Assert.Equal("3", page.Next);
        Assert.Equal(["1", "3"], page.Items!.Where(n => n.Known).Select(n => n.Id));
        Assert.Equal("rock", page.Items![2].BadgeId);
    }

    [Fact]
    public void Badges_follow_the_phones_rules()
    {
        var genres = new Dictionary<string, int>
        {
            ["Rock"] = 300, ["Indie"] = 20, ["Jazz"] = 24, ["Hip-Hop / Rap"] = 5, ["Electronic / Dance"] = 5,
            ["Pop"] = 5, ["Soul"] = 5, ["Folk"] = 5, ["Blues"] = 5, ["Reggae"] = 5, ["Latin"] = 5,
            ["Other"] = 400,
        };
        var unlocked = RpmProfileBadges.Unlocked(albums: 1200, tracks: 12_000, genres);

        // Sizes up to a thousand albums, ten thousand tracks, rock by its share, jazz not (24 is under 25),
        // and ten shelves of five or more for the range badge; "Other" is not a genre.
        Assert.Equal(
            ["first-spin", "crate-digger", "record-collector", "music-connoisseur", "ten-thousand", "rock", "genre-hopper"],
            unlocked);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("color:#2A0A5E", "color:#2A0A5E")]
    [InlineData("color:#2a0a5e", "color:#2A0A5E")]
    [InlineData("backdrop:vinyl", "backdrop:vinyl")]
    [InlineData("color:nope", "")]
    [InlineData("paint", "")]
    public void A_page_ground_reads_back_as_it_is_stored(string wire, string stored)
        => Assert.Equal(stored, RpmPageGround.Of(wire).Wire);

    [Fact]
    public async Task Badges_are_sent_with_the_unlocked_ids()
    {
        var handler = new Answering("""{ "userId": "u", "displayName": "Ann", "hasAvatar": false, "avatarUpdatedAt": 0, "createdAt": 0 }""");
        await Client(handler, "t").SetBadgesAsync(["first-spin", "rock"], "rock", "#2563EB");

        Assert.Equal("PUT", handler.Method);
        Assert.Contains("\"unlocked\":[\"first-spin\",\"rock\"]", handler.Sent, StringComparison.Ordinal);
        Assert.Contains("\"badge\":\"rock\"", handler.Sent, StringComparison.Ordinal);
    }

    /// <summary>Answers every request with <paramref name="json"/>, or 404 when it is null, and notes the
    /// address asked.</summary>
    private sealed class Answering(string? json) : HttpMessageHandler
    {
        public string? Asked { get; private set; }

        public string? Method { get; private set; }

        public string? Sent { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Asked = request.RequestUri?.PathAndQuery;
            Method = request.Method.Method;
            Sent = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return json is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
        }
    }
}
