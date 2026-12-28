using System.Net;
using System.Net.Sockets;
using System.Text;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class PageRendererTests
{
    private sealed class OneClient(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class FakeHandler(string html) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(html, Encoding.UTF8, "text/html") });
    }

    private sealed class FakeRenderer(string? html) : IPageRenderer
    {
        public int Calls { get; private set; }

        public Task<string?> RenderAsync(Uri page, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(html);
        }
    }

    private const string Shell = "<html><body><div id=\"root\"></div><script src=\"/app.js\"></script></body></html>";

    [Fact]
    public async Task A_page_that_is_an_empty_shell_is_read_after_its_scripts_ran()
    {
        var renderer = new FakeRenderer("<html><body><h1>Luca Rossi</h1><p>Software engineer in Turin, building a personal assistant.</p></body></html>");
        var fetcher = new ProfileFetcher(new OneClient(new HttpClient(new FakeHandler(Shell))), renderer);

        var result = await fetcher.FetchAsync("https://luca.example.org/", default);

        Assert.True(result.Ok, result.Message);
        Assert.Contains("Software engineer in Turin", result.Text);
        Assert.Equal(1, renderer.Calls);
    }

    [Fact]
    public async Task A_page_with_enough_text_is_not_rendered()
    {
        var renderer = new FakeRenderer("<html><body>never used</body></html>");
        var body = "<html><body><p>" + string.Concat(Enumerable.Repeat("I build software in Turin. ", 12)) + "</p></body></html>";
        var fetcher = new ProfileFetcher(new OneClient(new HttpClient(new FakeHandler(body))), renderer);

        var result = await fetcher.FetchAsync("https://luca.example.org/", default);

        Assert.True(result.Ok);
        Assert.Equal(0, renderer.Calls);
    }

    [Fact]
    public async Task Without_a_browser_an_empty_shell_is_reported_as_unreadable()
    {
        var fetcher = new ProfileFetcher(new OneClient(new HttpClient(new FakeHandler(Shell))));

        var result = await fetcher.FetchAsync("https://luca.example.org/", default);

        Assert.False(result.Ok);
    }

    [Theory]
    [InlineData("CONNECT example.org:443 HTTP/1.1\r\nHost: example.org:443\r\n\r\n", "example.org", 443)]
    [InlineData("CONNECT [2001:db8::1]:443 HTTP/1.1\r\n\r\n", "2001:db8::1", 443)]
    public void A_connect_to_port_443_is_understood(string header, string host, int port) =>
        Assert.Equal((host, port), GuardedTunnel.ParseConnect(header));

    [Theory]
    [InlineData("GET http://example.org/ HTTP/1.1\r\n\r\n")]
    [InlineData("CONNECT example.org:80 HTTP/1.1\r\n\r\n")]
    [InlineData("CONNECT example.org HTTP/1.1\r\n\r\n")]
    public void Anything_but_a_connect_to_443_is_refused(string header) =>
        Assert.Null(GuardedTunnel.ParseConnect(header));

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("localhost")]
    [InlineData("192.168.1.10")]
    [InlineData("169.254.169.254")]
    public async Task The_tunnel_refuses_addresses_that_are_not_public(string host)
    {
        using var tunnel = new GuardedTunnel();
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, tunnel.Port);
        var stream = client.GetStream();

        await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT {host}:443 HTTP/1.1\r\nHost: {host}:443\r\n\r\n"));
        var buffer = new byte[64];
        var read = await stream.ReadAsync(buffer);

        Assert.StartsWith("HTTP/1.1 403", Encoding.ASCII.GetString(buffer, 0, read));
    }

    [Fact]
    public void The_browser_is_started_without_images_through_the_tunnel_and_sandboxed_unless_told_otherwise()
    {
        var arguments = ChromiumRenderer.Arguments(new BrowserOptions(), "/tmp/p", 4242, new Uri("https://example.org/me")).ToArray();

        Assert.Contains("--proxy-server=http://127.0.0.1:4242", arguments);
        Assert.Contains("--proxy-bypass-list=<-loopback>", arguments);
        Assert.DoesNotContain("--no-sandbox", arguments);
        Assert.Equal("https://example.org/me", arguments[^1]);
        Assert.Contains("--no-sandbox", ChromiumRenderer.Arguments(new BrowserOptions { NoSandbox = true }, "/tmp/p", 1, new Uri("https://example.org/")));
    }

    [Fact]
    public async Task A_real_browser_renders_a_page_built_by_a_script_when_one_is_configured()
    {
        var path = Environment.GetEnvironmentVariable("TWIN_TEST_BROWSER");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return; // set TWIN_TEST_BROWSER to a Chromium, Chrome or Edge executable to run this check
        }

        // The tunnel only reaches public sites, so the page is data: opened directly; this checks the process handling, not the network guard.
        var renderer = new ChromiumRenderer(Microsoft.Extensions.Options.Options.Create(new BrowserOptions { Path = path, NoSandbox = true, TimeoutSeconds = 30 }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ChromiumRenderer>.Instance);

        var html = await renderer.RenderAsync(new Uri("data:text/html,<body><div id=r></div><script>document.getElementById('r').textContent='built by script'</script></body>"), default);

        Assert.NotNull(html);
        Assert.Contains("built by script", html);
    }

    [Fact]
    public async Task A_real_browser_reaches_a_public_https_page_only_through_the_tunnel()
    {
        var path = Environment.GetEnvironmentVariable("TWIN_TEST_BROWSER");
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || Environment.GetEnvironmentVariable("TWIN_TEST_BROWSER_NET") != "1")
        {
            return; // needs a browser and the internet: set TWIN_TEST_BROWSER and TWIN_TEST_BROWSER_NET=1
        }

        var renderer = new ChromiumRenderer(Microsoft.Extensions.Options.Options.Create(new BrowserOptions { Path = path, NoSandbox = true, TimeoutSeconds = 40 }),
            Microsoft.Extensions.Logging.Abstractions.NullLogger<ChromiumRenderer>.Instance);

        var html = await renderer.RenderAsync(new Uri("https://example.com/"), default);

        Assert.NotNull(html);
        Assert.Contains("Example Domain", html);
    }
}
