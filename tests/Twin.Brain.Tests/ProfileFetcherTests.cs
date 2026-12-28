using System.Net;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class ProfileFetcherTests
{
    private sealed class OneClient(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    [Fact]
    public async Task The_connection_itself_refuses_a_local_address_even_when_the_link_check_is_skipped()
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add("http://127.0.0.1:18765/");
        listener.Start();
        var served = false;
        _ = Task.Run(async () => { try { var c = await listener.GetContextAsync(); served = true; c.Response.Close(); } catch { /* stopped */ } });
        using var http = new HttpClient(ProfileFetcher.CreateHandler());

        await Assert.ThrowsAsync<HttpRequestException>(() => http.GetAsync("http://127.0.0.1:18765/"));
        Assert.False(served);
    }

    [Theory]
    [InlineData("https://www.facebook.com/someone")]
    [InlineData("https://192.168.1.1/admin")]
    [InlineData("http://example.com/me")]
    public async Task Links_that_must_not_be_read_come_back_with_a_reason_and_no_request(string url)
    {
        var fetcher = new ProfileFetcher(new OneClient(new HttpClient(new ThrowingHandler())));

        var result = await fetcher.FetchAsync(url, default);

        Assert.False(result.Ok);
        Assert.Null(result.Text);
        Assert.False(string.IsNullOrWhiteSpace(result.Message));
    }

    [Fact]
    public async Task A_web_page_is_turned_into_text()
    {
        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html><head><title>About Luca</title></head><body><p>I live in Turin and build software.</p></body></html>", System.Text.Encoding.UTF8, "text/html"),
        });
        var fetcher = new ProfileFetcher(new OneClient(new HttpClient(handler)));

        var result = await fetcher.FetchAsync("https://luca.example.org/about", default);

        Assert.True(result.Ok);
        Assert.Contains("I live in Turin", result.Text);
    }

    [Fact]
    public async Task A_github_profile_is_read_through_the_public_api()
    {
        var handler = new FakeHandler(r =>
        {
            var body = r.RequestUri!.AbsolutePath switch
            {
                "/users/octocat" => """{"login":"octocat","name":"The Octocat","bio":"Loves tests","public_repos":1}""",
                "/users/octocat/repos" => """[{"name":"mine","language":"C#","description":"x","fork":false}]""",
                _ => "# Hi\nI write code.",
            };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, r.RequestUri!.AbsolutePath.EndsWith("readme") ? "text/plain" : "application/json") };
        });
        var fetcher = new ProfileFetcher(new OneClient(new HttpClient(handler)));

        var result = await fetcher.FetchAsync("https://github.com/octocat", default);

        Assert.True(result.Ok);
        Assert.Contains("Bio: Loves tests", result.Text);
        Assert.Contains("I write code.", result.Text);
    }

    [Fact]
    public async Task A_missing_github_user_or_a_non_text_page_is_reported_not_thrown()
    {
        var fetcher = new ProfileFetcher(new OneClient(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)))));
        Assert.False((await fetcher.FetchAsync("https://github.com/nobody-here", default)).Ok);

        var binary = new ProfileFetcher(new OneClient(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) { Headers = { ContentType = new("application/pdf") } } }))));
        Assert.False((await binary.FetchAsync("https://example.org/cv.pdf", default)).Ok);
    }

    [Fact]
    public async Task A_stack_overflow_profile_is_read_through_the_public_api_and_a_missing_one_is_reported()
    {
        var found = new ProfileFetcher(new OneClient(new HttpClient(new FakeHandler(r =>
        {
            Assert.Equal("api.stackexchange.com", r.RequestUri!.Host);
            Assert.StartsWith("/2.3/users/7", r.RequestUri.AbsolutePath);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"items":[{"display_name":"Some One","location":"Turin","about_me":"<p>I answer C# questions.</p>"}]}""", System.Text.Encoding.UTF8, "application/json") };
        }))));
        var result = await found.FetchAsync("https://stackoverflow.com/users/7/some-one", default);
        Assert.True(result.Ok, result.Message);
        Assert.Contains("I answer C# questions.", result.Text);

        var missing = new ProfileFetcher(new OneClient(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"items":[]}""", System.Text.Encoding.UTF8, "application/json") }))));
        Assert.False((await missing.FetchAsync("https://stackoverflow.com/users/8", default)).Ok);
    }

    [Fact]
    public async Task A_pdf_cv_is_read_as_text()
    {
        var builder = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = builder.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        builder.AddPage(595, 842).AddText("Luca Rossi, software engineer in Turin since 2015.", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        var pdf = builder.Build();
        var fetcher = new ProfileFetcher(new OneClient(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(pdf) { Headers = { ContentType = new("application/pdf") } } }))));

        var result = await fetcher.FetchAsync("https://example.org/cv.pdf", default);

        Assert.True(result.Ok, result.Message);
        Assert.Contains("software engineer in Turin", result.Text);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(respond(request));
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => throw new InvalidOperationException("no request expected");
    }
}
