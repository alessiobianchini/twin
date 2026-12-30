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
using Twin.Mcp.Productivity.Google;
using Twin.Mcp.Productivity.Microsoft;

namespace Twin.Mcp.Productivity.Tests;

/// <summary>search_emails through the real providers, over a fake HTTP server.</summary>
public class SearchEmailsTests
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    private sealed class FakeServer(Func<Uri, string> answer) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(answer(request.RequestUri!), Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => handler;
    }

    private sealed class OneAccount(string provider, IProductivityProvider client) : IAccountRegistry
    {
        public Task<IReadOnlyList<AccountInfo>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AccountInfo>>([new("personal", provider, "me@example.com")]);

        public Task<IProductivityProvider> GetProviderAsync(AccountInfo account, CancellationToken cancellationToken) => Task.FromResult(client);
    }

    private static ProductivityTools Tools(string provider, IProductivityProvider client) =>
        new(new OneAccount(provider, client), Options.Create(new ProductivityOptions { TimeZone = "Europe/Rome" }), TimeProvider.System);

    private static ProductivityTools Gmail(FakeServer server)
    {
        var initializer = new BaseClientService.Initializer { HttpClientFactory = new FakeFactory(server) };
        return Tools("google", new GoogleProvider(new GmailService(initializer), new CalendarService(initializer), new TasksService(initializer), Rome));
    }

    private static ProductivityTools Outlook(FakeServer server) =>
        Tools("microsoft", new GraphProvider(new GraphServiceClient(new HttpClient(server))));

    private static string? Parameter(Uri uri, string name) => System.Web.HttpUtility.ParseQueryString(uri.Query)[name];

    [Fact]
    public async Task Gmail_searches_received_mail_by_sender_words_and_whole_local_days()
    {
        var server = new FakeServer(uri => uri.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal)
            ? """{"messages":[{"id":"m1"}]}"""
            : """{"id":"m1","internalDate":"1796000000000","snippet":"See attached","payload":{"headers":[{"name":"From","value":"Jane Roe <jane@example.com>"},{"name":"Subject","value":"Invoice"}]}}""");

        var json = await Gmail(server).SearchEmailsAsync("invoice december", "jane", "2026-12-01", "2026-12-03", 5);

        // Rome is UTC+1: from Dec 1 00:00 to Dec 4 00:00 local, the end excluded.
        var after = new DateTimeOffset(2026, 11, 30, 23, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        var before = new DateTimeOffset(2026, 12, 3, 23, 0, 0, TimeSpan.Zero).ToUnixTimeSeconds();
        Assert.Equal($"invoice december from:(jane) after:{after} before:{before} -in:sent -in:drafts", Parameter(server.Requests[0], "q"));
        Assert.Equal("5", Parameter(server.Requests[0], "maxResults"));
        Assert.Null(Parameter(server.Requests[0], "labelIds")); // archived mail counts too

        using var doc = JsonDocument.Parse(json);
        var mail = Assert.Single(doc.RootElement.EnumerateArray());
        Assert.Equal(("m1", "Invoice", "Jane Roe <jane@example.com>"),
            (mail.GetProperty("id").GetString(), mail.GetProperty("subject").GetString(), mail.GetProperty("from").GetString()));
    }

    // The words come from the model, which may have read them in an email: they must not become search operators.
    [Theory]
    [InlineData("in:sent invoice", "in sent invoice")]
    [InlineData("-invoice OR \"secret plan\"", "invoice or secret plan")]
    [InlineData("{a b} (c) from:jane@example.com", "a b c from jane@example.com")]
    [InlineData("perché l'ora", "perché l'ora")]
    public async Task Search_operators_are_read_as_plain_words(string words, string expected)
    {
        var server = new FakeServer(_ => "{}");

        await Gmail(server).SearchEmailsAsync(words);

        Assert.Equal($"{expected} -in:sent -in:drafts", Parameter(server.Requests[0], "q"));
    }

    [Theory]
    [InlineData(null, null, null, null)]
    [InlineData(" :() ", null, null, null)]
    [InlineData(null, null, "2026-12-01", null)]
    [InlineData("invoice", null, "yesterday", null)]
    [InlineData("invoice", null, "2026-12-03", "2026-12-01")]
    public async Task A_search_without_words_or_with_wrong_dates_is_reported_to_the_model(string? words, string? from, string? since, string? until)
    {
        var server = new FakeServer(_ => "{}");

        await Assert.ThrowsAsync<McpException>(() => Gmail(server).SearchEmailsAsync(words, from, since, until));

        Assert.Empty(server.Requests);
    }

    [Fact]
    public async Task Outlook_searches_the_inbox_with_every_term_required()
    {
        var server = new FakeServer(_ => """{"value":[{"id":"g1","subject":"Invoice","receivedDateTime":"2026-12-02T10:00:00Z","isRead":true,"bodyPreview":"See attached","from":{"emailAddress":{"name":"Jane Roe","address":"jane@example.com"}}}]}""");

        var json = await Outlook(server).SearchEmailsAsync("invoice", "jane roe", "2026-12-01", "2026-12-03", 5);

        var uri = Assert.Single(server.Requests);
        Assert.EndsWith("/me/mailFolders/inbox/messages", uri.AbsolutePath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("\"invoice AND from:jane AND from:roe AND received>=2026-12-01 AND received<=2026-12-03\"", Parameter(uri, "$search"));
        Assert.Null(Parameter(uri, "$orderby")); // Graph refuses it together with $search
        Assert.Contains("\"id\":\"g1\"", json);
    }
}
