using System.Net;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Models.Beta.Messages;
using Twin.Brain.LocalModel;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Twin.Brain.Tests;

public class LocalModelOptionsTests
{
    [Fact]
    public void No_provider_needs_nothing() =>
        Assert.Null(LocalModelOptions.Validate(new LocalModelOptions()));

    [Theory]
    [InlineData(LocalModelProvider.Ollama)]
    [InlineData(LocalModelProvider.OpenAICompatible)]
    public void A_provider_needs_model_and_endpoint(LocalModelProvider provider)
    {
        Assert.NotNull(LocalModelOptions.Validate(new() { Provider = provider, Endpoint = "http://localhost:11434/v1" }));
        Assert.NotNull(LocalModelOptions.Validate(new() { Provider = provider, Model = "qwen2.5:7b" }));
        Assert.NotNull(LocalModelOptions.Validate(new() { Provider = provider, Model = "m", Endpoint = "not a url" }));
        Assert.Null(LocalModelOptions.Validate(new() { Provider = provider, Model = "m", Endpoint = "http://localhost:11434/v1" }));
    }

    [Fact]
    public void History_limit_must_be_positive() =>
        Assert.NotNull(LocalModelOptions.Validate(new() { Provider = LocalModelProvider.Ollama, Model = "m", Endpoint = "http://x/v1", MaxHistoryMessages = 0 }));
}

public class LocalChatHistoryTests
{
    private static (string Role, string Json) Msg(string role, params object[] blocks) => (role, JsonSerializer.Serialize(blocks));
    private static object Text(string text) => new { type = "text", text };

    [Fact]
    public void Keeps_only_text_and_drops_tool_calls_results_and_thinking()
    {
        var history = LocalChatHistory.FromStored(
        [
            Msg("user", Text("che ore sono?")),
            Msg("assistant", new { type = "thinking", thinking = "...", signature = "s" }, new { type = "tool_use", id = "t1", name = "get_current_time", input = new { } }),
            Msg("user", new { type = "tool_result", tool_use_id = "t1", content = "2026-12-21T10:00" }),
            Msg("assistant", Text("Sono le 10.")),
            Msg("user", Text("grazie")),
        ], 20);

        Assert.Equal(["user:che ore sono?", "assistant:Sono le 10.", "user:grazie"], history.Select(m => $"{m.Role.Value}:{m.Text}"));
    }

    [Fact]
    public void Merges_consecutive_messages_of_one_role()
    {
        var history = LocalChatHistory.FromStored(
        [
            Msg("user", Text("a")),
            Msg("assistant", Text("Controllo."), new { type = "tool_use", id = "t1", name = "x", input = new { } }),
            Msg("user", new { type = "tool_result", tool_use_id = "t1", content = "r" }),
            Msg("assistant", Text("Fatto.")),
            Msg("user", Text("b")),
        ], 20);

        Assert.Equal(["user:a", "assistant:Controllo.\n\nFatto.", "user:b"], history.Select(m => $"{m.Role.Value}:{m.Text}"));
    }

    [Fact]
    public void Drops_assistant_messages_after_the_last_user_text()
    {
        // Claude failed in the middle of a tool loop: the turn's user text is the last thing the local model must answer.
        var history = LocalChatHistory.FromStored(
        [
            Msg("user", Text("manda un'email a Luca")),
            Msg("assistant", Text("Preparo la bozza."), new { type = "tool_use", id = "t1", name = "send_email", input = new { } }),
            Msg("user", new { type = "tool_result", tool_use_id = "t1", content = "ok" }),
        ], 20);

        var only = Assert.Single(history);
        Assert.Equal("user", only.Role.Value);
        Assert.Equal("manda un'email a Luca", only.Text);
    }

    [Fact]
    public void Keeps_the_most_recent_messages_and_starts_with_a_user_one()
    {
        var history = LocalChatHistory.FromStored(
        [
            Msg("user", Text("1")), Msg("assistant", Text("2")),
            Msg("user", Text("3")), Msg("assistant", Text("4")),
            Msg("user", Text("5")),
        ], 4);

        // The last four are assistant:2 user:3 assistant:4 user:5; a leading assistant message is dropped.
        Assert.Equal(["user:3", "assistant:4", "user:5"], history.Select(m => $"{m.Role.Value}:{m.Text}"));
    }

    [Fact]
    public void Nothing_to_answer_gives_an_empty_history() =>
        Assert.Empty(LocalChatHistory.FromStored([Msg("assistant", Text("ciao"))], 20));
}

public class ClaudeFailureTests
{
    private sealed class StubHandler(HttpStatusCode status) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent("""{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""", Encoding.UTF8, "application/json"),
            });
    }

    // 529 is Anthropic's "overloaded" status, which HttpStatusCode has no name for.
    [Theory]
    [InlineData(503)]
    [InlineData(500)]
    [InlineData(529)]
    public async Task An_error_response_from_the_Claude_API_falls_back(int status)
    {
        using var http = new HttpClient(new StubHandler((HttpStatusCode)status));
        var client = new AnthropicClient { ApiKey = "test", HttpClient = http, MaxRetries = 0 };
        var message = new BetaUserMessageParam
        {
            Content = new List<BetaContentBlockParam> { new(JsonSerializer.SerializeToElement(new { type = "text", text = "ciao" })) },
        };

        var exception = await Record.ExceptionAsync(() => client.Beta.Messages.Create(
            new MessageCreateParams { Model = "claude-opus-5-5", MaxTokens = 16, Messages = [message] }));

        Assert.NotNull(exception);
        Assert.True(ClaudeFailure.ShouldFallBack(exception, CancellationToken.None), exception.GetType().FullName);
    }

    [Fact]
    public void Network_errors_and_timeouts_fall_back()
    {
        Assert.True(ClaudeFailure.ShouldFallBack(new HttpRequestException("no route"), CancellationToken.None));
        Assert.True(ClaudeFailure.ShouldFallBack(new TimeoutException(), CancellationToken.None));
        Assert.True(ClaudeFailure.ShouldFallBack(new TaskCanceledException("HttpClient.Timeout"), CancellationToken.None));
    }

    [Fact]
    public void A_cancelled_request_does_not_fall_back()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.False(ClaudeFailure.ShouldFallBack(new OperationCanceledException(cts.Token), cts.Token));
        Assert.False(ClaudeFailure.ShouldFallBack(new TaskCanceledException(), cts.Token));
    }

    [Fact]
    public void Our_own_bugs_do_not_fall_back()
    {
        Assert.False(ClaudeFailure.ShouldFallBack(new InvalidOperationException("bug"), CancellationToken.None));
        Assert.False(ClaudeFailure.ShouldFallBack(new NullReferenceException(), CancellationToken.None));
    }
}

public class LocalChatFallbackTests
{
    private sealed class StubChat(string reply) : IChatClient
    {
        public List<ChatMessage> Received { get; } = [];
        public ChatOptions? ReceivedOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Received.AddRange(messages);
            ReceivedOptions = options;
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, reply)));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(System.Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static LocalChatFallback Fallback(IChatClient chat) => new(chat, Options.Create(new LocalModelOptions()));

    [Fact]
    public async Task Replies_with_the_prefix_after_a_no_tools_system_prompt_and_the_history()
    {
        var chat = new StubChat("  Non posso leggere la posta ora.  ");
        var reply = await Fallback(chat).ReplyAsync([new ChatMessage(ChatRole.User, "ho mail nuove?")], CancellationToken.None);

        Assert.Equal(LocalChatFallback.ReplyPrefix + "Non posso leggere la posta ora.", reply);
        Assert.Equal(ChatRole.System, chat.Received[0].Role);
        Assert.Equal(LocalChatFallback.SystemPrompt, chat.Received[0].Text);
        Assert.Equal("ho mail nuove?", chat.Received[1].Text);
        Assert.Null(chat.ReceivedOptions?.Tools);
    }

    [Fact]
    public async Task An_empty_local_reply_still_tells_the_user_what_happened()
    {
        var reply = await Fallback(new StubChat("   ")).ReplyAsync([new ChatMessage(ChatRole.User, "ciao")], CancellationToken.None);

        Assert.StartsWith(LocalChatFallback.ReplyPrefix, reply);
        Assert.True(reply.Length > LocalChatFallback.ReplyPrefix.Length);
    }

    [Fact]
    public async Task Without_a_user_message_there_is_nothing_to_answer() =>
        await Assert.ThrowsAsync<InvalidOperationException>(() => Fallback(new StubChat("x")).ReplyAsync([], CancellationToken.None));
}

public class LocalChatClientFactoryTests
{
    private sealed class StubHandler(string body) : HttpMessageHandler
    {
        public HttpRequestMessage? Request { get; private set; }
        public string RequestBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Request = request;
            RequestBody = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task Talks_to_an_OpenAI_compatible_chat_completions_endpoint()
    {
        var handler = new StubHandler("""
            {"id":"c1","object":"chat.completion","created":1,"model":"qwen2.5:7b",
             "choices":[{"index":0,"message":{"role":"assistant","content":"Ciao!"},"finish_reason":"stop"}],
             "usage":{"prompt_tokens":3,"completion_tokens":2,"total_tokens":5}}
            """);

        var chat = LocalChatClientFactory.Create(new Uri("http://ollama:11434/v1"), "ollama", "qwen2.5:7b", new HttpClient(handler));
        var response = await chat.GetResponseAsync([new ChatMessage(ChatRole.User, "ciao")]);

        Assert.Equal("Ciao!", response.Text);
        Assert.Equal("http://ollama:11434/v1/chat/completions", handler.Request!.RequestUri!.ToString());
        Assert.Equal("Bearer ollama", handler.Request.Headers.Authorization!.ToString());
        Assert.Contains("\"model\":\"qwen2.5:7b\"", handler.RequestBody);
    }
}
