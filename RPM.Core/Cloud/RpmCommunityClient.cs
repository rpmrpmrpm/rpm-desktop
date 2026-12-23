using System.Net;
using System.Text.Json.Serialization.Metadata;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace RPM.Core.Cloud;

/// <summary>The server refused the write and said why. The message is meant to be shown.</summary>
public sealed class RpmCommunityRejectedException(string message) : Exception(message);

/// <summary>RPM's entry for an album: its id, and what the community has said about it.</summary>
public sealed record RpmAlbum(
    [property: JsonPropertyName("albumId")] string AlbumId,
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("year")] int Year,
    [property: JsonPropertyName("catno")] string? Catno,
    [property: JsonPropertyName("discogsReleaseId")] string? DiscogsReleaseId,
    [property: JsonPropertyName("reviewCount")] int ReviewCount,
    [property: JsonPropertyName("commentCount")] int CommentCount,
    [property: JsonPropertyName("averageRating")] double AverageRating,
    [property: JsonPropertyName("ratingCount")] int RatingCount,
    [property: JsonPropertyName("musicBrainzReleaseId")] string? MusicBrainzReleaseId = null,
    [property: JsonPropertyName("barcode")] string? Barcode = null,
    [property: JsonPropertyName("groupId")] string? GroupId = null)
{
    /// <summary>Whether RPM knows which pressing this is, not only which album. An entry matched only on
    /// artist, title and year is on the right album, but it says nothing about the exact record. The
    /// album page's link control exists to fix this.</summary>
    public bool IsLinkedToPressing =>
        !string.IsNullOrEmpty(DiscogsReleaseId) ||
        !string.IsNullOrEmpty(MusicBrainzReleaseId) ||
        !string.IsNullOrEmpty(Barcode) ||
        !string.IsNullOrEmpty(Catno);
}

/// <summary>
/// How often RPM's listeners have played one song of a record.
/// </summary>
/// <param name="Title">The song as somebody's tags spell it. This is the first spelling that the server
/// was sent. Songs are matched to the shelf's own lines by name.</param>
/// <param name="Plays">Everybody's plays added up. This is not one listener's count, and it cannot be
/// known per person. The server keeps one counter per song, with no user, no time and no order
/// attached.</param>
public sealed record RpmTrackPlays(
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("plays")] long Plays);

/// <summary>One catalogue's name for a pressing, as the album page lists them.</summary>
/// <param name="Namespace">"discogs", "musicbrainz", "barcode", "catno" or "discid".</param>
public sealed record RpmAlbumAlias(
    [property: JsonPropertyName("namespace")] string Namespace,
    [property: JsonPropertyName("value")] string Value,
    [property: JsonPropertyName("createdAt")] long CreatedAt);

/// <param name="Rating">Halves of a star, doubled: 1 to 10. Divide by two to draw it.</param>
/// <param name="MyVote">1, -1 or 0: how the signed-in reader voted. Always 0 when signed out.</param>
/// <param name="AuthorDeleted">The author's account was deleted. The name is empty, and the app draws
/// "Deleted user" instead. This is false when the server is older than account deletion.</param>
public sealed record RpmReview(
    [property: JsonPropertyName("albumId")] string AlbumId,
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("authorName")] string AuthorName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar,
    [property: JsonPropertyName("rating")] int Rating,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    [property: JsonPropertyName("updatedAt")] long UpdatedAt,
    [property: JsonPropertyName("ups")] int Ups,
    [property: JsonPropertyName("downs")] int Downs,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("myVote")] int MyVote,
    [property: JsonPropertyName("authorDeleted")] bool AuthorDeleted = false)
{
    /// <summary>The rating as stars, halves included.</summary>
    public double Stars => Rating / 2d;

    public DateTimeOffset Written => DateTimeOffset.FromUnixTimeMilliseconds(CreatedAt);
}

public sealed record RpmReviewPage(
    [property: JsonPropertyName("items")] IReadOnlyList<RpmReview> Items,
    [property: JsonPropertyName("page")] int Page,
    [property: JsonPropertyName("pageSize")] int PageSize,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("sort")] string Sort)
{
    /// <summary>How many pages the tabs should offer. At least one, so an album with no reviews
    /// still has a page to be on.</summary>
    public int PageCount => PageSize <= 0 ? 1 : Math.Max(1, (Total + PageSize - 1) / PageSize);
}

/// <param name="AuthorDeleted">As on <see cref="RpmReview"/>.</param>
public sealed record RpmComment(
    [property: JsonPropertyName("albumId")] string AlbumId,
    [property: JsonPropertyName("commentId")] string CommentId,
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("authorName")] string AuthorName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    [property: JsonPropertyName("authorDeleted")] bool AuthorDeleted = false)
{
    public DateTimeOffset Written => DateTimeOffset.FromUnixTimeMilliseconds(CreatedAt);
}

/// <summary>RPM's entry for an artist: the id of their wall, and the name that RPM uses for them.</summary>
/// <param name="MusicBrainzArtistId">Their MusicBrainz id, once someone has given RPM one. It is null
/// until then, which is the usual state.</param>
public sealed record RpmArtist(
    [property: JsonPropertyName("artistId")] string ArtistId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    [property: JsonPropertyName("musicBrainzArtistId")] string? MusicBrainzArtistId = null);

/// <summary>
/// One line on an artist's wall: something a listener wrote, or something the server wrote when a
/// listener reviewed or rated one of that artist's records.
/// </summary>
/// <param name="Kind">"post" or "review". Read through <see cref="IsPost"/> rather than compared
/// here, so an unknown kind from a newer server reads as neither rather than as a post.</param>
/// <param name="Body">What was written, on a post. Empty on a review line.</param>
/// <param name="Rating">Halves of a star, doubled: 1 to 10. Zero on a post.</param>
/// <param name="HasBody">Whether the review that this line stands for has written text. This is the
/// difference between "rated" and "wrote a review".</param>
/// <param name="AuthorDeleted">As on <see cref="RpmReview"/>.</param>
public sealed record RpmWallEntry(
    [property: JsonPropertyName("artistId")] string ArtistId,
    [property: JsonPropertyName("entryId")] string EntryId,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("authorName")] string AuthorName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    [property: JsonPropertyName("albumId")] string? AlbumId = null,
    [property: JsonPropertyName("albumTitle")] string? AlbumTitle = null,
    [property: JsonPropertyName("rating")] int Rating = 0,
    [property: JsonPropertyName("hasBody")] bool HasBody = false,
    [property: JsonPropertyName("authorDeleted")] bool AuthorDeleted = false)
{
    public const string PostKind = "post";
    public const string ReviewKind = "review";

    public bool IsPost => string.Equals(Kind, PostKind, StringComparison.OrdinalIgnoreCase);

    public bool IsReview => string.Equals(Kind, ReviewKind, StringComparison.OrdinalIgnoreCase);

    /// <summary>The rating as stars, halves included. Zero on a post.</summary>
    public double Stars => Rating / 2d;

    public DateTimeOffset Written => DateTimeOffset.FromUnixTimeMilliseconds(CreatedAt);
}

public sealed record RpmProfile(
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar,
    [property: JsonPropertyName("avatarUpdatedAt")] long AvatarUpdatedAt,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    /// <summary>Whether this person supports rpm. It decides the mark beside their name. The default is
    /// false, so a server that does not send this field reports nobody as a supporter, rather than
    /// failing to parse.</summary>
    [property: JsonPropertyName("supporter")] bool Supporter = false,
    /// <summary>The @username, lower case, without the "@". Empty or null until it is chosen; it never
    /// changes after that. See <see cref="RpmUsername"/>.</summary>
    [property: JsonPropertyName("username")] string? Username = null,
    /// <summary>When the display name was last changed, in Unix ms; 0 when it never was. Only the
    /// reader's own profile (<c>GET profile</c>) carries it.</summary>
    [property: JsonPropertyName("displayNameChangedAt")] long DisplayNameChangedAt = 0,
    /// <summary>One of rpm's developers. Only the admin site makes somebody one.</summary>
    [property: JsonPropertyName("developer")] bool Developer = false,
    /// <summary>The person's description, as the server keeps it (<see cref="RpmBio"/>). Empty or null
    /// when they wrote none.</summary>
    [property: JsonPropertyName("bio")] string? Bio = null)
{
    /// <summary>When the display name may be changed again, in Unix ms; 0 when it may be changed now.</summary>
    public long NameNextChangeAt => RpmDisplayName.NextChangeAt(DisplayNameChangedAt);
}

/// <summary>A song attached to a post: what the author was playing when they wrote it.</summary>
public sealed record RpmSong(
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("album")] string Album,
    [property: JsonPropertyName("albumId")] string? AlbumId = null);

/// <summary>A post on a person's profile page. The author is always the page's owner.</summary>
/// <param name="MyVote">1, -1 or 0: how the signed-in reader voted. Always 0 when signed out.</param>
/// <param name="AuthorDeleted">As on <see cref="RpmReview"/>.</param>
/// <param name="AuthorSupporter">The author supports rpm. The app draws the name in gold.</param>
/// <param name="AuthorDeveloper">The author is one of rpm's developers. The app draws the name in the
/// developers' colour, with their mark.</param>
public sealed record RpmPost(
    [property: JsonPropertyName("ownerId")] string OwnerId,
    [property: JsonPropertyName("postId")] string PostId,
    [property: JsonPropertyName("authorName")] string AuthorName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("song")] RpmSong? Song,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    [property: JsonPropertyName("ups")] int Ups,
    [property: JsonPropertyName("downs")] int Downs,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("myVote")] int MyVote,
    [property: JsonPropertyName("replyCount")] int ReplyCount,
    [property: JsonPropertyName("authorDeleted")] bool AuthorDeleted = false,
    [property: JsonPropertyName("authorSupporter")] bool AuthorSupporter = false,
    [property: JsonPropertyName("authorDeveloper")] bool AuthorDeveloper = false,
    [property: JsonPropertyName("recommend")] RpmRecommend? Recommend = null);

/// <summary>An album a recommendation names.</summary>
/// <param name="Artist">The album artist.</param>
/// <param name="Year">0 when not known.</param>
/// <param name="AlbumId">The community's id for the album (<see cref="RpmAlbum.AlbumId"/>), when the app
/// already knew it; left out otherwise.</param>
/// <param name="AlbumKey">Set by the server (<see cref="AlbumArt.KeyFor"/>); what an app sends is
/// replaced, so it sends none.</param>
public sealed record RpmAlbumRef(
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("year")] int Year = 0,
    [property: JsonPropertyName("albumId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AlbumId = null,
    [property: JsonPropertyName("albumKey"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AlbumKey = null);

/// <summary>A playlist a recommendation names. In the contract and refused by the server for now, so no
/// app sends one and a card of this kind is not drawn.</summary>
public sealed record RpmPlaylistRef(
    [property: JsonPropertyName("ownerId")] string OwnerId,
    [property: JsonPropertyName("playlistId")] string PlaylistId,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("trackCount")] int TrackCount = 0);

/// <summary>
/// What a recommendation post recommends: a song, an album or a radio station, as <see cref="Kind"/> says.
/// Only the field of that kind is set. A kind this build does not know (a playlist, while those are
/// closed, or anything newer) is not drawn at all (<see cref="Drawable"/>): the feeds leave the whole post
/// out, as they leave out every kind they do not know.
/// </summary>
public sealed record RpmRecommend(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("song"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RpmSong? Song = null,
    [property: JsonPropertyName("album"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RpmAlbumRef? Album = null,
    [property: JsonPropertyName("station"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CloudListenedStation? Station = null,
    [property: JsonPropertyName("playlist"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RpmPlaylistRef? Playlist = null)
{
    public const string SongKind = "song";
    public const string AlbumKind = "album";
    public const string StationKind = "station";

    /// <summary>In the contract; the server refuses it while playlists cannot be shared, and this build
    /// draws none.</summary>
    public const string PlaylistKind = "playlist";

    public static RpmRecommend Of(RpmSong song) => new(SongKind, Song: song);

    public static RpmRecommend Of(RpmAlbumRef album) => new(AlbumKind, Album: album);

    public static RpmRecommend Of(CloudListenedStation station) => new(StationKind, Station: station);

    /// <summary>Whether this build can draw it: a song, album or station with the field of its kind set and
    /// named. A playlist, or a kind from a newer server, is not.</summary>
    [JsonIgnore]
    public bool Drawable => Kind switch
    {
        SongKind => Song is { Title.Length: > 0 },
        AlbumKind => Album is { Title.Length: > 0 },
        StationKind => Station is { Name.Length: > 0 },
        _ => false,
    };
}

/// <summary>What a person's page feed shows: the <c>show</c> of <see cref="RpmCommunityClient.GetPersonFeedAsync"/>.
/// A server older than the profile tabs ignores it and answers everything, so a reader filters the answer
/// too (<see cref="RpmFeedPage.Only"/>).</summary>
public static class RpmFeedShow
{
    public const string All = "all";
    public const string Reviews = "reviews";
    public const string Recommendations = "recommendations";
}

/// <summary>A review as a feed carries it: the review's own fields and the album's, in one object.</summary>
/// <param name="Rating">Halves of a star, doubled: 1 to 10. Zero when the review has no rating.</param>
/// <param name="AuthorDeveloper">As on <see cref="RpmPost"/>.</param>
public sealed record RpmFeedReview(
    [property: JsonPropertyName("albumId")] string AlbumId,
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("authorName")] string AuthorName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar,
    [property: JsonPropertyName("rating")] int Rating,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    [property: JsonPropertyName("updatedAt")] long UpdatedAt,
    [property: JsonPropertyName("ups")] int Ups,
    [property: JsonPropertyName("downs")] int Downs,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("myVote")] int MyVote,
    [property: JsonPropertyName("authorDeleted")] bool AuthorDeleted = false,
    [property: JsonPropertyName("albumArtist")] string AlbumArtist = "",
    [property: JsonPropertyName("albumTitle")] string AlbumTitle = "",
    [property: JsonPropertyName("albumYear")] int AlbumYear = 0,
    [property: JsonPropertyName("authorSupporter")] bool AuthorSupporter = false,
    [property: JsonPropertyName("authorDeveloper")] bool AuthorDeveloper = false)
{
    /// <summary>The rating as stars, halves included.</summary>
    public double Stars => Rating / 2d;

    /// <summary>The same entry with the counts and the reader's vote from a vote's answer.</summary>
    public RpmFeedReview With(RpmReview changed) =>
        this with { Ups = changed.Ups, Downs = changed.Downs, Score = changed.Score, MyVote = changed.MyVote };
}

/// <summary>One entry of a feed: a post, a recommendation or a review, as <see cref="Kind"/> says.</summary>
/// <param name="Kind">"post", "recommendation" or "review". Read through <see cref="RpmFeedPage.Known"/>, so
/// an entry of a kind this build does not know is left out rather than drawn wrongly.</param>
/// <param name="Post">Set on a post and on a recommendation (a post with <see cref="RpmPost.Recommend"/>).</param>
public sealed record RpmFeedItem(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    [property: JsonPropertyName("post")] RpmPost? Post = null,
    [property: JsonPropertyName("review")] RpmFeedReview? Review = null)
{
    public const string PostKind = "post";
    public const string ReviewKind = "review";
    public const string RecommendationKind = "recommendation";

    /// <summary>The entry for a post this reader just wrote: a recommendation when it carries one.</summary>
    public static RpmFeedItem Of(RpmPost post) =>
        new(post.Recommend is null ? PostKind : RecommendationKind, post.CreatedAt, post);

    public bool Is(string kind) => string.Equals(Kind, kind, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether this build can draw the entry. A post may carry a recommendation, and is then drawn
    /// only when the recommendation is of a kind this build knows (<see cref="RpmRecommend.Drawable"/>).</summary>
    [JsonIgnore]
    public bool Drawable =>
        (Is(PostKind) && Post is not null && (Post.Recommend is null || Post.Recommend.Drawable)) ||
        (Is(RecommendationKind) && Post?.Recommend is { Drawable: true }) ||
        (Is(ReviewKind) && Review is not null);
}

/// <summary>A page of a feed, newest first.</summary>
/// <param name="Next">The <c>before</c> for the next page; null at the end. A page can be empty while this
/// is set, when every entry on it was by a person the reader blocked. The reader keeps paging.</param>
public sealed record RpmFeedPage(
    [property: JsonPropertyName("items")] IReadOnlyList<RpmFeedItem>? Items,
    [property: JsonPropertyName("next")] long? Next = null)
{
    /// <summary>The entries this build can draw, in order: posts, recommendations whose kind it knows, and
    /// reviews. Any other kind is left out.</summary>
    public IReadOnlyList<RpmFeedItem> Known => (Items ?? []).Where(i => i.Drawable).ToList();

    /// <summary>
    /// The page with only the entries of one kind, for a profile tab. A server older than the tabs ignores
    /// <c>show</c> and answers the person's whole feed; filtered here, the tab still shows only its own
    /// kind, and paging goes on through the whole feed.
    /// </summary>
    /// <param name="endWhenMixed">End the paging when the answer held other kinds: the server did not
    /// understand <c>show</c>. For recommendations, which such a server cannot hold, so no later page has
    /// one.</param>
    public RpmFeedPage Only(string kind, bool endWhenMixed = false)
    {
        var all = Items ?? [];
        var mine = all.Where(i => i.Is(kind)).ToList();
        return new RpmFeedPage(mine, endWhenMixed && mine.Count < all.Count ? null : Next);
    }
}

/// <summary>What a person is playing now, and since when (Unix milliseconds).</summary>
public sealed record RpmListening(
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("album")] string Album,
    [property: JsonPropertyName("albumId")] string? AlbumId = null,
    [property: JsonPropertyName("at")] long At = 0);

/// <summary>The size of a person's collection, as their app last reported it.</summary>
public sealed record RpmCollectionCounts(
    [property: JsonPropertyName("albums")] int Albums,
    [property: JsonPropertyName("tracks")] int Tracks,
    [property: JsonPropertyName("updatedAt")] long UpdatedAt = 0);

/// <summary>A person's profile as their page reads it, from <c>profiles/{userId}</c>. It is a larger answer
/// than <see cref="RpmProfile"/>, which the review rows read from the same route.</summary>
/// <param name="Listening">Null when nothing plays, when it is old, or when the person turned sharing off.</param>
/// <param name="Friendship">"self", "none", "requested", "incoming" or "friends", as the reader sees it.</param>
/// <param name="BannerSource">"photo" (the uploaded banner; also what an empty value means) or "listening"
/// (the photo of the artist in <see cref="Listening"/>).</param>
/// <param name="Badge">The badge shown under the name, by id, or empty.</param>
/// <param name="BadgeColour">The badge's colour as <c>#RRGGBB</c>, or empty for the default.</param>
/// <param name="Username">The @username, as on <see cref="RpmProfile"/>.</param>
/// <param name="DisplayNameChangedAt">As on <see cref="RpmProfile"/>: only on the reader's own profile
/// (<see cref="RpmCommunityClient.GetOwnPersonAsync"/>).</param>
/// <param name="Developer">One of rpm's developers, as on <see cref="RpmProfile"/>.</param>
/// <param name="Bio">The person's description, as on <see cref="RpmProfile"/>. The page shows it under the
/// badge, above the counts.</param>
/// <param name="SharesFavorites">The person shows their hearted songs, albums and stations on their page.
/// Off until they turn it on. False from a server older than the profile tabs.</param>
/// <param name="FavoritesSince">When the reader turned that on, Unix ms; 0 while it is off. Only the reader's
/// own profile carries it. A device that published its favourites under another value publishes them all
/// again (<see cref="RpmCommunityClient.SendFavoritesAsync"/>).</param>
/// <param name="SharesPresence">The person shows a dot by their name while they use rpm. Off until they turn
/// it on. Only the reader's own profile carries it; false from a server older than the dot.</param>
/// <param name="Online">On someone's page: true while they use rpm (seen in the last five minutes), false
/// when not, and null when they do not show it (or from a server older than the dot), which draws no dot.</param>
/// <param name="Glow">A supporter's photo sparkles on their page. On unless they turned it off; the gold
/// ring stays either way. True from a server older than the switch.</param>
public sealed record RpmPersonProfile(
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar,
    [property: JsonPropertyName("avatarUpdatedAt")] long AvatarUpdatedAt,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    [property: JsonPropertyName("supporter")] bool Supporter = false,
    [property: JsonPropertyName("hasBanner")] bool HasBanner = false,
    [property: JsonPropertyName("bannerUpdatedAt")] long BannerUpdatedAt = 0,
    [property: JsonPropertyName("listening")] RpmListening? Listening = null,
    [property: JsonPropertyName("counts")] RpmCollectionCounts? Counts = null,
    [property: JsonPropertyName("friendship")] string? Friendship = null,
    [property: JsonPropertyName("blocked")] bool Blocked = false,
    [property: JsonPropertyName("bannerSource")] string? BannerSource = null,
    [property: JsonPropertyName("badges")] IReadOnlyList<string>? Badges = null,
    [property: JsonPropertyName("badge")] string? Badge = null,
    [property: JsonPropertyName("badgeColour")] string? BadgeColour = null,
    [property: JsonPropertyName("sharesListening")] bool SharesListening = true,
    [property: JsonPropertyName("pageGround")] string? PageGround = null,
    [property: JsonPropertyName("username")] string? Username = null,
    [property: JsonPropertyName("displayNameChangedAt")] long DisplayNameChangedAt = 0,
    [property: JsonPropertyName("developer")] bool Developer = false,
    [property: JsonPropertyName("bio")] string? Bio = null,
    [property: JsonPropertyName("sharesFavorites")] bool SharesFavorites = false,
    [property: JsonPropertyName("favoritesSince")] long FavoritesSince = 0,
    [property: JsonPropertyName("sharesPresence")] bool SharesPresence = false,
    [property: JsonPropertyName("online")] bool? Online = null,
    [property: JsonPropertyName("glow")] bool Glow = true)
{
    /// <summary>When the display name may be changed again, in Unix ms; 0 when it may be changed now.</summary>
    public long NameNextChangeAt => RpmDisplayName.NextChangeAt(DisplayNameChangedAt);

    /// <summary>The banner shows the photo of the artist the person is playing, not an uploaded picture.</summary>
    public bool BannerFollowsListening =>
        string.Equals(BannerSource, "listening", StringComparison.OrdinalIgnoreCase);
}

/// <summary>A reply under a post or under another reply.</summary>
/// <param name="ParentId">The post id for a reply to the post itself, or the id of the reply it answers.</param>
/// <param name="Deleted">The reply was deleted but has replies under it, so it keeps its place in the
/// thread with no text.</param>
/// <param name="AuthorDeveloper">As on <see cref="RpmPost"/>.</param>
public sealed record RpmReply(
    [property: JsonPropertyName("postId")] string PostId,
    [property: JsonPropertyName("replyId")] string ReplyId,
    [property: JsonPropertyName("parentId")] string ParentId,
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("authorName")] string AuthorName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar,
    [property: JsonPropertyName("body")] string Body,
    [property: JsonPropertyName("createdAt")] long CreatedAt,
    [property: JsonPropertyName("ups")] int Ups,
    [property: JsonPropertyName("downs")] int Downs,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("myVote")] int MyVote,
    [property: JsonPropertyName("authorDeleted")] bool AuthorDeleted = false,
    [property: JsonPropertyName("deleted")] bool Deleted = false,
    [property: JsonPropertyName("authorSupporter")] bool AuthorSupporter = false,
    [property: JsonPropertyName("authorDeveloper")] bool AuthorDeveloper = false);

public sealed record RpmReplies(
    [property: JsonPropertyName("items")] IReadOnlyList<RpmReply>? Items);

/// <summary>Who wrote the reply that a reply answers.</summary>
public sealed record RpmReplyParent(
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("authorName")] string AuthorName,
    [property: JsonPropertyName("authorDeleted")] bool AuthorDeleted = false);

/// <summary>One reply a person wrote, as their Replies tab shows it: the reply, the post it is under (to
/// quote it and to open the thread), and who wrote the reply it answers, when it answers one.</summary>
/// <param name="OwnerId">The page the thread is on.</param>
/// <param name="Parent">Set when the reply answers another reply. Null for a reply to the post, and when
/// the reader and that reply's author block each other.</param>
public sealed record RpmAuthoredReply(
    [property: JsonPropertyName("reply")] RpmReply? Reply,
    [property: JsonPropertyName("ownerId")] string OwnerId,
    [property: JsonPropertyName("post")] RpmPost? Post,
    [property: JsonPropertyName("parent")] RpmReplyParent? Parent = null)
{
    /// <summary>Who the reply answers, for "Replied to {0}": the parent reply's author, else the post's.
    /// Empty for a deleted account; the caller writes its own word for that.</summary>
    public string AnswersName => Parent is { } parent
        ? (parent.AuthorDeleted ? "" : parent.AuthorName)
        : Post is { AuthorDeleted: false } post ? post.AuthorName : "";
}

/// <param name="Next">The <c>before</c> of the next page; null at the end. A page can be short, or empty,
/// while it is set: deleted replies and replies on hidden pages are left out after the read.</param>
public sealed record RpmAuthoredReplyPage(
    [property: JsonPropertyName("items")] IReadOnlyList<RpmAuthoredReply>? Items,
    [property: JsonPropertyName("next")] long? Next = null)
{
    /// <summary>The replies this build can draw: a reply that is not deleted, under a post it has.</summary>
    public IReadOnlyList<RpmAuthoredReply> Known =>
        (Items ?? []).Where(i => i.Reply is { Deleted: false } && i.Post is not null).ToList();
}

// ── favourites on a person's page ──

/// <summary>A song a person hearted, as their Favourites tab lists it.</summary>
public sealed record RpmFavoriteSong(
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("album")] string Album = "",
    [property: JsonPropertyName("albumId")] string? AlbumId = null,
    [property: JsonPropertyName("addedAt")] long AddedAt = 0);

/// <summary>An album a person hearted.</summary>
/// <param name="AlbumKey"><see cref="AlbumArt.KeyFor"/> of the artist and title.</param>
public sealed record RpmFavoriteAlbum(
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("year")] int Year = 0,
    [property: JsonPropertyName("albumId")] string? AlbumId = null,
    [property: JsonPropertyName("albumKey")] string? AlbumKey = null,
    [property: JsonPropertyName("addedAt")] long AddedAt = 0);

/// <summary>A radio station a person saved: the whole station, stream included, so it plays from here.</summary>
public sealed record RpmFavoriteStation(
    [property: JsonPropertyName("station")] CloudListenedStation? Station,
    [property: JsonPropertyName("addedAt")] long AddedAt = 0);

/// <summary>One section of a person's favourites, or one page of it. <see cref="Next"/> is the <c>before</c>
/// of the next page; null at the end.</summary>
public sealed record RpmFavoriteSongs(
    [property: JsonPropertyName("items")] IReadOnlyList<RpmFavoriteSong>? Items,
    [property: JsonPropertyName("next")] long? Next = null);

/// <inheritdoc cref="RpmFavoriteSongs"/>
public sealed record RpmFavoriteAlbums(
    [property: JsonPropertyName("items")] IReadOnlyList<RpmFavoriteAlbum>? Items,
    [property: JsonPropertyName("next")] long? Next = null);

/// <inheritdoc cref="RpmFavoriteSongs"/>
public sealed record RpmFavoriteStations(
    [property: JsonPropertyName("items")] IReadOnlyList<RpmFavoriteStation>? Items,
    [property: JsonPropertyName("next")] long? Next = null);

/// <summary>A person's favourites: the first page of each section.</summary>
/// <param name="Shown">False, with every section empty, while the person does not share their favourites,
/// and when the reader and the person block each other.</param>
public sealed record RpmFavorites(
    [property: JsonPropertyName("shown")] bool Shown,
    [property: JsonPropertyName("songs")] RpmFavoriteSongs? Songs = null,
    [property: JsonPropertyName("albums")] RpmFavoriteAlbums? Albums = null,
    [property: JsonPropertyName("stations")] RpmFavoriteStations? Stations = null)
{
    /// <summary>Whether a shown page holds nothing in any section.</summary>
    public bool Empty =>
        (Songs?.Items?.Count ?? 0) == 0 && (Albums?.Items?.Count ?? 0) == 0
        && (Stations?.Items ?? []).All(s => s.Station is null);
}

/// <summary>One change to the reader's hearts, for <see cref="RpmCommunityClient.SendFavoritesAsync"/>.</summary>
/// <param name="Kind"><see cref="SongKind"/> or <see cref="AlbumKind"/>.</param>
/// <param name="On">False when the heart was taken off.</param>
/// <param name="ChangedAt">When this device made the change, Unix ms. The newest change wins on the server.</param>
/// <param name="AddedAt">When the item was hearted, Unix ms; it orders the page.</param>
/// <param name="Artist">For an album, the album artist.</param>
/// <param name="Album">A song's album; may be empty. Left out for an album.</param>
public sealed record RpmFavoriteChange(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("on")] bool On,
    [property: JsonPropertyName("changedAt")] long ChangedAt,
    [property: JsonPropertyName("addedAt")] long AddedAt,
    [property: JsonPropertyName("artist")] string Artist,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("album"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Album = null,
    [property: JsonPropertyName("year")] int Year = 0,
    [property: JsonPropertyName("albumId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? AlbumId = null)
{
    public const string SongKind = "song";
    public const string AlbumKind = "album";

    /// <summary>What two changes to the same heart share, so a queue keeps only the newest: the kind and the
    /// names folded as the server keys them (<see cref="AlbumArt.KeyFor"/>, <see cref="AlbumArt.SongKeyFor"/>).</summary>
    [JsonIgnore]
    public string Key => Kind == AlbumKind
        ? "album#" + AlbumArt.KeyFor(Artist, Title)
        : "song#" + AlbumArt.SongKeyFor(Artist, Title, Album);
}

/// <summary>
/// The replies of one post as a tree, built from each reply's <see cref="RpmReply.ParentId"/>: every reply
/// in reading order, each followed by the replies under it, with its depth (0 for a reply to the post). A
/// reply whose parent is not in the list is shown at the top level, so no reply is lost. The same rules as
/// the phones' <c>ReplyTree</c>.
/// </summary>
public sealed class RpmReplyTree
{
    public RpmReplyTree(string postId, IReadOnlyList<RpmReply> replies)
    {
        ArgumentNullException.ThrowIfNull(replies);
        var known = replies.Select(r => r.ReplyId).ToHashSet(StringComparer.Ordinal);
        var children = replies
            .GroupBy(r => known.Contains(r.ParentId) ? r.ParentId : postId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var lines = new List<(RpmReply Reply, int Depth)>(replies.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        // An explicit stack, not recursion: a thread can be deep.
        var stack = new Stack<(RpmReply Reply, int Depth)>();
        foreach (var top in Enumerable.Reverse(children.GetValueOrDefault(postId) ?? []))
            stack.Push((top, 0));
        while (stack.Count > 0)
        {
            var line = stack.Pop();
            if (!seen.Add(line.Reply.ReplyId))
                continue;
            lines.Add(line);
            foreach (var child in Enumerable.Reverse(children.GetValueOrDefault(line.Reply.ReplyId) ?? []))
                stack.Push((child, line.Depth + 1));
        }
        Lines = lines;
    }

    public IReadOnlyList<(RpmReply Reply, int Depth)> Lines { get; }
}

/// <summary>A person in a list: friends, requests, blocked people. <see cref="Since"/> is when that began.</summary>
public sealed record RpmPersonEntry(
    [property: JsonPropertyName("userId")] string UserId,
    [property: JsonPropertyName("displayName")] string DisplayName,
    [property: JsonPropertyName("hasAvatar")] bool HasAvatar,
    [property: JsonPropertyName("avatarUpdatedAt")] long AvatarUpdatedAt = 0,
    [property: JsonPropertyName("since")] long Since = 0);

public sealed record RpmFriends(
    [property: JsonPropertyName("friends")] IReadOnlyList<RpmPersonEntry>? Friends,
    [property: JsonPropertyName("incoming")] IReadOnlyList<RpmPersonEntry>? Incoming,
    [property: JsonPropertyName("requested")] IReadOnlyList<RpmPersonEntry>? Requested);

public sealed record RpmPeople(
    [property: JsonPropertyName("items")] IReadOnlyList<RpmPersonEntry>? Items);

/// <summary>A notification. <see cref="Kind"/> is kept as the server's word, so a kind this build does not
/// know is left out of a list (<see cref="Known"/>) rather than drawn wrongly.</summary>
/// <param name="Count">How many votes a vote entry stands for; 1 otherwise.</param>
public sealed record RpmNotice(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("fromUserId")] string FromUserId,
    [property: JsonPropertyName("fromName")] string FromName,
    [property: JsonPropertyName("fromHasAvatar")] bool FromHasAvatar,
    [property: JsonPropertyName("ownerId")] string? OwnerId = null,
    [property: JsonPropertyName("postId")] string? PostId = null,
    [property: JsonPropertyName("replyId")] string? ReplyId = null,
    [property: JsonPropertyName("albumId")] string? AlbumId = null,
    [property: JsonPropertyName("albumTitle")] string? AlbumTitle = null,
    [property: JsonPropertyName("count")] int Count = 1,
    [property: JsonPropertyName("createdAt")] long CreatedAt = 0,
    [property: JsonPropertyName("read")] bool Read = false,
    [property: JsonPropertyName("badgeId")] string? BadgeId = null)
{
    public const string ReplyKind = "reply";
    public const string VoteKind = "vote";
    public const string FriendRequestKind = "friendRequest";
    public const string FriendAcceptedKind = "friendAccepted";
    public const string FriendReviewKind = "friendReview";
    public const string BadgeKind = "badge";

    /// <summary>Somebody named the reader with "@" in a post or a reply. <see cref="OwnerId"/>,
    /// <see cref="PostId"/> and <see cref="ReplyId"/> point at where.</summary>
    public const string MentionKind = "mention";

    public bool Known => Kind is ReplyKind or VoteKind or FriendRequestKind or FriendAcceptedKind
                              or FriendReviewKind or BadgeKind or MentionKind;
}

/// <param name="Next">The <c>before</c> of the next page; null at the end.</param>
public sealed record RpmNoticePage(
    [property: JsonPropertyName("items")] IReadOnlyList<RpmNotice>? Items,
    [property: JsonPropertyName("unread")] int Unread = 0,
    [property: JsonPropertyName("next")] string? Next = null);

public sealed record RpmUnread([property: JsonPropertyName("unread")] int Unread);

/// <summary>How a review list is ordered. The values are the sort tabs on the album page.</summary>
public enum RpmReviewSort
{
    Votes,
    Date,
    Length,
    Positive,
    Negative,
}

/// <summary>The desktop's part of the community: RPM's shared album entries, the reviews that people
/// wrote about them, and the artists those records are filed under, with their walls.
///
/// <para>Reading does not need a token, but writing does. That split is the main design of this client.
/// Every read method works when signed out, so an album page can show its reviews to somebody who has
/// never made an account. Every write throws <see cref="InvalidOperationException"/> when it is called
/// without a token. It does not send an unsigned request and then read a 401 back.</para>
///
/// <para>An album must be resolved before anything else can be asked about it. This is because the id
/// that RPM uses is created on the server, from what the tags say. A client that already holds an id
/// goes straight to the reviews.</para>
/// </summary>
public sealed partial class RpmCommunityClient(HttpClient http, Func<CancellationToken, Task<string?>> accessTokenProvider)
{
    /// <summary>The API's address. A caller uses it to build the full URL of an avatar. An avatar is the
    /// one thing here that an image control fetches for itself, not through this client.</summary>
    public Uri? BaseAddress => http.BaseAddress;

    // ── albums ──

    /// <summary>The album's RPM id. It is created if RPM has not seen this record before. Needs a
    /// token.</summary>
    /// <remarks>Every id passed here is also stored as an alias of the album. So a copy linked to one
    /// catalogue and a copy linked to another end up on the same page. Sending the ids that are known
    /// costs nothing, and it is what joins the two.</remarks>
    public async Task<RpmAlbum> ResolveAlbumAsync(
        string? artist, string title, int year = 0, string? catno = null, string? discogsReleaseId = null,
        int trackCount = 0, string? musicBrainzReleaseId = null, string? musicBrainzReleaseGroupId = null,
        string? barcode = null, string? discId = null, CancellationToken ct = default)
        => await SendAsync<RpmAlbum>(HttpMethod.Post, "albums/resolve",
            JsonContent.Create(
                new AlbumResolveRequest(
                    artist, title, year, catno, discogsReleaseId, trackCount,
                    musicBrainzReleaseId, musicBrainzReleaseGroupId, barcode, discId),
                RpmCommunityJson.Default.AlbumResolveRequest), requireToken: true, ct) ?? throw new InvalidOperationException("Empty response from albums/resolve.");

    /// <summary>
    /// Links this album to a pressing, by whatever id names it, and returns the entry that pressing
    /// belongs to. Needs a token.
    /// </summary>
    /// <remarks>The answer may be an album that the user has never seen. Linking to a pressing that
    /// somebody else already linked joins their page. That is the purpose of linking.</remarks>
    public async Task<RpmAlbum> LinkAlbumAsync(
        string? artist, string title, int year = 0, string? catno = null, string? discogsReleaseId = null,
        string? musicBrainzReleaseId = null, string? musicBrainzReleaseGroupId = null,
        string? barcode = null, string? discId = null, CancellationToken ct = default)
        => await SendAsync<RpmAlbum>(HttpMethod.Post, "albums/link",
            JsonContent.Create(
                new AlbumLinkRequest(
                    artist, title, year, catno, discogsReleaseId,
                    musicBrainzReleaseId, musicBrainzReleaseGroupId, barcode, discId),
                RpmCommunityJson.Default.AlbumLinkRequest), requireToken: true, ct) ?? throw new InvalidOperationException("Empty response from albums/link.");

    /// <summary>Every catalogue id that this album answers to. It needs no token, so the album page can
    /// show them when signed out.</summary>
    public async Task<IReadOnlyList<RpmAlbumAlias>> GetAlbumAliasesAsync(
        string albumId, CancellationToken ct = default)
        => await SendAsync<List<RpmAlbumAlias>>(
            HttpMethod.Get, $"albums/{Uri.EscapeDataString(albumId)}/aliases", null, false, ct) ?? [];

    /// <summary>The same match as <see cref="ResolveAlbumAsync"/>, but without creating an entry. Null when
    /// nobody has written about this record. That is the usual answer, and it is not an error.</summary>
    public async Task<RpmAlbum?> LookupAlbumAsync(
        string? artist, string title, int year = 0, string? catno = null, CancellationToken ct = default)
    {
        var url = $"albums/lookup?title={Uri.EscapeDataString(title)}";
        if (!string.IsNullOrWhiteSpace(artist)) url += $"&artist={Uri.EscapeDataString(artist)}";
        if (year > 0) url += $"&year={year}";
        if (!string.IsNullOrWhiteSpace(catno)) url += $"&catno={Uri.EscapeDataString(catno)}";

        return await SendAsync<RpmAlbum>(HttpMethod.Get, url, null, requireToken: false, ct);
    }

    public async Task<RpmAlbum?> GetAlbumAsync(string albumId, CancellationToken ct = default)
        => await SendAsync<RpmAlbum>(HttpMethod.Get, $"albums/{Uri.EscapeDataString(albumId)}", null, false, ct);

    // ── what RPM's listeners play ──

    /// <summary>What everybody has played on this record, most played first. It needs no token, like the
    /// reviews. It is a total for the record, not something about a person.</summary>
    public async Task<IReadOnlyList<RpmTrackPlays>> GetAlbumPlaysAsync(
        string albumId, CancellationToken ct = default)
        => await SendAsync<List<RpmTrackPlays>>(
            HttpMethod.Get, $"albums/{Uri.EscapeDataString(albumId)}/plays", null, false, ct) ?? [];

    /// <summary>Adds what this listener has played since the last report: a count per song, and nothing
    /// else.
    /// </summary>
    /// <remarks>A token is needed, because an open counter could be filled in by anybody. The token admits
    /// the request, but it is not written down with the counts. The rows that the server keeps carry no
    /// user.</remarks>
    public async Task ReportAlbumPlaysAsync(
        string albumId, IReadOnlyList<RpmTrackPlays> plays, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(plays);
        if (plays.Count == 0)
            return;

        await SendAsync<object>(
            HttpMethod.Post, $"albums/{Uri.EscapeDataString(albumId)}/plays",
            JsonContent.Create(plays, RpmCommunityJson.Default.IReadOnlyListRpmTrackPlays),
            requireToken: true, ct);
    }

    public async Task<IReadOnlyList<RpmAlbum>> SearchAlbumsAsync(
        string query, int limit = 25, CancellationToken ct = default)
        => await SendAsync<List<RpmAlbum>>(
            HttpMethod.Get, $"albums/search?q={Uri.EscapeDataString(query)}&limit={limit}", null, false, ct)
           ?? [];

    // ── reviews ──

    /// <param name="group">Read what people wrote about every pressing of this album, not only about this
    /// one pressing. The album page asks for it. A review belongs to the record that its writer owns, so
    /// reading them one record at a time would split a famous album across thirty nearly empty pages. An
    /// album that RPM has no group for gives the same answer either way.</param>
    public async Task<RpmReviewPage> GetReviewsAsync(
        string albumId, RpmReviewSort sort = RpmReviewSort.Votes, int page = 1, int pageSize = 10,
        bool group = true, CancellationToken ct = default)
    {
        var url = $"albums/{Uri.EscapeDataString(albumId)}/reviews"
                + $"?sort={sort.ToString().ToLowerInvariant()}&page={page}&pageSize={pageSize}"
                + (group ? "&group=true" : "");

        // Signed in, the same call comes back with myVote filled in. So the token is sent when there is
        // one, and the request is made anyway when there is not.
        return await SendAsync<RpmReviewPage>(HttpMethod.Get, url, null, requireToken: false, ct)
               ?? new RpmReviewPage([], page, pageSize, 0, sort.ToString().ToLowerInvariant());
    }

    /// <summary>The caller's own review, or null if they have not written one.</summary>
    public async Task<RpmReview?> GetMyReviewAsync(string albumId, CancellationToken ct = default)
        => await SendAsync<RpmReview>(
            HttpMethod.Get, $"albums/{Uri.EscapeDataString(albumId)}/reviews/me", null, true, ct);

    /// <param name="rating">Halves of a star, doubled: 1 to 10.</param>
    public async Task<RpmReview> WriteReviewAsync(
        string albumId, int rating, string? body, CancellationToken ct = default)
        => await SendAsync<RpmReview>(
            HttpMethod.Put, $"albums/{Uri.EscapeDataString(albumId)}/reviews/me",
            JsonContent.Create(new ReviewRequest(rating, body), RpmCommunityJson.Default.ReviewRequest),
            requireToken: true, ct)
           ?? throw new InvalidOperationException("Empty response from reviews/me.");

    public async Task DeleteMyReviewAsync(string albumId, CancellationToken ct = default)
        => await SendAsync<object>(
            HttpMethod.Delete, $"albums/{Uri.EscapeDataString(albumId)}/reviews/me", null, true, ct);

    /// <param name="value">1 to vote it up, -1 down, 0 to withdraw.</param>
    public async Task<RpmReview?> VoteAsync(
        string albumId, string authorId, int value, CancellationToken ct = default)
        => await SendAsync<RpmReview>(
            HttpMethod.Post,
            $"albums/{Uri.EscapeDataString(albumId)}/reviews/{Uri.EscapeDataString(authorId)}/vote",
            JsonContent.Create(new VoteRequest(value), RpmCommunityJson.Default.VoteRequest),
            requireToken: true, ct);

    // ── comments ──

    public async Task<IReadOnlyList<RpmComment>> GetCommentsAsync(
        string albumId, int limit = 50, CancellationToken ct = default)
        => await SendAsync<List<RpmComment>>(
            HttpMethod.Get, $"albums/{Uri.EscapeDataString(albumId)}/comments?limit={limit}", null, false, ct)
           ?? [];

    public async Task<RpmComment> AddCommentAsync(string albumId, string body, CancellationToken ct = default)
        => await SendAsync<RpmComment>(
            HttpMethod.Post, $"albums/{Uri.EscapeDataString(albumId)}/comments",
            JsonContent.Create(new BodyRequest(body), RpmCommunityJson.Default.BodyRequest), true, ct)
           ?? throw new InvalidOperationException("Empty response from comments.");

    public async Task DeleteCommentAsync(string albumId, string commentId, CancellationToken ct = default)
        => await SendAsync<object>(
            HttpMethod.Delete,
            $"albums/{Uri.EscapeDataString(albumId)}/comments/{Uri.EscapeDataString(commentId)}",
            null, true, ct);

    // ── artists and their walls ──

    /// <summary>The artist that RPM already holds under this name, without creating one. Null is the
    /// usual answer and is not an error: an artist that nobody has written about has a wall with nothing
    /// on it.
    /// </summary>
    /// <param name="mbid">Their MusicBrainz id, where the page has it. It matches exactly, so an artist
    /// whose name is spelled unlike anything in RPM is still found by it.</param>
    public async Task<RpmArtist?> LookupArtistAsync(
        string? name, string? mbid = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(mbid))
            return null;

        var url = "artists/lookup?";
        if (!string.IsNullOrWhiteSpace(name)) url += $"name={Uri.EscapeDataString(name)}&";
        if (!string.IsNullOrWhiteSpace(mbid)) url += $"mbid={Uri.EscapeDataString(mbid)}";

        return await SendAsync<RpmArtist>(HttpMethod.Get, url.TrimEnd('&', '?'), null, false, ct);
    }

    /// <summary>The artist's entry, created if RPM has never been asked about them. Needs a token, because
    /// creating an entry is a write. The page calls this before posting, and not before reading.</summary>
    public async Task<RpmArtist> ResolveArtistAsync(
        string name, string? mbid = null, CancellationToken ct = default)
        => await SendAsync<RpmArtist>(HttpMethod.Post, "artists/resolve",
            JsonContent.Create(
                new ArtistResolveRequest(name, mbid), RpmCommunityJson.Default.ArtistResolveRequest),
            requireToken: true, ct) ?? throw new InvalidOperationException("Empty response from artists/resolve.");

    /// <summary>What is on this artist's wall, newest first. It needs no token, like the reviews.</summary>
    public async Task<IReadOnlyList<RpmWallEntry>> GetWallAsync(
        string artistId, int limit = 50, CancellationToken ct = default)
        => await SendAsync<List<RpmWallEntry>>(
            HttpMethod.Get, $"artists/{Uri.EscapeDataString(artistId)}/wall?limit={limit}", null, false, ct)
           ?? [];

    public async Task<RpmWallEntry> PostToWallAsync(
        string artistId, string body, CancellationToken ct = default)
        => await SendAsync<RpmWallEntry>(
            HttpMethod.Post, $"artists/{Uri.EscapeDataString(artistId)}/wall",
            JsonContent.Create(new BodyRequest(body), RpmCommunityJson.Default.BodyRequest), true, ct)
           ?? throw new InvalidOperationException("Empty response from the wall.");

    /// <summary>Removes your own post. A review's line cannot be removed. It goes when the review that it
    /// stands for goes.</summary>
    public async Task DeleteWallEntryAsync(string artistId, string entryId, CancellationToken ct = default)
        => await SendAsync<object>(
            HttpMethod.Delete,
            $"artists/{Uri.EscapeDataString(artistId)}/wall/{Uri.EscapeDataString(entryId)}",
            null, true, ct);

    // ── everyone's feed ──

    /// <summary>The largest page the server gives for <see cref="GetFeedAsync"/>.</summary>
    public const int LongestFeedPage = 30;

    /// <summary>Everyone's posts and album reviews, newest first. It needs no token, but a signed-in reader
    /// gets their own votes filled in, and people they blocked left out.</summary>
    /// <param name="before">The <see cref="RpmFeedPage.Next"/> of the page before; null for the first
    /// page.</param>
    /// <returns>Null when the server has no feed.</returns>
    public async Task<RpmFeedPage?> GetFeedAsync(long? before, int limit, CancellationToken ct = default)
    {
        var url = $"feed?limit={Math.Clamp(limit, 1, LongestFeedPage)}";
        if (before is { } b) url += $"&before={b}";
        return await SendAsync<RpmFeedPage>(HttpMethod.Get, url, null, requireToken: false, ct);
    }

    /// <summary>The largest page the server gives for <see cref="GetPersonFeedAsync"/>.</summary>
    public const int LongestPersonFeedPage = 20;

    /// <summary>A person's page: their profile with banner, counts, what they play and their badge. It
    /// needs no token. Null when the person has no profile.</summary>
    public async Task<RpmPersonProfile?> GetPersonAsync(string userId, CancellationToken ct = default)
        => string.IsNullOrEmpty(userId)
            ? null
            : await SendAsync<RpmPersonProfile>(
                HttpMethod.Get, $"profiles/{Uri.EscapeDataString(userId)}", null, false, ct);

    /// <summary>A person's own posts and album reviews, newest first. It needs no token.</summary>
    /// <param name="before">The <see cref="RpmFeedPage.Next"/> of the page before; null for the first
    /// page.</param>
    /// <param name="show">One of <see cref="RpmFeedShow"/>; null or <see cref="RpmFeedShow.All"/> for the
    /// whole feed. A server older than the profile tabs ignores it: filter the answer with
    /// <see cref="RpmFeedPage.Only"/>.</param>
    /// <returns>Null when the server has no such feed.</returns>
    public async Task<RpmFeedPage?> GetPersonFeedAsync(
        string userId, long? before, int limit, CancellationToken ct = default, string? show = null)
    {
        var url = $"profiles/{Uri.EscapeDataString(userId)}/feed?limit={Math.Clamp(limit, 1, LongestPersonFeedPage)}";
        if (before is { } b) url += $"&before={b}";
        if (show is { Length: > 0 } && show != RpmFeedShow.All) url += $"&show={Uri.EscapeDataString(show)}";
        return await SendAsync<RpmFeedPage>(HttpMethod.Get, url, null, requireToken: false, ct);
    }

    /// <summary>The largest page the server gives for <see cref="GetPersonRepliesAsync"/>.</summary>
    public const int LongestRepliesPage = 20;

    /// <summary>The replies a person wrote, newest first, each with the post it is under. It needs no token.</summary>
    /// <param name="before">The <see cref="RpmAuthoredReplyPage.Next"/> of the page before; null for the first.</param>
    /// <returns>Null when the server has no such route (older than the profile tabs) or no such person.</returns>
    public async Task<RpmAuthoredReplyPage?> GetPersonRepliesAsync(
        string userId, long? before, int limit = LongestRepliesPage, CancellationToken ct = default)
    {
        var url = $"profiles/{Uri.EscapeDataString(userId)}/replies?limit={Math.Clamp(limit, 1, LongestRepliesPage)}";
        if (before is { } b) url += $"&before={b}";
        return await SendAsync<RpmAuthoredReplyPage>(HttpMethod.Get, url, null, requireToken: false, ct);
    }

    // ── favourites on a person's page ──

    /// <summary>The most changes one <see cref="SendFavoritesAsync"/> carries; the server refuses a larger
    /// send whole.</summary>
    public const int LongestFavoritesSend = 200;

    /// <summary>The largest page of one kind of favourite (<see cref="GetPersonFavoriteSongsAsync"/> and its
    /// siblings).</summary>
    public const int LongestFavoritesPage = 50;

    /// <summary>A person's favourites: the first page of songs, albums and stations. It needs no token.</summary>
    /// <returns>Null when the server has no such route (older than the profile tabs) or no such person.
    /// <see cref="RpmFavorites.Shown"/> false while the person does not share them.</returns>
    public async Task<RpmFavorites?> GetPersonFavoritesAsync(string userId, CancellationToken ct = default)
        => await SendAsync<RpmFavorites>(
            HttpMethod.Get, $"profiles/{Uri.EscapeDataString(userId)}/favorites", null, false, ct);

    public async Task<RpmFavoriteSongs?> GetPersonFavoriteSongsAsync(
        string userId, long? before, int limit = LongestFavoritesPage, CancellationToken ct = default)
        => await SendAsync<RpmFavoriteSongs>(HttpMethod.Get, FavoritesPath(userId, "songs", before, limit), null, false, ct);

    public async Task<RpmFavoriteAlbums?> GetPersonFavoriteAlbumsAsync(
        string userId, long? before, int limit = LongestFavoritesPage, CancellationToken ct = default)
        => await SendAsync<RpmFavoriteAlbums>(HttpMethod.Get, FavoritesPath(userId, "albums", before, limit), null, false, ct);

    public async Task<RpmFavoriteStations?> GetPersonFavoriteStationsAsync(
        string userId, long? before, int limit = LongestFavoritesPage, CancellationToken ct = default)
        => await SendAsync<RpmFavoriteStations>(HttpMethod.Get, FavoritesPath(userId, "stations", before, limit), null, false, ct);

    private static string FavoritesPath(string userId, string kind, long? before, int limit)
    {
        var url = $"profiles/{Uri.EscapeDataString(userId)}/favorites/{kind}?limit={Math.Clamp(limit, 1, LongestFavoritesPage)}";
        return before is { } b ? url + $"&before={b}" : url;
    }

    /// <summary>Whether the reader's page shows their favourites. Off also takes every published favourite
    /// off the page. Needs a token.</summary>
    /// <returns>The reader's own profile, with <see cref="RpmPersonProfile.FavoritesSince"/>; null from a
    /// server that has no such route.</returns>
    public async Task<RpmPersonProfile?> SetSharesFavoritesAsync(bool on, CancellationToken ct = default)
        => await SendAsync<RpmPersonProfile>(HttpMethod.Put, "profile/favorites-sharing",
            JsonContent.Create(new FavoritesSharingRequest(on), RpmCommunityJson.Default.FavoritesSharingRequest), true, ct);

    /// <summary>Sends changes to the reader's hearts for their page, at most
    /// <see cref="LongestFavoritesSend"/> at a time. The server keeps nothing while the reader's switch is off.
    /// Needs a token.</summary>
    /// <returns>How many changes were newer than what the server held; 0 when it kept nothing.</returns>
    public async Task<int> SendFavoritesAsync(IReadOnlyList<RpmFavoriteChange> changes, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (changes.Count == 0)
            return 0;
        if (changes.Count > LongestFavoritesSend)
            throw new ArgumentOutOfRangeException(nameof(changes), $"At most {LongestFavoritesSend} changes a send.");
        return (await SendAsync<FavoritesStored>(HttpMethod.Put, "profile/favorites",
            JsonContent.Create(new FavoritesRequest(changes), RpmCommunityJson.Default.FavoritesRequest), true, ct))?.Stored ?? 0;
    }

    /// <summary>Where somebody's banner is drawn from, relative to the API base, stamped as the avatar
    /// is.</summary>
    public static string BannerPath(string userId, long bannerUpdatedAt = 0)
    {
        var path = $"profiles/{Uri.EscapeDataString(userId)}/banner";
        return bannerUpdatedAt > 0 ? $"{path}?v={bannerUpdatedAt}" : path;
    }

    /// <summary>The reader's own page, with <see cref="RpmPersonProfile.SharesListening"/>. Needs a token.</summary>
    public async Task<RpmPersonProfile?> GetOwnPersonAsync(CancellationToken ct = default)
        => await SendAsync<RpmPersonProfile>(HttpMethod.Get, "profile", null, true, ct);

    // ── posts and replies ──

    /// <summary>The longest post or reply the server takes, in characters.</summary>
    public const int LongestPost = 2000;

    /// <summary>Writes a post on the reader's own page, with the song playing when <paramref name="song"/>
    /// is given. Needs a token.</summary>
    /// <param name="check">Ask the server to hold the post back when some of its words may offend. It then
    /// posts nothing and this throws <see cref="RpmMayOffendException"/>; the writer decides, and "Post
    /// anyway" calls again without the check.</param>
    /// <param name="recommend">Makes the post a recommendation, with <paramref name="body"/> as its note,
    /// which may then be empty. A post has a song or a recommendation, not both.</param>
    /// <exception cref="RpmMayOffendException">With <paramref name="check"/>: the post may offend, and was
    /// not posted.</exception>
    public async Task<RpmPost> CreatePostAsync(
        string body, RpmSong? song, bool check = false, CancellationToken ct = default, RpmRecommend? recommend = null)
        => await SendAsync<RpmPost>(HttpMethod.Post, "profile/posts",
               JsonContent.Create(new NewPostRequest(body, song, check ? true : null, recommend), RpmCommunityJson.Default.NewPostRequest), true, ct)
           ?? throw new InvalidOperationException("Empty response from profile/posts.");

    /// <summary>Deletes one of the reader's own posts, with its replies.</summary>
    public async Task DeletePostAsync(string postId, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Delete, $"profile/posts/{Uri.EscapeDataString(postId)}", null, true, ct);

    private static string PostPath(string ownerId, string postId)
        => $"profiles/{Uri.EscapeDataString(ownerId)}/posts/{Uri.EscapeDataString(postId)}";

    /// <summary>Every reply under a post, oldest first. See <see cref="RpmReplyTree"/>. Needs no token.</summary>
    /// <summary>One post by its ids, on anybody's page and however old: the post a notification names.
    /// Null when the post is gone: deleted, on another owner's page, or hidden because the reader and the
    /// owner block each other. A failure is thrown, so it is never read as a post that is gone.</summary>
    public Task<RpmPost?> GetPostAsync(string ownerId, string postId, CancellationToken ct = default)
        => SendAsync<RpmPost>(HttpMethod.Get, PostPath(ownerId, postId), null, false, ct);

    public async Task<IReadOnlyList<RpmReply>> GetRepliesAsync(
        string ownerId, string postId, CancellationToken ct = default)
        => (await SendAsync<RpmReplies>(HttpMethod.Get, PostPath(ownerId, postId) + "/replies", null, false, ct))
           ?.Items ?? [];

    /// <param name="parentId">The reply this answers; null for a reply to the post itself.</param>
    /// <param name="check">As on <see cref="CreatePostAsync"/>.</param>
    /// <exception cref="RpmMayOffendException">With <paramref name="check"/>: the reply may offend, and was
    /// not posted.</exception>
    public async Task<RpmReply> ReplyAsync(
        string ownerId, string postId, string? parentId, string body, bool check = false, CancellationToken ct = default)
        => await SendAsync<RpmReply>(HttpMethod.Post, PostPath(ownerId, postId) + "/replies",
               JsonContent.Create(new NewReplyRequest(body, parentId, check ? true : null), RpmCommunityJson.Default.NewReplyRequest), true, ct)
           ?? throw new InvalidOperationException("Empty response from replies.");

    /// <summary>Deletes the reader's own reply, or any reply on the reader's own page.</summary>
    public async Task DeleteReplyAsync(string ownerId, string postId, string replyId, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Delete,
            PostPath(ownerId, postId) + $"/replies/{Uri.EscapeDataString(replyId)}", null, true, ct);

    /// <param name="value">1 up, -1 down, 0 to withdraw. Not on your own reply.</param>
    public async Task<RpmReply?> VoteReplyAsync(
        string ownerId, string postId, string replyId, int value, CancellationToken ct = default)
        => await SendAsync<RpmReply>(HttpMethod.Post,
            PostPath(ownerId, postId) + $"/replies/{Uri.EscapeDataString(replyId)}/vote",
            JsonContent.Create(new VoteRequest(value), RpmCommunityJson.Default.VoteRequest), true, ct);

    /// <summary>Reports a post (<paramref name="replyId"/> null) or a reply on someone's page.</summary>
    /// <param name="reason">Why, one of <see cref="RpmReportReason.All"/>.</param>
    /// <param name="note">What the reader added in their own words; left out when empty
    /// (<see cref="RpmReportReason.Note"/>).</param>
    public async Task ReportPostAsync(
        string ownerId, string postId, string? replyId, string reason, string? note = null, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Post, "reports",
            JsonContent.Create(
                new PostReportRequest(replyId is null ? "post" : "reply", ownerId, postId, replyId ?? postId, reason,
                    RpmReportReason.Note(note)),
                RpmCommunityJson.Default.PostReportRequest), true, ct);

    /// <summary>Reports a person, not one thing they wrote. Needs a token. The server refuses a report of
    /// yourself (400).</summary>
    /// <param name="reason">Why, one of <see cref="RpmReportReason.All"/>.</param>
    /// <param name="note">As on <see cref="ReportPostAsync"/>.</param>
    /// <param name="ownerId">With <paramref name="postId"/>: the post that made the reader report them,
    /// on <paramref name="ownerId"/>'s page. Both null when the report comes from the person's page.</param>
    public async Task ReportUserAsync(
        string userId, string reason, string? note = null, string? ownerId = null, string? postId = null,
        CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Post, "reports",
            JsonContent.Create(
                new UserReportRequest("user", userId, ownerId, postId, reason, RpmReportReason.Note(note)),
                RpmCommunityJson.Default.UserReportRequest), true, ct);

    // ── friends and blocks ──

    /// <summary>Asks to be friends. If that person already asked the reader, this accepts instead.</summary>
    public async Task RequestFriendAsync(string userId, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Post, $"friends/{Uri.EscapeDataString(userId)}", null, true, ct);

    public async Task AcceptFriendAsync(string userId, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Post, $"friends/{Uri.EscapeDataString(userId)}/accept", null, true, ct);

    /// <summary>Cancels the reader's request, declines theirs, or ends a friendship.</summary>
    public async Task RemoveFriendAsync(string userId, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Delete, $"friends/{Uri.EscapeDataString(userId)}", null, true, ct);

    public async Task<RpmFriends> GetFriendsAsync(CancellationToken ct = default)
        => await SendAsync<RpmFriends>(HttpMethod.Get, "friends", null, true, ct) ?? new RpmFriends([], [], []);

    /// <summary>Blocks a person. It also ends a friendship or a request between the two.</summary>
    public async Task BlockAsync(string userId, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Post, $"blocks/{Uri.EscapeDataString(userId)}", null, true, ct);

    public async Task UnblockAsync(string userId, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Delete, $"blocks/{Uri.EscapeDataString(userId)}", null, true, ct);

    // ── notifications ──

    /// <summary>A page of the reader's notifications, newest first.</summary>
    /// <param name="before">The <see cref="RpmNoticePage.Next"/> of the page before; null for the first.</param>
    public async Task<RpmNoticePage> GetNoticesAsync(string? before, CancellationToken ct = default)
        => await SendAsync<RpmNoticePage>(HttpMethod.Get,
               "notifications" + (before is null ? "" : $"?before={Uri.EscapeDataString(before)}"), null, true, ct)
           ?? new RpmNoticePage([], 0, null);

    public async Task<int> GetUnreadNoticesAsync(CancellationToken ct = default)
        => (await SendAsync<RpmUnread>(HttpMethod.Get, "notifications/unread", null, true, ct))?.Unread ?? 0;

    /// <summary>Marks this notification and every older one as read.</summary>
    public async Task MarkNoticesReadAsync(string upTo, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Post, "notifications/read",
            JsonContent.Create(new UpToRequest(upTo), RpmCommunityJson.Default.UpToRequest), true, ct);

    // ── the reader's own page ──

    /// <summary>Sets the banner: JPEG, PNG or WebP, at most 2 MB.</summary>
    public async Task<RpmPersonProfile> SetBannerAsync(
        byte[] image, string contentType = "image/jpeg", CancellationToken ct = default)
    {
        var token = await RequireTokenAsync(ct);
        using var content = new ByteArrayContent(image);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var req = new HttpRequestMessage(HttpMethod.Post, "profile/banner") { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var resp = await http.SendAsync(req, ct);
        return await ReadAsync<RpmPersonProfile>(resp, "profile/banner", ct)
               ?? throw new InvalidOperationException("Empty response from profile/banner.");
    }

    public async Task ClearBannerAsync(CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Delete, "profile/banner", null, true, ct);

    /// <summary>Where the banner comes from: the playing artist's photo, or the uploaded picture.</summary>
    public async Task SetBannerSourceAsync(bool listening, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Put, "profile/banner-source",
            JsonContent.Create(new BannerSourceRequest(listening ? "listening" : "photo"),
                RpmCommunityJson.Default.BannerSourceRequest), true, ct);

    /// <summary>Sends the badges this device worked out (<see cref="RpmProfileBadges.Unlocked"/>) and the
    /// one shown. The server adds <paramref name="unlocked"/> to what it holds, never removes one, and
    /// notifies the reader of each one it did not hold yet. Answers the stored lists.</summary>
    /// <param name="badge">The id shown, or empty for none. It must be among the unlocked ids.</param>
    /// <param name="badgeColour"><c>#RRGGBB</c>, or empty for the default.</param>
    public async Task<RpmPersonProfile?> SetBadgesAsync(
        IReadOnlyList<string> unlocked, string badge, string badgeColour, CancellationToken ct = default)
        => await SendAsync<RpmPersonProfile>(HttpMethod.Put, "profile/badges",
            JsonContent.Create(new BadgesRequest(unlocked, badge, badgeColour), RpmCommunityJson.Default.BadgesRequest),
            true, ct);

    /// <summary>What the reader's page is drawn on. See <see cref="RpmPageGround"/>.</summary>
    public async Task SetPageGroundAsync(RpmPageGround ground, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Put, "profile/ground",
            JsonContent.Create(new GroundRequest(ground.Wire), RpmCommunityJson.Default.GroundRequest), true, ct);

    /// <summary>Whether other people may see what the reader plays. Off also clears what shows now.</summary>
    public async Task SetSharesListeningAsync(bool on, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Put, "profile/sharing",
            JsonContent.Create(new SharingRequest(on), RpmCommunityJson.Default.SharingRequest), true, ct);

    /// <summary>Whether the reader shows a dot by their name while they use rpm. On stamps them as seen now;
    /// off clears it. Answers with the reader's own profile. Needs a token.</summary>
    public async Task<RpmPersonProfile?> SetSharesPresenceAsync(bool on, CancellationToken ct = default)
        => await SendAsync<RpmPersonProfile>(HttpMethod.Put, "profile/presence-sharing",
            JsonContent.Create(new PresenceSharingRequest(on), RpmCommunityJson.Default.PresenceSharingRequest), true, ct);

    /// <summary>The heartbeat: the reader is using rpm now. The server keeps it only while the reader's
    /// switch is on, so the app may send it without knowing the switch. Needs a token.</summary>
    public async Task BeatPresenceAsync(CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Put, "profile/presence", null, true, ct);

    /// <summary>The reader stopped using rpm here (signed out, or quit): the dot goes grey now rather than
    /// five minutes later. Needs a token.</summary>
    public async Task ClearPresenceAsync(CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Delete, "profile/presence", null, true, ct);

    /// <summary>Whether a supporter's photo sparkles on their page. Answers with the reader's own profile.
    /// Needs a token.</summary>
    public async Task<RpmPersonProfile?> SetGlowAsync(bool on, CancellationToken ct = default)
        => await SendAsync<RpmPersonProfile>(HttpMethod.Put, "profile/glow",
            JsonContent.Create(new GlowRequest(on), RpmCommunityJson.Default.GlowRequest), true, ct);

    /// <summary>What the reader plays now. The server ignores it while sharing is off.</summary>
    public async Task SetListeningAsync(RpmSong song, CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Put, "profile/listening",
            JsonContent.Create(song, RpmCommunityJson.Default.RpmSong), true, ct);

    public async Task ClearListeningAsync(CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Delete, "profile/listening", null, true, ct);

    /// <param name="value">1 to vote it up, -1 down, 0 to withdraw. Not on your own post.</param>
    public async Task<RpmPost?> VotePostAsync(
        string ownerId, string postId, int value, CancellationToken ct = default)
        => await SendAsync<RpmPost>(
            HttpMethod.Post,
            $"profiles/{Uri.EscapeDataString(ownerId)}/posts/{Uri.EscapeDataString(postId)}/vote",
            JsonContent.Create(new VoteRequest(value), RpmCommunityJson.Default.VoteRequest),
            requireToken: true, ct);

    // ── profile ──

    public async Task<RpmProfile> GetProfileAsync(CancellationToken ct = default)
        => await SendAsync<RpmProfile>(HttpMethod.Get, "profile", null, true, ct)
           ?? throw new InvalidOperationException("Empty response from profile.");

    /// <summary>Somebody else's name and face, by their id. It needs no token, like the reviews that it
    /// is drawn beside.
    ///
    /// <para>Null is an answer, not a failure. An id that never made a profile belongs to a person with
    /// nothing to show. The caller must have some other name to use for them.</para>
    /// </summary>
    public async Task<RpmProfile?> GetPublicProfileAsync(string userId, CancellationToken ct = default)
        => string.IsNullOrEmpty(userId)
            ? null
            : await SendAsync<RpmProfile>(
                HttpMethod.Get, $"profiles/{Uri.EscapeDataString(userId)}", null, false, ct);

    /// <summary>Changes the display name. Display names are not unique: anybody may share one. A name
    /// changes at most once every 14 days (<see cref="RpmDisplayName"/>).</summary>
    /// <exception cref="RpmNameRefusedException">409 when the name was changed less than 14 days ago
    /// (with <see cref="RpmNameRefusedException.NextChangeAt"/>); 400 when it is not 2 to 40 characters or
    /// is not allowed.</exception>
    public async Task<RpmProfile> SetDisplayNameAsync(string displayName, CancellationToken ct = default)
        => await SendNameAsync("profile",
               JsonContent.Create(new DisplayNameRequest(displayName), RpmCommunityJson.Default.DisplayNameRequest),
               forUsername: false, ct);

    /// <summary>Sets the reader's @username: once, for good. Send it normalised
    /// (<see cref="RpmUsername.Normal"/>).</summary>
    /// <exception cref="RpmNameRefusedException">409 when somebody has it, or the reader has a username
    /// already; 400 when it is not a username or is not allowed.</exception>
    public async Task<RpmProfile> SetUsernameAsync(string username, CancellationToken ct = default)
        => await SendNameAsync("profile/username",
               JsonContent.Create(new UsernameRequest(username), RpmCommunityJson.Default.UsernameRequest),
               forUsername: true, ct);

    /// <summary>Whether the reader could take <paramref name="username"/> now. Nothing is claimed:
    /// <see cref="SetUsernameAsync"/> still decides.</summary>
    /// <returns>Null when it could not be asked: no connection, or a server that has no such route yet. A
    /// field then lets the save decide rather than block.</returns>
    public async Task<RpmNameAvailability?> GetUsernameAvailabilityAsync(
        string username, CancellationToken ct = default)
    {
        try
        {
            return await SendAsync<RpmNameAvailability>(HttpMethod.Get,
                $"profile/username-available?username={Uri.EscapeDataString(username)}", null, true, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or RpmCommunityRejectedException
                                       or InvalidOperationException or System.Text.Json.JsonException
                                   || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Whose @username this is, for a pressed mention. Needs no token.</summary>
    /// <returns>Null when nobody has it, or when it could not be asked.</returns>
    public async Task<RpmPersonByUsername?> GetPersonByUsernameAsync(
        string username, CancellationToken ct = default)
    {
        var normal = RpmUsername.Normal(username);
        if (!RpmUsername.IsValid(normal))
            return null;
        try
        {
            return await SendAsync<RpmPersonByUsername>(HttpMethod.Get,
                $"people/by-username/{Uri.EscapeDataString(normal)}", null, false, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or RpmCommunityRejectedException
                                       or System.Text.Json.JsonException
                                   || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    /// <summary>Sets the reader's description (<see cref="RpmBio"/>); empty removes it. Needs a token.</summary>
    /// <returns>The description as the server keeps it: trimmed, without runs of blank lines.</returns>
    /// <exception cref="RpmBioRefusedException">400: too long, or with a word rpm does not allow (reason
    /// "offensive").</exception>
    public async Task<string> SetBioAsync(string bio, CancellationToken ct = default)
    {
        var token = await RequireTokenAsync(ct);

        using var req = new HttpRequestMessage(HttpMethod.Put, "profile/bio")
        {
            Content = JsonContent.Create(new BioRequest(bio), RpmCommunityJson.Default.BioRequest),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await http.SendAsync(req, ct);

        if (resp.StatusCode == HttpStatusCode.BadRequest)
            throw new RpmBioRefusedException((await ReadRefusalAsync(resp, ct))?.Reason);

        return (await ReadAsync<BioAnswer>(resp, "profile/bio", ct))?.Bio ?? "";
    }

    /// <summary>A write of a username or a display name. A 400 or a 409 is read for the server's reason
    /// and thrown as <see cref="RpmNameRefusedException"/>, so the page can say which.</summary>
    private async Task<RpmProfile> SendNameAsync(
        string path, HttpContent payload, bool forUsername, CancellationToken ct)
    {
        var token = await RequireTokenAsync(ct);

        using var req = new HttpRequestMessage(HttpMethod.Put, path) { Content = payload };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await http.SendAsync(req, ct);

        if (resp.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.BadRequest)
        {
            var said = await ReadRefusalAsync(resp, ct);
            throw new RpmNameRefusedException(forUsername, (int)resp.StatusCode, said?.Reason, said?.NextChangeAt ?? 0);
        }

        return await ReadAsync<RpmProfile>(resp, path, ct)
               ?? throw new InvalidOperationException($"Empty response from {path}.");
    }

    /// <summary>The reason in a refusal's body, or null when the body is not the JSON expected.</summary>
    private static async Task<NameRefusal?> ReadRefusalAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            return await resp.Content.ReadFromJsonAsync(RpmCommunityJson.Default.NameRefusal, ct);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>Replaces the caller's avatar. The bytes are sent as they are. The client resizes the
    /// picture for a review row before calling, because the server stores what it is given and never
    /// re-encodes it.
    /// </summary>
    public async Task<RpmProfile> SetAvatarAsync(
        byte[] image, string contentType = "image/jpeg", CancellationToken ct = default)
    {
        var token = await RequireTokenAsync(ct);

        using var content = new ByteArrayContent(image);
        content.Headers.ContentType = new MediaTypeHeaderValue(contentType);

        using var req = new HttpRequestMessage(HttpMethod.Post, "profile/avatar") { Content = content };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await http.SendAsync(req, ct);
        return await ReadAsync<RpmProfile>(resp, "profile/avatar", ct)
               ?? throw new InvalidOperationException("Empty response from profile/avatar.");
    }

    public async Task<RpmProfile> ClearAvatarAsync(CancellationToken ct = default)
        => await SendAsync<RpmProfile>(HttpMethod.Delete, "profile/avatar", null, true, ct)
           ?? throw new InvalidOperationException("Empty response from profile/avatar.");

    /// <summary>Where somebody's avatar is drawn from, relative to the API base. The stamp is on the
    /// URL, not in a header. A changed picture then has a different address, so nothing has to invalidate
    /// a cache that is already filled.
    /// </summary>
    public static string AvatarPath(string userId, long avatarUpdatedAt = 0)
    {
        var path = $"profiles/{Uri.EscapeDataString(userId)}/avatar";
        return avatarUpdatedAt > 0 ? $"{path}?v={avatarUpdatedAt}" : path;
    }

    // ── reporting ──

    /// <param name="targetType">"album", "review" or "comment".</param>
    /// <param name="targetId">The album id, the review author's id, or the comment id.</param>
    /// <param name="reason">Why: one of <see cref="RpmReportReason.All"/> for a review or a comment. A report
    /// of the album entry itself (wrong title, wrong tracks) sends "album".</param>
    /// <param name="note">As on <see cref="ReportPostAsync"/>.</param>
    public async Task ReportAsync(
        string targetType, string albumId, string targetId, string? reason = null, string? note = null,
        CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Post, "reports",
            JsonContent.Create(
                new ReportRequest(targetType, albumId, targetId, reason, RpmReportReason.Note(note)),
                RpmCommunityJson.Default.ReportRequest), requireToken: true, ct);

    /// <summary>Reports a line on an artist's wall. This is separate from <see cref="ReportAsync"/>,
    /// because it names the artist rather than an album. A report must name one of them, or nobody can
    /// open it.</summary>
    /// <param name="reason">Why, one of <see cref="RpmReportReason.All"/>.</param>
    public async Task ReportWallPostAsync(
        string artistId, string entryId, string? reason = null, string? note = null,
        CancellationToken ct = default)
        => await SendAsync<object>(HttpMethod.Post, "reports",
            JsonContent.Create(
                new WallReportRequest("wallpost", artistId, entryId, reason, RpmReportReason.Note(note)),
                RpmCommunityJson.Default.WallReportRequest), requireToken: true, ct);

    // ── plumbing ──

    private async Task<string> RequireTokenAsync(CancellationToken ct)
        => await accessTokenProvider(ct) ?? throw new InvalidOperationException("Not signed in.");

    /// <summary>One call to the community API. The caller builds the body, for the reason given on
    /// <see cref="RpmCommunityJson"/>.</summary>
    private async Task<T?> SendAsync<T>(
        HttpMethod method, string path, HttpContent? payload, bool requireToken, CancellationToken ct)
    {
        var token = requireToken
            ? await RequireTokenAsync(ct)
            // A read still sends the token when there is one. It is what fills in how this user voted.
            // But a read never demands one.
            : await SafeTokenAsync(ct);

        using var req = new HttpRequestMessage(method, path);
        if (payload is not null) req.Content = payload;
        if (token is { Length: > 0 }) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        // Off the caller's thread from here on. The caller is usually the UI thread, and reading the answer
        // is JSON work of several milliseconds a call: an album page asks for five answers while it fades
        // in. The public methods still finish on the caller's own thread, because their own await is not
        // configured.
        using var resp = await http.SendAsync(req, ct).ConfigureAwait(false);
        return await ReadAsync<T>(resp, path, ct).ConfigureAwait(false);
    }

    /// <summary>The token, if one can be had. If a refresh fails on a read path, the reviews are drawn as
    /// signed out. The page does not fail to draw.</summary>
    private async Task<string?> SafeTokenAsync(CancellationToken ct)
    {
        try
        {
            return await accessTokenProvider(ct);
        }
        catch
        {
            return null;
        }
    }

    private static async Task<T?> ReadAsync<T>(HttpResponseMessage resp, string path, CancellationToken ct)
    {
        // Nothing there is an answer, not a failure: no review written, no album entry, no avatar.
        if (resp.StatusCode == HttpStatusCode.NotFound) return default;
        if (resp.StatusCode == HttpStatusCode.NoContent) return default;

        if (resp.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden
                            or HttpStatusCode.RequestEntityTooLarge)
            throw new RpmCommunityRejectedException(await resp.Content.ReadAsStringAsync(ct));

        // A post or a reply sent with "check" that may offend. The body says so; a 422 without that is
        // left to the general failure below.
        if ((int)resp.StatusCode == RpmMayOffendException.Status
            && await ReadMayOffendAsync(resp, ct) is { MayOffend: true } held)
            throw new RpmMayOffendException(held.Words ?? []);

        resp.EnsureSuccessStatusCode();

        if (typeof(T) == typeof(object)) return default;
        if (resp.Content.Headers.ContentLength == 0) return default;

        return await resp.Content.ReadFromJsonAsync(Answer<T>(), ct);
    }

    private static async Task<MayOffendAnswer?> ReadMayOffendAsync(HttpResponseMessage resp, CancellationToken ct)
    {
        try
        {
            return await resp.Content.ReadFromJsonAsync(RpmCommunityJson.Default.MayOffendAnswer, ct);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or NotSupportedException)
        {
            return null;
        }
    }
    // ── request shapes ────────────────────────────────────────────────
    //
    // These are named types, not anonymous objects. A published build is Native AOT, and it cannot
    // describe an anonymous type. The field names on the wire come from the camelCase policy on the
    // context below.

    private sealed record AlbumResolveRequest(
        string? Artist,
        string Title,
        int Year,
        string? Catno,
        string? DiscogsReleaseId,
        int TrackCount,
        string? MusicBrainzReleaseId,
        string? MusicBrainzReleaseGroupId,
        string? Barcode,
        string? DiscId);

    private sealed record AlbumLinkRequest(
        string? Artist,
        string Title,
        int Year,
        string? Catno,
        string? DiscogsReleaseId,
        string? MusicBrainzReleaseId,
        string? MusicBrainzReleaseGroupId,
        string? Barcode,
        string? DiscId);

    private sealed record ReviewRequest(int Rating, string? Body);

    private sealed record VoteRequest(int Value);

    /// <summary>A comment, and a wall post: both are one piece of text.</summary>
    private sealed record BodyRequest(string? Body);

    private sealed record ArtistResolveRequest(string Name, string? MusicBrainzArtistId);

    private sealed record DisplayNameRequest(string DisplayName);

    // A report leaves out a reason or a note it does not have, rather than sending null.

    private sealed record ReportRequest(
        string TargetType, string AlbumId, string TargetId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note);

    private sealed record WallReportRequest(
        string TargetType, string ArtistId, string TargetId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note);

    private sealed record PostReportRequest(
        string TargetType, string OwnerId, string PostId, string TargetId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reason,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note);

    /// <param name="Check">True asks the server to hold back a post that may offend. Left out when
    /// false, as an older server expects.</param>
    private sealed record NewPostRequest(
        string Body, RpmSong? Song,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Check = null,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RpmRecommend? Recommend = null);

    private sealed record FavoritesSharingRequest(bool SharesFavorites);

    private sealed record FavoritesRequest(IReadOnlyList<RpmFavoriteChange> Items);

    private sealed record FavoritesStored(int Stored);

    private sealed record NewReplyRequest(
        string Body, string? ParentId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? Check = null);

    /// <summary>A report of a person. The post that led to it is left out when there is none.</summary>
    private sealed record UserReportRequest(
        string TargetType,
        string TargetId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OwnerId,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PostId,
        string Reason,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Note = null);

    private sealed record UsernameRequest(string Username);

    private sealed record BioRequest(string Bio);

    /// <summary>The answer to a new description: the text as the server keeps it.</summary>
    private sealed record BioAnswer(string? Bio);

    /// <summary>The body of a refused name: the server's reason, and for a display name changed too soon,
    /// when it may be changed again.</summary>
    private sealed record NameRefusal(string? Reason, long NextChangeAt = 0);

    /// <summary>The body of a 422 for a checked post or reply.</summary>
    private sealed record MayOffendAnswer(bool MayOffend, IReadOnlyList<string>? Words = null);

    private sealed record UpToRequest(string UpTo);

    private sealed record BannerSourceRequest(string Source);

    private sealed record BadgesRequest(IReadOnlyList<string> Unlocked, string Badge, string BadgeColour);

    private sealed record SharingRequest(bool SharesListening);

    private sealed record PresenceSharingRequest(bool SharesPresence);

    private sealed record GlowRequest(bool Glow);

    private sealed record GroundRequest(string Ground);

    /// <summary>The shape of the answer. It is looked up here, rather than passed at each call.
    /// <see cref="RpmCloudClient"/> has the same method, and it explains what this costs.</summary>
    private static JsonTypeInfo<T> Answer<T>() =>
        RpmCommunityJson.Default.GetTypeInfo(typeof(T)) as JsonTypeInfo<T>
        ?? throw new InvalidOperationException(
            $"{typeof(T).Name} is not listed in {nameof(RpmCommunityJson)}, so it cannot be read.");

    /// <summary>Every shape this client sends or reads, as the source generator describes them.</summary>
    [JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
    [JsonSerializable(typeof(AlbumResolveRequest))]
    [JsonSerializable(typeof(AlbumLinkRequest))]
    [JsonSerializable(typeof(ReviewRequest))]
    [JsonSerializable(typeof(VoteRequest))]
    [JsonSerializable(typeof(BodyRequest))]
    [JsonSerializable(typeof(ArtistResolveRequest))]
    [JsonSerializable(typeof(DisplayNameRequest))]
    [JsonSerializable(typeof(ReportRequest))]
    [JsonSerializable(typeof(WallReportRequest))]
    [JsonSerializable(typeof(PostReportRequest))]
    [JsonSerializable(typeof(NewPostRequest))]
    [JsonSerializable(typeof(NewReplyRequest))]
    [JsonSerializable(typeof(UserReportRequest))]
    [JsonSerializable(typeof(UsernameRequest))]
    [JsonSerializable(typeof(BioRequest))]
    [JsonSerializable(typeof(BioAnswer))]
    [JsonSerializable(typeof(NameRefusal))]
    [JsonSerializable(typeof(MayOffendAnswer))]
    [JsonSerializable(typeof(RpmNameAvailability))]
    [JsonSerializable(typeof(RpmPersonByUsername))]
    [JsonSerializable(typeof(UpToRequest))]
    [JsonSerializable(typeof(BannerSourceRequest))]
    [JsonSerializable(typeof(BadgesRequest))]
    [JsonSerializable(typeof(SharingRequest))]
    [JsonSerializable(typeof(GroundRequest))]
    [JsonSerializable(typeof(FavoritesSharingRequest))]
    [JsonSerializable(typeof(PresenceSharingRequest))]
    [JsonSerializable(typeof(GlowRequest))]
    [JsonSerializable(typeof(FavoritesRequest))]
    [JsonSerializable(typeof(FavoritesStored))]
    [JsonSerializable(typeof(RpmAuthoredReplyPage))]
    [JsonSerializable(typeof(RpmFavorites))]
    [JsonSerializable(typeof(RpmFavoriteSongs))]
    [JsonSerializable(typeof(RpmFavoriteAlbums))]
    [JsonSerializable(typeof(RpmFavoriteStations))]
    [JsonSerializable(typeof(RpmRecommend))]
    [JsonSerializable(typeof(RpmSong))]
    [JsonSerializable(typeof(RpmReply))]
    [JsonSerializable(typeof(RpmReplies))]
    [JsonSerializable(typeof(RpmFriends))]
    [JsonSerializable(typeof(RpmPeople))]
    [JsonSerializable(typeof(RpmNoticePage))]
    [JsonSerializable(typeof(RpmUnread))]
    [JsonSerializable(typeof(IReadOnlyList<RpmTrackPlays>))]
    [JsonSerializable(typeof(RpmAlbum))]
    [JsonSerializable(typeof(RpmArtist))]
    [JsonSerializable(typeof(RpmFeedPage))]
    [JsonSerializable(typeof(RpmPersonProfile))]
    [JsonSerializable(typeof(RpmPost))]
    [JsonSerializable(typeof(RpmComment))]
    [JsonSerializable(typeof(RpmProfile))]
    [JsonSerializable(typeof(RpmReview))]
    [JsonSerializable(typeof(RpmReviewPage))]
    [JsonSerializable(typeof(RpmWallEntry))]
    [JsonSerializable(typeof(List<RpmAlbum>))]
    [JsonSerializable(typeof(List<RpmAlbumAlias>))]
    [JsonSerializable(typeof(List<RpmComment>))]
    [JsonSerializable(typeof(List<RpmTrackPlays>))]
    [JsonSerializable(typeof(List<RpmWallEntry>))]
    private sealed partial class RpmCommunityJson : JsonSerializerContext;

}
