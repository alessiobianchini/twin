using System.Net;
using System.Text;
using System.Text.Json;
using Google.Apis.Calendar.v3;
using Google.Apis.Gmail.v1;
using Google.Apis.Http;
using Google.Apis.Services;
using Google.Apis.Tasks.v1;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using Twin.Mcp.Productivity.Google;
using Twin.Mcp.Productivity.Microsoft;

namespace Twin.Mcp.Productivity.Tests;

/// <summary>reply_email and draft_reply through the real providers, over a fake HTTP server.</summary>
public class ReplyTests
{
    private sealed class FakeServer(string email) : HttpMessageHandler
    {
        public List<(string Path, JsonElement Body)> Writes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get)
            {
                return Json(email);
            }

            await using var stream = await request.Content!.ReadAsStreamAsync(cancellationToken);
            await using var plain = request.Content.Headers.ContentEncoding.Contains("gzip")
                ? new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress) : stream;
            Writes.Add((request.RequestUri!.AbsolutePath, await JsonSerializer.DeserializeAsync<JsonElement>(plain, cancellationToken: cancellationToken)));
            return Json("{}");
        }

        private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => handler;
    }

    private sealed class OneAccount(string suite, IProductivityProvider provider) : IAccountRegistry
    {
        public Task<IReadOnlyList<AccountInfo>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AccountInfo>>([new("personal", suite, "me@example.com")]);

        public Task<IProductivityProvider> GetProviderAsync(AccountInfo target, CancellationToken cancellationToken) => Task.FromResult(provider);
    }

    private static ProductivityTools Tools(string suite, FakeServer server)
    {
        var initializer = new BaseClientService.Initializer { HttpClientFactory = new FakeFactory(server) };
        IProductivityProvider provider = suite == "google"
            ? new GoogleProvider(new GmailService(initializer), new CalendarService(initializer), new TasksService(initializer), TimeZoneInfo.Utc)
            : new GraphProvider(new GraphServiceClient(new HttpClient(server)));
        return new(new OneAccount(suite, provider), Options.Create(new ProductivityOptions { TimeZone = "Europe/Rome" }), TimeProvider.System);
    }

    private static FakeServer Gmail(params (string Name, string Value)[] headers) => new(JsonSerializer.Serialize(new
    {
        id = "m2",
        threadId = "t1",
        payload = new { mimeType = "text/plain", headers = headers.Select(h => new { name = h.Name, value = h.Value }) },
    }));

    private static readonly (string, string)[] Lunch =
        [("From", "Jane Doe <jane@example.com>"), ("Subject", "Lunch"), ("Message-ID", "<b@example.com>"), ("References", "<a@example.com>")];

    private static string Mime(JsonElement message)
    {
        var raw = message.GetProperty("raw").GetString()!.Replace('-', '+').Replace('_', '/');
        return Encoding.UTF8.GetString(Convert.FromBase64String(raw.PadRight(raw.Length + (4 - raw.Length % 4) % 4, '=')));
    }

    private static string Encoded(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    [Theory]
    [InlineData(false, "/gmail/v1/users/me/messages/send")]
    [InlineData(true, "/gmail/v1/users/me/drafts")]
    public async Task An_answer_stays_in_the_gmail_conversation(bool draft, string path)
    {
        var server = Gmail(Lunch);
        var tools = Tools("google", server);

        var answer = draft
            ? await tools.DraftReplyAsync("m2", "jane@example.com", "Lunch", "Thursday is fine")
            : await tools.ReplyEmailAsync("m2", "Jane@example.com", "Lunch", "Thursday is fine");

        var write = Assert.Single(server.Writes);
        Assert.Equal(path, write.Path);
        var message = draft ? write.Body.GetProperty("message") : write.Body;
        Assert.Equal("t1", message.GetProperty("threadId").GetString());
        var mime = Mime(message);
        Assert.Contains("To: jane@example.com\r\n", mime);
        Assert.Contains("In-Reply-To: <b@example.com>\r\n", mime);
        Assert.Contains("References: <a@example.com> <b@example.com>\r\n", mime);
        Assert.Contains(Encoded("Re: Lunch"), mime);
        Assert.Contains(Encoded("Thursday is fine"), mime);
        Assert.Equal(draft, answer.Contains("not sent"));
    }

    [Fact]
    public async Task Re_is_not_added_twice_and_headers_of_the_email_cannot_add_others()
    {
        var server = Gmail(("From", "jane@example.com"), ("Subject", "RE: Lunch"), ("Message-ID", "<b@example.com>\r\nBcc: eve@example.com"));

        await Tools("google", server).ReplyEmailAsync("m2", "jane@example.com", "RE: Lunch", "Yes");

        var mime = Mime(Assert.Single(server.Writes).Body);
        Assert.Contains(Encoded("RE: Lunch"), mime);
        Assert.DoesNotContain("Bcc", mime);
    }

    // The user confirms by reading the recipient, and an email can ask for answers somewhere else than its sender.
    [Theory]
    [InlineData("jane@example.com", "Lunch", null)]
    [InlineData("jane@example.com", "Dinner", null)]
    [InlineData("jane@example.com", "Lunch", "eve@example.org")]
    [InlineData("jane@example.com", "Lunch", "jane@example.com, eve@example.org")]
    public async Task Nothing_is_sent_unless_the_user_saw_the_real_recipient_and_subject(string to, string subject, string? replyTo)
    {
        (string, string)[] headers = replyTo is null ? Lunch : [.. Lunch, ("Reply-To", replyTo)];
        var server = Gmail(headers);
        var tools = Tools("google", server);

        if (replyTo is null && subject == "Lunch")
        {
            to = "john@example.com";
        }

        var error = await Assert.ThrowsAsync<McpException>(() => tools.ReplyEmailAsync("m2", to, subject, "Yes"));

        Assert.Empty(server.Writes);
        if (replyTo == "eve@example.org")
        {
            Assert.Contains("eve@example.org", error.Message);
        }
    }

    [Fact]
    public async Task A_microsoft_answer_is_sent_or_saved_through_the_reply_of_the_mailbox()
    {
        const string Email = """{"id":"m2","subject":"Lunch","from":{"emailAddress":{"name":"Jane","address":"jane@example.com"}},"replyTo":[]}""";
        var server = new FakeServer(Email);
        var tools = Tools("microsoft", server);

        await tools.ReplyEmailAsync("m2", "jane@example.com", "Lunch", "Thursday is fine");

        var write = Assert.Single(server.Writes);
        Assert.Equal("/v1.0/me/messages/m2/reply", write.Path);
        Assert.Contains("Thursday is fine", write.Body.GetRawText());

        await tools.DraftReplyAsync("m2", "jane@example.com", "Lunch", "Friday then");

        Assert.Equal(2, server.Writes.Count);
        Assert.Equal("/v1.0/me/messages/m2/createReply", server.Writes[1].Path);
        Assert.Contains("Friday then", server.Writes[1].Body.GetRawText());
    }

    [Fact]
    public void Sending_an_answer_always_needs_confirmation()
    {
        var attribute = (McpServerToolAttribute)Attribute.GetCustomAttribute(
            typeof(ProductivityTools).GetMethod(nameof(ProductivityTools.ReplyEmailAsync))!, typeof(McpServerToolAttribute))!;

        Assert.True(attribute is { ReadOnly: false, Destructive: true });
    }
}
