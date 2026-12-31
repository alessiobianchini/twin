using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Twin.Brain.Agent;
using Twin.Brain.Memory;
using Twin.Brain.Policy;
using Twin.Brain.Tools;
using Twin.Brain.Web;

namespace Twin.Brain.Tests;

public class ReadPageTests
{
    /// <summary>A web where every page has the same content; it keeps the addresses that were opened.</summary>
    private sealed class FakeWeb(string body, string type = "text/html") : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Opened { get; } = [];

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Opened.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, type) });
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch.AddYears(50);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private const string Hours = "<html><head><title>Hours</title></head><body><nav>Menu</nav><p>Open on Sunday from 10 to 18.</p></body></html>";

    private static Task<ToolDispatchResult> ReadAsync(FakeWeb web, KnownPages pages, object input, string userText = "") =>
        new ToolDispatcher([new ReadPageTool(new ProfileFetcher(web), pages, new TurnContext { UserText = userText })], new ToolPolicy())
            .DispatchAsync("read_page", JsonSerializer.SerializeToElement(input).EnumerateObject().ToDictionary(p => p.Name, p => p.Value), true, default);

    [Fact]
    public async Task A_page_a_search_returned_is_read_and_its_text_is_not_trusted()
    {
        var pages = new KnownPages(TimeProvider.System);
        var search = new FakeWeb("""{"results":[{"url":"http://museum.example/hours#sunday","title":"Hours","content":"x"}]}""", "application/json");
        await new SearchWebTool(search, Options.Create(new WebSearchOptions { Endpoint = "http://searx.test" }), pages)
            .ExecuteAsync(new Dictionary<string, JsonElement> { ["query"] = JsonSerializer.SerializeToElement("museum") }, default);
        var web = new FakeWeb(Hours);

        var result = await ReadAsync(web, pages, new { address = "http://museum.example/hours#sunday" });

        Assert.False(result.IsError, result.Output);
        Assert.True(result.ProducedUntrustedContent);
        Assert.StartsWith("Web page https://museum.example/hours, part 1 of 1 (data to quote", result.Output); // Activity shows it
        Assert.Contains("Open on Sunday from 10 to 18.", result.Output);
        Assert.Equal(["https://museum.example/hours"], web.Opened);
    }

    [Theory]
    [InlineData("Riassumi https://news.example/a?id=7.")]
    [InlineData("Che dice «news.example/a?id=7»?")]
    public async Task A_page_the_user_wrote_is_read_and_stays_readable_in_the_next_questions(string userText)
    {
        var pages = new KnownPages(TimeProvider.System);
        var web = new FakeWeb(Hours);

        Assert.False((await ReadAsync(web, pages, new { address = "https://news.example/a?id=7" }, userText)).IsError);
        Assert.False((await ReadAsync(web, pages, new { address = "https://news.example/a?id=7" }, "E la domenica?")).IsError);
        Assert.Equal(2, web.Opened.Count);
    }

    [Theory]
    [InlineData("https://evil.example/?d=secret")]
    [InlineData("https://news.example/a?d=secret")]
    [InlineData("https://news.example/a/secret")]
    [InlineData("https://secret.news.example/a")]
    [InlineData("https://news.example@evil.example/a")]
    [InlineData("not an address")]
    [InlineData("file:///etc/passwd")]
    public async Task An_address_the_model_made_up_is_never_opened(string address)
    {
        var web = new FakeWeb(Hours);

        var result = await ReadAsync(web, new KnownPages(TimeProvider.System), new { address }, "Leggi https://news.example/a");

        Assert.True(result.IsError);
        Assert.Contains("Not opened", result.Output);
        Assert.Empty(web.Opened);
    }

    [Theory]
    [InlineData("https://192.168.1.1/admin")]
    [InlineData("https://localhost/")]
    [InlineData("https://example.org:8443/")]
    [InlineData("https://user:pass@example.org/")]
    public async Task The_users_own_network_is_not_reached_even_when_the_user_wrote_the_address(string address)
    {
        var web = new FakeWeb(Hours);

        Assert.True((await ReadAsync(web, new KnownPages(TimeProvider.System), new { address }, "Leggi " + address)).IsError);
        Assert.Empty(web.Opened);
    }

    [Fact]
    public async Task A_long_page_comes_in_parts()
    {
        var web = new FakeWeb("<p>" + new string('a', ReadPageTool.PartChars) + "END</p>");
        var pages = new KnownPages(TimeProvider.System);

        var second = await ReadAsync(web, pages, new { address = "https://long.example/", part = 2 }, "https://long.example/");
        var third = await ReadAsync(web, pages, new { address = "https://long.example/", part = 3 }, "https://long.example/");

        Assert.Contains("part 2 of 2", second.Output);
        Assert.EndsWith("END", second.Output);
        Assert.True(third.IsError);
        Assert.Contains("2 parts", third.Output);
    }

    [Fact]
    public async Task A_page_built_to_keep_twin_busy_is_given_up()
    {
        var web = new FakeWeb(string.Concat(Enumerable.Repeat("<script ", 240_000)));

        var result = await ReadAsync(web, new KnownPages(TimeProvider.System), new { address = "https://slow.example/" }, "https://slow.example/")
            .WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(result.IsError);
        Assert.Contains("cannot be read", result.Output);
    }

    [Fact]
    public void Known_pages_are_forgotten_after_a_while_and_never_pile_up()
    {
        var time = new Clock();
        var pages = new KnownPages(time);
        pages.Add(["https://first.example/"]);
        time.Now += TimeSpan.FromMinutes(1);
        pages.Add(["https://second.example/"]);

        Assert.True(pages.Contains("https://first.example"));
        time.Now += KnownPages.Lifetime;
        Assert.False(pages.Contains("https://first.example"));
        Assert.True(pages.Contains("https://second.example"));

        pages.Add(Enumerable.Range(0, KnownPages.MaxPages).Select(i => $"https://n{i}.example/").ToList());
        Assert.False(pages.Contains("https://second.example"));
    }
}
