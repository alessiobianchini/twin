using System.Net;
using System.Text;
using Google.Apis.Calendar.v3;
using Google.Apis.Gmail.v1;
using Google.Apis.Http;
using Google.Apis.Services;
using Google.Apis.Tasks.v1;
using Microsoft.Graph;
using Twin.Mcp.Productivity.Google;
using Twin.Mcp.Productivity.Microsoft;

namespace Twin.Mcp.Productivity.Tests;

/// <summary>The real providers over a fake HTTP server: only the requests they build and how they read the answers are checked.</summary>
public class SentEmailProviderTests
{
    private static readonly DateTimeOffset From = new(2026, 11, 30, 23, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To = new(2026, 12, 3, 23, 0, 0, TimeSpan.Zero);

    private sealed class FakeServer(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/json"),
            });
        }
    }

    private sealed class FakeFactory(HttpMessageHandler handler) : HttpClientFactory
    {
        protected override HttpMessageHandler CreateHandler(CreateHttpClientArgs args) => handler;
    }

    private static string Base64Url(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static GoogleProvider Gmail(FakeServer server)
    {
        var initializer = new BaseClientService.Initializer { HttpClientFactory = new FakeFactory(server) };
        return new GoogleProvider(new GmailService(initializer), new CalendarService(initializer), new TasksService(initializer), TimeZoneInfo.Utc);
    }

    [Fact]
    public async Task Gmail_asks_only_for_the_sent_label_in_the_range_and_reads_the_plain_text()
    {
        var server = new FakeServer(request => request.RequestUri!.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal)
            ? """{"messages":[{"id":"m1"},{"id":"m2"}]}"""
            : "{\"id\":\"" + request.RequestUri.Segments[^1] + "\",\"internalDate\":\"1796000000000\",\"payload\":{\"mimeType\":\"text/plain\",\"headers\":[{\"name\":\"Subject\",\"value\":\"Oggetto\"}],\"body\":{\"data\":\"" + Base64Url("Testo del messaggio") + "\"}}}");

        var mails = await Gmail(server).ListSentEmailsAsync(From, To, 10, CancellationToken.None);

        var list = server.Requests[0];
        Assert.Equal("SENT", System.Web.HttpUtility.ParseQueryString(list.Query)["labelIds"]);
        Assert.Equal($"after:{From.ToUnixTimeSeconds()} before:{To.ToUnixTimeSeconds()}", System.Web.HttpUtility.ParseQueryString(list.Query)["q"]);
        Assert.Equal("10", System.Web.HttpUtility.ParseQueryString(list.Query)["maxResults"]);
        Assert.Equal(["m1", "m2"], mails.Select(m => m.Id));
        Assert.Equal("Testo del messaggio", mails[0].Body);
        Assert.Equal("Oggetto", mails[0].Subject);
        Assert.Equal(DateTimeOffset.FromUnixTimeMilliseconds(1796000000000), mails[0].SentAt);
    }

    [Fact]
    public async Task Gmail_follows_pages_but_stops_at_the_maximum()
    {
        var server = new FakeServer(request => request.RequestUri!.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal)
            ? (request.RequestUri.Query.Contains("pageToken=p2", StringComparison.Ordinal)
                ? """{"messages":[{"id":"m3"},{"id":"m4"}]}"""
                : """{"messages":[{"id":"m1"},{"id":"m2"}],"nextPageToken":"p2"}""")
            : $$"""{"id":"{{request.RequestUri.Segments[^1]}}","internalDate":"1796000000000","snippet":"x"}""");

        var mails = await Gmail(server).ListSentEmailsAsync(From, To, 3, CancellationToken.None);

        Assert.Equal(["m1", "m2", "m3"], mails.Select(m => m.Id));
        Assert.Equal("3", System.Web.HttpUtility.ParseQueryString(server.Requests[0].Query)["maxResults"]);
    }

    [Fact]
    public async Task Gmail_mail_without_plain_text_gives_no_text_because_the_preview_may_hold_other_peoples_words()
    {
        var server = new FakeServer(request => request.RequestUri!.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal)
            ? """{"messages":[{"id":"m1"}]}"""
            : """{"id":"m1","internalDate":"1796000000000","snippet":"Ok. On Mon Jane wrote: my sister is ill","payload":{"mimeType":"text/html","body":{"data":"PGI-eDwvYj4"}}}""");

        var mails = await Gmail(server).ListSentEmailsAsync(From, To, 10, CancellationToken.None);

        Assert.Equal("", Assert.Single(mails).Body);
    }

    [Fact]
    public async Task Gmail_page_size_never_exceeds_the_api_limit()
    {
        var server = new FakeServer(_ => "{}");

        await Gmail(server).ListSentEmailsAsync(From, To, 200, CancellationToken.None);

        // 100 is the API default, which the client leaves out of the URL.
        Assert.Contains(System.Web.HttpUtility.ParseQueryString(server.Requests[0].Query)["maxResults"], new string?[] { null, "100" });
    }

    private static GraphProvider Graph(FakeServer server) => new(new GraphServiceClient(new HttpClient(server)));

    [Fact]
    public async Task Graph_reads_only_the_sent_folder_in_the_range_newest_first()
    {
        var server = new FakeServer(_ => """{"value":[{"id":"g1","subject":"Ciao","sentDateTime":"2026-12-02T10:00:00Z","body":{"contentType":"text","content":"Testo"}}]}""");

        var mails = await Graph(server).ListSentEmailsAsync(From, To, 10, CancellationToken.None);

        var url = Uri.UnescapeDataString(server.Requests[0].ToString());
        Assert.Contains("/me/mailFolders/sentitems/messages", url, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("sentDateTime ge 2026-11-30T23:00:00Z and sentDateTime lt 2026-12-03T23:00:00Z", url);
        Assert.Contains("sentDateTime desc", url);
        Assert.Contains("$top=10", url);
        var mail = Assert.Single(mails);
        Assert.Equal(("g1", "Ciao", "Testo"), (mail.Id, mail.Subject, mail.Body));
        Assert.Equal(new DateTimeOffset(2026, 12, 2, 10, 0, 0, TimeSpan.Zero), mail.SentAt);
    }

    [Fact]
    public async Task Graph_follows_the_next_link_but_stops_at_the_maximum()
    {
        const string next = "https://graph.microsoft.com/v1.0/me/mailFolders/sentitems/messages?$skiptoken=abc";
        var server = new FakeServer(request => request.RequestUri!.ToString().Contains("skiptoken", StringComparison.Ordinal)
            ? """{"value":[{"id":"g3","subject":"c","sentDateTime":"2026-12-01T10:00:00Z","body":{"content":"c"}},{"id":"g4","subject":"d","sentDateTime":"2026-12-01T09:00:00Z","body":{"content":"d"}}]}"""
            : """{"value":[{"id":"g1","subject":"a","sentDateTime":"2026-12-02T10:00:00Z","body":{"content":"a"}},{"id":"g2","subject":"b","sentDateTime":"2026-12-02T09:00:00Z","body":{"content":"b"}}],"@odata.nextLink":"NEXT"}""".Replace("NEXT", next));

        var mails = await Graph(server).ListSentEmailsAsync(From, To, 3, CancellationToken.None);

        Assert.Equal(["g1", "g2", "g3"], mails.Select(m => m.Id));
        Assert.Equal(2, server.Requests.Count);
    }
}
