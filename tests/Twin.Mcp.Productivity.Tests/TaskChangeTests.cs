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

/// <summary>list_tasks, complete_task and update_task through the real providers, over a fake HTTP server.</summary>
public class TaskChangeTests
{
    /// <summary>One list, L1, with one task, T1, in the words of both suites.</summary>
    private sealed class FakeServer : HttpMessageHandler
    {
        public List<(string Path, JsonElement Body)> Changes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (request.Method != HttpMethod.Get)
            {
                await using var stream = await request.Content!.ReadAsStreamAsync(cancellationToken);
                await using var plain = request.Content.Headers.ContentEncoding.Contains("gzip")
                    ? new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionMode.Decompress) : stream;
                Assert.Equal(HttpMethod.Patch, request.Method);
                Changes.Add((path, await JsonSerializer.DeserializeAsync<JsonElement>(plain, cancellationToken: cancellationToken)));
            }

            const string Task = """{"id":"T1","title":"Pay the bill"}""";
            var json = path.EndsWith("/T1", StringComparison.Ordinal) ? Task
                : path.EndsWith("/tasks", StringComparison.Ordinal) ? $$"""{"items":[{{Task}}],"value":[{{Task}}]}"""
                : """{"items":[{"id":"L1","title":"Home"}],"value":[{"id":"L1","displayName":"Home"}]}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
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

    private readonly FakeServer _server = new();

    private ProductivityTools Tools(string suite)
    {
        var initializer = new BaseClientService.Initializer { HttpClientFactory = new FakeFactory(_server) };
        IProductivityProvider provider = suite == "google"
            ? new GoogleProvider(new GmailService(initializer), new CalendarService(initializer), new TasksService(initializer), TimeZoneInfo.Utc)
            : new GraphProvider(new GraphServiceClient(new HttpClient(_server)));
        return new(new OneAccount(suite, provider), Options.Create(new ProductivityOptions { TimeZone = "Europe/Rome" }), TimeProvider.System);
    }

    [Theory]
    [InlineData("google", "/tasks/v1/lists/L1/tasks/T1", true, "completed")]
    [InlineData("google", "/tasks/v1/lists/L1/tasks/T1", false, "needsAction")]
    [InlineData("microsoft", "/v1.0/me/todo/lists/L1/tasks/T1", true, "completed")]
    [InlineData("microsoft", "/v1.0/me/todo/lists/L1/tasks/T1", false, "notStarted")]
    public async Task A_listed_task_is_marked_done_or_open_again(string suite, string path, bool done, string status)
    {
        using var listed = JsonDocument.Parse(await Tools(suite).ListTasksAsync());
        var task = Assert.Single(listed.RootElement.EnumerateArray());

        await Tools(suite).CompleteTaskAsync(task.GetProperty("id").GetString()!, task.GetProperty("title").GetString()!, done);

        var change = Assert.Single(_server.Changes);
        Assert.Equal(path, change.Path);
        Assert.Equal(status, change.Body.GetProperty("status").GetString());
        Assert.False(change.Body.TryGetProperty("title", out _));
    }

    [Theory]
    [InlineData("google")]
    [InlineData("microsoft")]
    public async Task Only_what_the_user_asked_is_changed(string suite)
    {
        await Tools(suite).UpdateTaskAsync("L1/T1", "Pay the bill", dueDate: "2027-01-08");
        await Tools(suite).UpdateTaskAsync("L1/T1", "Pay the bill", newTitle: "Pay the rent");

        Assert.Equal(2, _server.Changes.Count);
        var (due, title) = (_server.Changes[0].Body, _server.Changes[1].Body);
        Assert.Contains("2027-01-08T00:00:00", due.GetRawText());
        Assert.False(due.TryGetProperty("title", out _) || due.TryGetProperty("status", out _));
        Assert.Equal("Pay the rent", title.GetProperty("title").GetString());
        Assert.DoesNotContain("due", title.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_task_with_another_title_a_wrong_id_or_no_change_is_refused()
    {
        var tools = Tools("google");

        await Assert.ThrowsAsync<McpException>(() => tools.CompleteTaskAsync("L1/T1", "Call the bank"));
        await Assert.ThrowsAsync<McpException>(() => tools.CompleteTaskAsync("T1", "Pay the bill"));
        await Assert.ThrowsAsync<McpException>(() => tools.UpdateTaskAsync("L1/T1", "Pay the bill"));

        Assert.Empty(_server.Changes);
    }

    [Theory]
    [InlineData(nameof(ProductivityTools.CompleteTaskAsync))]
    [InlineData(nameof(ProductivityTools.UpdateTaskAsync))]
    public void Task_changes_always_need_confirmation(string method)
    {
        var attribute = (McpServerToolAttribute)Attribute.GetCustomAttribute(typeof(ProductivityTools).GetMethod(method)!, typeof(McpServerToolAttribute))!;

        Assert.True(attribute is { ReadOnly: false, Destructive: true });
    }
}
