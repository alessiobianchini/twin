using System.Text.Json;
using Microsoft.Extensions.AI;
using Twin.Brain.LocalModel;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Tests;

public class LocalAgentLoopTests
{
    private sealed class ScriptedChat(params ChatResponse[] script) : IChatClient
    {
        private int _next;
        public List<List<ChatMessage>> Calls { get; } = [];
        public ChatOptions? LastOptions { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls.Add([.. messages]);
            LastOptions = options;
            return Task.FromResult(script[Math.Min(_next++, script.Length - 1)]);
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(System.Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    /// <summary>Answers a streaming request with the given rounds of updates (one round per call).</summary>
    private sealed class StreamingChat(params ChatResponseUpdate[][] rounds) : IChatClient
    {
        private int _next;

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in rounds[Math.Min(_next++, rounds.Length - 1)])
            {
                await Task.Yield();
                yield return update;
            }
        }

        public object? GetService(System.Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }

    private static ChatResponseUpdate Delta(string text) => new(ChatRole.Assistant, text);

    [Fact]
    public async Task With_a_listener_the_text_arrives_piece_by_piece_and_the_reply_is_the_whole_text()
    {
        var chat = new StreamingChat([Delta("Ci"), Delta("ao "), Delta("Luca")]);
        List<string> pieces = [];

        var result = await LocalAgentLoop.RunAsync(chat, "s", Hello, [new EchoTool()], _ => throw new InvalidOperationException(), 5, 100, default,
            piece => { pieces.Add(piece); return Task.CompletedTask; });

        Assert.Equal(["Ci", "ao ", "Luca"], pieces);
        Assert.Equal("Ciao Luca", result.Reply);
        Assert.Single(result.NewMessages);
    }

    [Fact]
    public async Task A_streamed_tool_call_is_still_executed_and_its_result_sent_back()
    {
        var call = new ChatResponseUpdate(ChatRole.Assistant,
            [new FunctionCallContent("c1", "echo", new Dictionary<string, object?> { ["text"] = JsonSerializer.SerializeToElement("eco") })]);
        var chat = new StreamingChat([Delta("Controllo. "), call], [Delta("Fatto")]);
        List<string> executed = [];

        var result = await LocalAgentLoop.RunAsync(chat, "s", Hello, [new EchoTool()],
            c => { executed.Add(c.Name + ":" + c.Input["text"].GetString()); return Task.FromResult(new LocalToolOutcome("eco", false)); },
            5, 100, default, _ => Task.CompletedTask);

        Assert.Equal(["echo:eco"], executed);
        Assert.Equal("Fatto", result.Reply);
    }

    private sealed class EchoTool : ITwinTool
    {
        public string Name => "echo";
        public string Description => "Echoes the text.";
        public ToolRisk Risk => ToolRisk.Read;
        public bool ReturnsUntrustedContent => false;
        public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } =
            new Dictionary<string, JsonElement> { ["text"] = JsonSerializer.SerializeToElement(new { type = "string" }) };
        public IReadOnlyList<string> RequiredInputs { get; } = ["text"];
        public Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken) => Task.FromResult(input["text"].GetString()!);
    }

    private static ChatResponse Reply(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    private static ChatResponse CallEcho(string id, string text) =>
        new(new ChatMessage(ChatRole.Assistant, [new FunctionCallContent(id, "echo", new Dictionary<string, object?> { ["text"] = JsonSerializer.SerializeToElement(text) })]));

    private static readonly IReadOnlyList<ChatMessage> Hello = [new(ChatRole.User, "ciao")];

    [Fact]
    public async Task A_plain_answer_is_returned_and_stored_as_one_assistant_message()
    {
        var chat = new ScriptedChat(Reply("Ciao!"));

        var result = await LocalAgentLoop.RunAsync(chat, "system", Hello, [new EchoTool()], _ => throw new InvalidOperationException(), 5, 100, default);

        Assert.Equal("Ciao!", result.Reply);
        var stored = Assert.Single(result.NewMessages);
        Assert.Equal("assistant", stored.Role);
        Assert.Equal(ChatRole.System, chat.Calls[0][0].Role);
        Assert.Equal("system", chat.Calls[0][0].Text);
    }

    [Fact]
    public async Task An_empty_answer_is_replaced_by_the_given_sentence()
    {
        var chat = new ScriptedChat(Reply(""));

        var result = await LocalAgentLoop.RunAsync(chat, "s", Hello, [new EchoTool()], _ => throw new InvalidOperationException(), 5, 100, default, noAnswerReply: "Nada.");

        Assert.Equal("Nada.", result.Reply);
    }

    [Fact]
    public async Task The_tools_are_declared_but_never_invoked_by_the_client()
    {
        var chat = new ScriptedChat(Reply("ok"));

        await LocalAgentLoop.RunAsync(chat, "s", Hello, [new EchoTool()], _ => throw new InvalidOperationException(), 5, 100, default);

        var declared = Assert.Single(chat.LastOptions!.Tools!);
        Assert.Equal("echo", declared.Name);
        Assert.IsAssignableFrom<AIFunctionDeclaration>(declared);
        var schema = ((AIFunctionDeclaration)declared).JsonSchema;
        Assert.Equal("text", schema.GetProperty("required")[0].GetString());
        Assert.True(schema.GetProperty("properties").TryGetProperty("text", out _));
    }

    [Fact]
    public async Task A_tool_call_goes_through_the_execute_callback_and_its_result_reaches_the_model()
    {
        var chat = new ScriptedChat(CallEcho("c1", "hi"), Reply("Fatto: hi"));
        LocalToolCall? seen = null;

        var result = await LocalAgentLoop.RunAsync(chat, "s", Hello, [new EchoTool()], call =>
        {
            seen = call;
            return Task.FromResult(new LocalToolOutcome("echoed hi", false));
        }, 5, 100, default);

        Assert.Equal("Fatto: hi", result.Reply);
        Assert.Equal("echo", seen!.Name);
        Assert.Equal("c1", seen.Id);
        Assert.Equal("hi", seen.Input["text"].GetString());
        var second = chat.Calls[1];
        var toolMessage = Assert.Single(second, m => m.Role == ChatRole.Tool);
        Assert.Equal("echoed hi", Assert.IsType<FunctionResultContent>(Assert.Single(toolMessage.Contents)).Result?.ToString());
        Assert.Equal(["assistant", "user", "assistant"], result.NewMessages.Select(m => m.Role));
        Assert.Contains("\"tool_use\"", result.NewMessages[0].ContentJson);
        Assert.Contains("\"tool_result\"", result.NewMessages[1].ContentJson);
        Assert.Contains("\"tool_use_id\":\"c1\"", result.NewMessages[1].ContentJson);
    }

    [Fact]
    public async Task A_model_that_never_stops_calling_tools_is_cut_off()
    {
        var chat = new ScriptedChat(CallEcho("c", "x"));

        var result = await LocalAgentLoop.RunAsync(chat, "s", Hello, [new EchoTool()], _ => Task.FromResult(new LocalToolOutcome("r", false)), 3, 100, default);

        Assert.Equal(LocalAgentLoop.TooManyStepsReply, result.Reply);
        Assert.Equal(3, chat.Calls.Count);
    }

    [Fact]
    public async Task A_call_with_unreadable_arguments_is_answered_with_an_error_and_not_executed()
    {
        var broken = new FunctionCallContent("c1", "echo", null) { Exception = new JsonException("bad") };
        var chat = new ScriptedChat(new ChatResponse(new ChatMessage(ChatRole.Assistant, [broken])), Reply("riprovo"));
        var executed = false;

        await LocalAgentLoop.RunAsync(chat, "s", Hello, [new EchoTool()], _ => { executed = true; return Task.FromResult(new LocalToolOutcome("", false)); }, 5, 100, default);

        Assert.False(executed);
        Assert.Contains("not valid", ((FunctionResultContent)chat.Calls[1].Single(m => m.Role == ChatRole.Tool).Contents[0]).Result?.ToString());
    }
}

public class LocalToolHistoryTests
{
    private const string CallJson = """[{"type":"tool_use","id":"c1","name":"echo","input":{"text":"hi"}}]""";
    private const string ResultJson = """[{"type":"tool_result","tool_use_id":"c1","content":"hi","is_error":false}]""";

    private static string Text(string text) => $$"""[{"type":"text","text":"{{text}}"}]""";

    [Fact]
    public void Tool_calls_and_results_are_kept_in_order()
    {
        var history = LocalToolHistory.FromStored(
            [("user", Text("ciao")), ("assistant", CallJson), ("user", ResultJson), ("assistant", Text("fatto")), ("user", Text("grazie"))], 20);

        Assert.Equal(["user", "assistant", "tool", "assistant", "user"], history.Select(m => m.Role.Value));
        Assert.IsType<FunctionCallContent>(history[1].Contents[0]);
        Assert.IsType<FunctionResultContent>(history[2].Contents[0]);
    }

    [Fact]
    public void Thinking_blocks_are_dropped()
    {
        var history = LocalToolHistory.FromStored(
            [("user", Text("ciao")), ("assistant", """[{"type":"thinking","thinking":"x","signature":"s"},{"type":"text","text":"ok"}]""")], 20);

        Assert.Equal("ok", history[1].Text);
        Assert.Single(history[1].Contents);
    }

    [Fact]
    public void A_cut_never_starts_with_a_result_without_its_call()
    {
        var history = LocalToolHistory.FromStored(
            [("user", Text("uno")), ("assistant", CallJson), ("user", ResultJson), ("assistant", Text("fatto")), ("user", Text("due"))], 3);

        Assert.Equal(ChatRole.User, history[0].Role);
        Assert.Equal("due", history[0].Text);
        Assert.Single(history);
    }

    [Fact]
    public void A_call_that_never_got_a_result_is_dropped()
    {
        var history = LocalToolHistory.FromStored(
            [("user", Text("uno")), ("assistant", CallJson), ("user", Text("due"))], 20);

        Assert.All(history, m => Assert.DoesNotContain(m.Contents, c => c is FunctionCallContent));
        Assert.Equal(["user", "user"], history.Select(m => m.Role.Value));
    }
}
