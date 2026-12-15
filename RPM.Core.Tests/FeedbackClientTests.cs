using System.Net;
using System.Text.Json;
using RPM.Core.Cloud;

namespace RPM.Core.Tests;

/// <summary>Send feedback files a ticket and answers with it; Your tickets reads the account's
/// tickets, and any failure is null, never an empty list.</summary>
public class FeedbackClientTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Seen { get; private set; }
        public string? Body { get; private set; }
        public int Calls { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            Seen = request;
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            return answer(request);
        }
    }

    private static (RpmCloudClient Client, Handler Handler) Client(string? token, Func<HttpRequestMessage, HttpResponseMessage> answer)
    {
        var handler = new Handler(answer);
        var http = new HttpClient(handler) { BaseAddress = new Uri("https://api.test/") };
        return (new RpmCloudClient(http, http, _ => Task.FromResult(token)), handler);
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") };

    private static readonly FeedbackReport Report = FeedbackReport.Full(
        "question", "cloud", "Can I upload FLAC files?", "mac", "0.1.17", "macOS 26.5", "arm64",
        "install-1", "said boot: app ctor", null, 638_000_000_000_000_000, "jan@example.com");

    [Fact]
    public async Task Send_feedback_reads_ticket_answer()
    {
        var (client, handler) = Client(null, _ => Json(
            """{"errorId":"t_0123456789abcdef01234567","ticketId":"t_0123456789abcdef01234567","number":12}"""));

        var sent = await client.SendFeedbackAsync(Report);

        Assert.Equal(new SentTicket("t_0123456789abcdef01234567", 12), sent);
        Assert.Equal("https://api.test/errors/feedback", handler.Seen!.RequestUri!.ToString());
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Equal("question", body.RootElement.GetProperty("kind").GetString());
        Assert.Equal("jan@example.com", body.RootElement.GetProperty("replyTo").GetString());
        Assert.Equal("full", body.RootElement.GetProperty("scope").GetString());
    }

    [Fact]
    public async Task Send_feedback_null_when_refused_or_offline()
    {
        var (refused, _) = Client(null, _ => Json("""{"error":"message"}""", HttpStatusCode.BadRequest));
        var (offline, _) = Client(null, _ => throw new HttpRequestException("offline"));

        Assert.Null(await refused.SendFeedbackAsync(Report));
        Assert.Null(await offline.SendFeedbackAsync(Report));
    }

    [Fact]
    public async Task Get_tickets_parses_list()
    {
        var (client, handler) = Client("token-1", _ => Json("""
            [{"ticketId":"t_0123456789abcdef01234567","number":12,"title":"Can I upload FLAC files?","status":"answered","updatedAt":"2026-12-15T14:00:00+00:00"},
             {"ticketId":"t_89abcdef0123456701234567","number":9,"title":"The record keeps spinning.","status":"new","updatedAt":"2026-12-14T09:30:00+00:00"}]
            """));

        var tickets = await client.GetTicketsAsync(CancellationToken.None);

        Assert.Equal("https://api.test/tickets", handler.Seen!.RequestUri!.ToString());
        Assert.Equal(HttpMethod.Get, handler.Seen.Method);
        Assert.Equal("token-1", handler.Seen.Headers.Authorization!.Parameter);
        Assert.Equal(
            [
                new TicketSummary("t_0123456789abcdef01234567", 12, "Can I upload FLAC files?", "answered", new DateTimeOffset(2026, 12, 15, 14, 0, 0, TimeSpan.Zero)),
                new TicketSummary("t_89abcdef0123456701234567", 9, "The record keeps spinning.", "new", new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero)),
            ],
            tickets);
    }

    [Fact]
    public async Task Get_tickets_empty_when_there_are_none()
    {
        var (client, _) = Client("token-1", _ => Json("[]"));

        Assert.Empty((await client.GetTicketsAsync(CancellationToken.None))!);
    }

    /// <summary>An error is not "no tickets": the window says the list could not be loaded.</summary>
    [Fact]
    public async Task Get_tickets_null_on_failure()
    {
        var (failed, _) = Client("token-1", _ => Json("{}", HttpStatusCode.InternalServerError));
        var (offline, _) = Client("token-1", _ => throw new HttpRequestException("offline"));
        var (garbled, _) = Client("token-1", _ => Json("<html>"));
        var (signedOut, handler) = Client(null, _ => Json("[]"));

        Assert.Null(await failed.GetTicketsAsync(CancellationToken.None));
        Assert.Null(await offline.GetTicketsAsync(CancellationToken.None));
        Assert.Null(await garbled.GetTicketsAsync(CancellationToken.None));
        Assert.Null(await signedOut.GetTicketsAsync(CancellationToken.None));
        Assert.Equal(0, handler.Calls);
    }
}
