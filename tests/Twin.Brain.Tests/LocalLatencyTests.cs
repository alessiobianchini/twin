using System.Net;
using System.Text;
using System.Text.Json;
using Twin.Brain.LocalModel;

namespace Twin.Brain.Tests;

public class ChatTemplateKwargsHandlerTests
{
    private sealed class Capture : HttpMessageHandler
    {
        public string? Body;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static async Task<string?> SendAsync(HttpMethod method, string? json, string contentType = "application/json")
    {
        var capture = new Capture();
        using var client = new HttpClient(new ChatTemplateKwargsHandler(new Dictionary<string, object?> { ["enable_thinking"] = false }) { InnerHandler = capture });
        using var request = new HttpRequestMessage(method, "http://localhost/v1/chat/completions");
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, contentType);
        await client.SendAsync(request);
        return capture.Body;
    }

    [Fact]
    public async Task It_adds_chat_template_kwargs_and_keeps_the_rest_of_the_request()
    {
        var body = await SendAsync(HttpMethod.Post, """{"model":"m","messages":[{"role":"user","content":"hi"}],"max_tokens":50}""");

        using var doc = JsonDocument.Parse(body!);
        Assert.False(doc.RootElement.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.Equal("m", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal(50, doc.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("messages").GetArrayLength());
    }

    [Fact]
    public async Task It_keeps_the_kwargs_a_caller_already_set()
    {
        var body = await SendAsync(HttpMethod.Post, """{"model":"m","chat_template_kwargs":{"enable_thinking":true}}""");

        using var doc = JsonDocument.Parse(body!);
        Assert.True(doc.RootElement.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
    }

    [Theory]
    [InlineData("GET", null, "application/json")]
    [InlineData("POST", "not json at all", "application/json")]
    [InlineData("POST", "[1,2]", "application/json")]
    [InlineData("POST", """{"a":1}""", "text/plain")]
    public async Task It_leaves_anything_that_is_not_a_json_object_post_alone(string method, string? json, string contentType)
    {
        var body = await SendAsync(new HttpMethod(method), json, contentType);

        Assert.Equal(json, body);
    }
}

public class LocalTurnTimeoutTests
{
    [Fact]
    public async Task A_turn_that_finishes_in_time_returns_its_result()
    {
        var result = await LocalTurnTimeout.RunAsync(TimeSpan.FromSeconds(5), _ => Task.FromResult("done"), "late", CancellationToken.None);

        Assert.Equal("done", result);
    }

    [Fact]
    public async Task A_turn_that_runs_too_long_is_cancelled_and_returns_the_fallback()
    {
        var cancelled = false;
        var result = await LocalTurnTimeout.RunAsync(TimeSpan.FromMilliseconds(50), async ct =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); }
            catch (OperationCanceledException) { cancelled = true; throw; }
            return "never";
        }, "late", CancellationToken.None);

        Assert.Equal("late", result);
        Assert.True(cancelled);
    }

    [Fact]
    public async Task A_cancel_by_the_caller_is_not_a_timeout()
    {
        using var cts = new CancellationTokenSource();
        var run = LocalTurnTimeout.RunAsync(TimeSpan.FromSeconds(30), ct => Task.Delay(TimeSpan.FromSeconds(30), ct).ContinueWith(_ => "x", ct), "late", cts.Token);
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
    }

    [Fact]
    public void The_options_validate_the_new_settings() =>
        Assert.NotNull(LocalModelOptions.Validate(new LocalModelOptions
        {
            Provider = LocalModelProvider.OpenAICompatible, Endpoint = "http://x/v1", Model = "m", TurnTimeoutSeconds = 0,
        }));
}
