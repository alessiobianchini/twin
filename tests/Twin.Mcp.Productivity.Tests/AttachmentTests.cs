using System.Net;
using System.Text;
using System.Text.Json;
using Google.Apis.Calendar.v3;
using Google.Apis.Gmail.v1;
using Google.Apis.Http;
using Google.Apis.Services;
using Google.Apis.Tasks.v1;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Graph;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Twin.Mcp.Productivity.Google;
using Twin.Mcp.Productivity.Microsoft;

namespace Twin.Mcp.Productivity.Tests;

/// <summary>Attachments through the real providers, over a fake HTTP server.</summary>
public class AttachmentTests
{
    private sealed class FakeServer(Func<string, string> respond) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(Paths[^1]), Encoding.UTF8, "application/json") });
        }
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

    private static OneAccount Account(string suite, FakeServer server)
    {
        var initializer = new BaseClientService.Initializer { HttpClientFactory = new FakeFactory(server) };
        return new(suite, suite == "google"
            ? new GoogleProvider(new GmailService(initializer), new CalendarService(initializer), new TasksService(initializer), TimeZoneInfo.Utc)
            : new GraphProvider(new GraphServiceClient(new HttpClient(server))));
    }

    private static readonly IOptions<ProductivityOptions> Rome = Options.Create(new ProductivityOptions { TimeZone = "Europe/Rome" });

    private static ProductivityTools Tools(string suite, FakeServer server) => new(Account(suite, server), Rome, TimeProvider.System);

    private static string Url64(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    /// <summary>A body, a logo of the signature, a PDF that must be fetched, and a small text that came with the email.</summary>
    private static FakeServer Gmail(long size = 9, byte[]? file = null) => new(path => path.Contains("/attachments/", StringComparison.Ordinal)
        ? JsonSerializer.Serialize(new { size, data = Url64(file ?? Bytes("pdf bytes")) })
        : JsonSerializer.Serialize(new
        {
            id = "m1",
            payload = new
            {
                mimeType = "multipart/mixed",
                headers = new[] { new { name = "Subject", value = "Offer" } },
                parts = new object[]
                {
                    new
                    {
                        mimeType = "multipart/related",
                        parts = new object[]
                        {
                            new { mimeType = "text/plain", filename = "", body = new { data = Url64(Bytes("See the files.")) } },
                            new { mimeType = "image/png", filename = "logo.png", headers = new[] { new { name = "Content-Disposition", value = "inline; filename=logo.png" } }, body = new { size = 5, attachmentId = "a0" } },
                        },
                    },
                    new { mimeType = "application/pdf", filename = "offer.pdf", body = new { size, attachmentId = "a1" } },
                    new { mimeType = "text/plain", filename = "notes.txt", body = new { size = 5, data = Url64(Bytes("notes")) } },
                },
            },
        }));

    private const string GraphFiles = """
        {"value":[{"@odata.type":"#microsoft.graph.fileAttachment","id":"g0","name":"logo.png","contentType":"image/png","size":5,"isInline":true},
        {"@odata.type":"#microsoft.graph.fileAttachment","id":"g1","name":"offer.pdf","contentType":"application/pdf","size":9,"isInline":false},
        {"@odata.type":"#microsoft.graph.itemAttachment","id":"g2","name":"Old email","contentType":null,"size":9,"isInline":false}]}
        """;

    private static FakeServer Graph() => new(path =>
        path.EndsWith("/attachments", StringComparison.Ordinal) ? GraphFiles
        : path.EndsWith("/attachments/g1", StringComparison.Ordinal) ? $$"""{"@odata.type":"#microsoft.graph.fileAttachment","id":"g1","name":"offer.pdf","contentBytes":"{{Convert.ToBase64String(Bytes("pdf bytes"))}}"}"""
        : path.EndsWith("/attachments/g2", StringComparison.Ordinal) ? """{"@odata.type":"#microsoft.graph.itemAttachment","id":"g2","name":"Old email"}"""
        : """{"id":"m1","subject":"Offer","hasAttachments":true,"body":{"contentType":"text","content":"See the files."}}""");

    [Theory]
    [InlineData("google", "offer.pdf application/pdf 9|notes.txt text/plain 5")]
    [InlineData("microsoft", "offer.pdf application/pdf 9|Old email  9")]
    public async Task An_email_says_which_files_it_has_but_not_the_pictures_of_the_signature(string suite, string expected)
    {
        var email = JsonSerializer.Deserialize<JsonElement>(await Tools(suite, suite == "google" ? Gmail() : Graph()).ReadEmailAsync("personal", "m1"));

        var files = email.GetProperty("attachments").EnumerateArray().ToList();
        Assert.Equal("See the files.", email.GetProperty("body").GetString());
        Assert.Equal([1, 2], files.Select(f => f.GetProperty("number").GetInt32()));
        Assert.Equal(expected, string.Join('|', files.Select(f => $"{f.GetProperty("name")} {f.GetProperty("type")} {f.GetProperty("size")}")));
    }

    [Theory]
    [InlineData("google", 1, "offer.pdf", "pdf bytes")]
    [InlineData("google", 2, "notes.txt", "notes")]
    [InlineData("microsoft", 1, "offer.pdf", "pdf bytes")]
    public async Task The_chosen_file_is_fetched(string suite, int number, string name, string content)
    {
        var file = JsonSerializer.Deserialize<JsonElement>(await Tools(suite, suite == "google" ? Gmail() : Graph()).GetEmailAttachmentAsync("personal", "m1", number));

        Assert.Equal(name, file.GetProperty("name").GetString());
        Assert.Equal(content, Encoding.UTF8.GetString(file.GetProperty("content").GetBytesFromBase64()));
    }

    [Theory]
    [InlineData("google", 0)]
    [InlineData("google", 3)]
    [InlineData("microsoft", 2)] // another email, not a file
    public async Task What_is_not_a_file_of_the_email_is_refused(string suite, int number) =>
        await Assert.ThrowsAsync<McpException>(() => Tools(suite, suite == "google" ? Gmail() : Graph()).GetEmailAttachmentAsync("personal", "m1", number));

    [Fact]
    public async Task A_file_that_is_too_large_is_not_even_fetched()
    {
        var server = Gmail(ProductivityTools.MaxAttachmentBytes + 1);

        var error = await Assert.ThrowsAsync<McpException>(() => Tools("google", server).GetEmailAttachmentAsync("personal", "m1", 1));

        Assert.Contains("10 MB", error.Message);
        Assert.Single(server.Paths);
    }

    [Fact]
    public async Task The_largest_file_allowed_travels_over_mcp()
    {
        var content = new byte[ProductivityTools.MaxAttachmentBytes];
        new Random(1).NextBytes(content);
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton<IAccountRegistry>(Account("google", Gmail(content.Length, content))).AddSingleton(Rome).AddSingleton(TimeProvider.System);
        builder.Services.AddMcpServer().WithHttpTransport(o => o.Stateless = true).WithTools<ProductivityTools>();
        await using var app = builder.Build();
        app.MapMcp("/mcp");
        await app.StartAsync();

        await using var client = await McpClient.CreateAsync(new HttpClientTransport(new HttpClientTransportOptions { Endpoint = new Uri(app.Urls.First() + "/mcp") }));
        var result = await client.CallToolAsync("get_email_attachment", new Dictionary<string, object?> { ["account"] = "personal", ["id"] = "m1", ["number"] = 1 });

        var file = JsonSerializer.Deserialize<JsonElement>(Assert.Single(result.Content.OfType<TextContentBlock>()).Text);
        Assert.Equal(content, file.GetProperty("content").GetBytesFromBase64());
    }
}
