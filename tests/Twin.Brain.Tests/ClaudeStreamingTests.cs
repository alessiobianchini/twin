using System.Net;
using System.Text;
using System.Text.Json;
using Anthropic;
using Anthropic.Exceptions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Agent;
using Twin.Brain.Data;
using Twin.Brain.LocalModel;
using Twin.Brain.Mcp;
using Twin.Brain.Memory;
using Twin.Brain.Persona;
using Twin.Brain.Policy;
using Twin.Contracts;

namespace Twin.Brain.Tests;

/// <summary>
/// Claude replies stream like the local model's. The real SDK client runs against canned server-sent events in the
/// documented Messages streaming format: no real key is involved.
/// </summary>
public class ClaudeStreamingTests
{
    private static string Event(string type, string data) => $"event: {type}\ndata: {data}\n\n";

    private static string Start() => Event("message_start", """{"type":"message_start","message":{"id":"msg_1","type":"message","role":"assistant","model":"claude-opus-5-5","content":[],"stop_reason":null,"stop_sequence":null,"usage":{"input_tokens":3,"output_tokens":1}}}""");

    private static string BlockStart(int index, string block) => Event("content_block_start", $$"""{"type":"content_block_start","index":{{index}},"content_block":{{block}}}""");

    private static string Delta(int index, string delta) => Event("content_block_delta", $$"""{"type":"content_block_delta","index":{{index}},"delta":{{delta}}}""");

    private static string Stop(int index) => Event("content_block_stop", $$"""{"type":"content_block_stop","index":{{index}}}""");

    private static string End(string stopReason) =>
        Event("message_delta", $$$"""{"type":"message_delta","delta":{"stop_reason":"{{{stopReason}}}","stop_sequence":null},"usage":{"output_tokens":5}}""")
        + Event("message_stop", """{"type":"message_stop"}""");

    private static string Ping() => Event("ping", """{"type":"ping"}""");

    private static string TextDelta(int index, string text) => Delta(index, $$"""{"type":"text_delta","text":"{{text}}"}""");

    private static string TextBlock(int index, params string[] pieces) =>
        BlockStart(index, """{"type":"text","text":""}""") + string.Concat(pieces.Select(p => TextDelta(index, p))) + Stop(index);

    private static string ToolBlock(int index, string id, string name, params string[] jsonPieces) =>
        BlockStart(index, $$$"""{"type":"tool_use","id":"{{{id}}}","name":"{{{name}}}","input":{}}""")
        + string.Concat(jsonPieces.Select(p => Delta(index, $$"""{"type":"input_json_delta","partial_json":{{JsonSerializer.Serialize(p)}}}"""))) + Stop(index);

    private static string ThinkingBlock(int index, string thinking, string signature) =>
        BlockStart(index, """{"type":"thinking","thinking":"","signature":""}""")
        + Delta(index, $$"""{"type":"thinking_delta","thinking":"{{thinking}}"}""")
        + Delta(index, $$"""{"type":"signature_delta","signature":"{{signature}}"}""") + Stop(index);

    /// <summary>Answers each request with the next canned body and keeps what was sent.</summary>
    private sealed class FakeClaude(params Func<CancellationToken, HttpContent>[] responses) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        public static Func<CancellationToken, HttpContent> Sse(string body) =>
            _ => new StringContent(body, Encoding.UTF8, "text/event-stream");

        /// <summary>The request is not valid for Claude.</summary>
        public static Func<CancellationToken, HttpContent> Refuse() =>
            _ => new StringContent("""{"type":"error","error":{"type":"invalid_request_error","message":"Could not process image"}}""", Encoding.UTF8, "application/json");

        /// <summary>The first events, then silence until the request is cancelled.</summary>
        public static Func<CancellationToken, HttpContent> ThenHang(string body) =>
            ct => new StreamContent(new HangingStream(Encoding.UTF8.GetBytes(body), ct)) { Headers = { { "Content-Type", "text/event-stream" } } };

        /// <summary>The first events, then the connection drops with this exception.</summary>
        public static Func<CancellationToken, HttpContent> ThenFail(string body, Func<Exception> failure) =>
            _ => new StreamContent(new FailingStream(Encoding.UTF8.GetBytes(body), failure)) { Headers = { { "Content-Type", "text/event-stream" } } };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            var wantsStream = JsonDocument.Parse(Requests[^1]).RootElement.TryGetProperty("stream", out var s) && s.GetBoolean();
            if (!wantsStream)
            {
                // A client that does not stream gets one whole message: the reply is not what the stream says.
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"msg_0","type":"message","role":"assistant","model":"claude-opus-5-5","content":[{"type":"text","text":"WHOLE"}],"stop_reason":"end_turn","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}""", Encoding.UTF8, "application/json"),
                };
            }

            var content = responses[Requests.Count - 1](cancellationToken);
            return new HttpResponseMessage(content.Headers.ContentType?.MediaType == "application/json" ? HttpStatusCode.BadRequest : HttpStatusCode.OK) { Content = content };
        }
    }

    private sealed class HangingStream(byte[] head, CancellationToken cancellationToken) : Stream
    {
        private int _position;

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_position < head.Length)
            {
                var count = Math.Min(buffer.Length, head.Length - _position);
                head.AsMemory(_position, count).CopyTo(buffer);
                _position += count;
                return count;
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, cancellationToken);
            await Task.Delay(Timeout.Infinite, linked.Token);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FailingStream(byte[] head, Func<Exception> failure) : Stream
    {
        private int _position;

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_position >= head.Length)
            {
                throw failure();
            }

            var count = Math.Min(buffer.Length, head.Length - _position);
            head.AsMemory(_position, count).CopyTo(buffer);
            _position += count;
            return ValueTask.FromResult(count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class LocalAnswer : IChatClient
    {
        public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(new ChatMessage(ChatRole.Assistant, "local")));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static AgentService Agent(TwinDbContext db, FakeClaude claude, CountingSendTool tool, TurnContext context, bool localFallback = false, RecentPictures? pictures = null)
    {
        var local = Options.Create(new LocalModelOptions { Provider = LocalModelProvider.OpenAICompatible, Endpoint = "http://localhost/v1", Model = "m" });
        var memory = Options.Create(new MemoryOptions());
        var chat = new LocalAnswer();
        var http = new HttpClient(claude);
        return new AgentService(
            db, [tool], new ToolPolicy(),
            new McpToolHub(null!, Options.Create(new McpOptions()), Options.Create(new TwinOptions()), TimeProvider.System, NullLoggerFactory.Instance),
            new MemoryStore(db, memory, TimeProvider.System, NullLogger<MemoryStore>.Instance),
            context, memory, Options.Create(new TwinOptions { Provider = ChatProvider.Claude }), TimeProvider.System,
            new ConversationLocks(), new PersonaStore(db, TimeProvider.System), NullLogger<AgentService>.Instance,
            localFallback ? new LocalChatFallback(chat, local) : null, null,
            new AnthropicClient { ApiKey = "test", HttpClient = http, MaxRetries = 0 }, pictures: pictures);
    }

    private static TurnContext Listening(List<string> events) =>
        new() { Progress = e => { events.Add(e.Type == "text" ? "text:" + JsonSerializer.SerializeToElement(e.Payload).GetProperty("text").GetString() : e.Type + ":" + e.Tool); return Task.CompletedTask; } };

    private static ChatRequest Say(string text) => new(null, text, "test");

    [PostgresFact]
    public async Task Text_arrives_in_pieces_and_adds_up_to_the_reply()
    {
        await using var database = await TestDatabase.CreateAsync();
        var claude = new FakeClaude(FakeClaude.Sse(Start() + Ping() + TextBlock(0, "Ci", "ao ", "Luca") + End("end_turn")));
        List<string> events = [];
        await using var db = database.NewContext();

        var response = await Agent(db, claude, new CountingSendTool(), Listening(events)).ChatAsync(Say("hi"), default);

        Assert.Equal(["text:Ci", "text:ao ", "text:Luca"], events);
        Assert.Equal("Ciao Luca", response.Reply);
        await using var check = database.NewContext();
        var stored = check.Messages.Where(m => m.Role == "assistant").Single();
        Assert.Equal("Ciao Luca", JsonDocument.Parse(stored.ContentJson).RootElement[0].GetProperty("text").GetString());
    }

    [PostgresFact]
    public async Task Nobody_listening_still_gets_the_whole_reply()
    {
        await using var database = await TestDatabase.CreateAsync();
        var claude = new FakeClaude(FakeClaude.Sse(Start() + TextBlock(0, "Ci", "ao") + End("end_turn")));
        await using var db = database.NewContext();

        var response = await Agent(db, claude, new CountingSendTool(), new TurnContext()).ChatAsync(Say("hi"), default);

        Assert.Equal("Ciao", response.Reply);
    }

    [PostgresFact]
    public async Task Text_then_a_tool_call_then_text_runs_the_tool_once_with_its_whole_input()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool { Risk = ToolRisk.Read };
        var claude = new FakeClaude(
            FakeClaude.Sse(Start() + TextBlock(0, "Controllo. ") + ToolBlock(1, "toolu_1", "send_note", "{\"to\":", "\"me\"}") + End("tool_use")),
            FakeClaude.Sse(Start() + TextBlock(0, "Fa", "tto") + End("end_turn")));
        List<string> events = [];
        await using var db = database.NewContext();

        var response = await Agent(db, claude, tool, Listening(events)).ChatAsync(Say("note"), default);

        Assert.Equal(["text:Controllo. ", "tool_started:send_note", "tool_finished:send_note", "text:Fa", "text:tto"], events);
        Assert.Equal("Fatto", response.Reply);
        Assert.Equal(1, tool.Runs);
        Assert.Contains("sent to me", claude.Requests[1]);
    }

    [PostgresFact]
    public async Task A_thinking_block_is_replayed_with_its_signature_and_never_shown_as_text()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool { Risk = ToolRisk.Read };
        var claude = new FakeClaude(
            FakeClaude.Sse(Start() + ThinkingBlock(0, "secret reasoning", "SIG123==") + ToolBlock(1, "toolu_1", "send_note", "{\"to\":\"me\"}") + End("tool_use")),
            FakeClaude.Sse(Start() + TextBlock(0, "Fatto") + End("end_turn")));
        List<string> events = [];
        await using var db = database.NewContext();

        await Agent(db, claude, tool, Listening(events)).ChatAsync(Say("note"), default);

        Assert.DoesNotContain(events, e => e.Contains("secret"));
        using var second = JsonDocument.Parse(claude.Requests[1]);
        var assistant = second.RootElement.GetProperty("messages").EnumerateArray().Single(m => m.GetProperty("role").GetString() == "assistant");
        var thinking = assistant.GetProperty("content")[0];
        Assert.Equal("thinking", thinking.GetProperty("type").GetString());
        Assert.Equal("secret reasoning", thinking.GetProperty("thinking").GetString());
        Assert.Equal("SIG123==", thinking.GetProperty("signature").GetString());
        Assert.Equal("tool_use", assistant.GetProperty("content")[1].GetProperty("type").GetString());
    }

    [PostgresFact]
    public async Task A_stream_that_fails_midway_answers_with_the_local_model_and_stores_no_half_message()
    {
        await using var database = await TestDatabase.CreateAsync();
        var claude = new FakeClaude(FakeClaude.Sse(Start() + TextBlock(0, "Half") + BlockStart(1, """{"type":"text","text":""}""") + TextDelta(1, " wr")
            + Event("error", """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""")));
        List<string> events = [];
        await using var db = database.NewContext();

        var response = await Agent(db, claude, new CountingSendTool(), Listening(events), localFallback: true).ChatAsync(Say("hi"), default);

        Assert.StartsWith(LocalChatFallback.ReplyPrefix, response.Reply);
        await using var check = database.NewContext();
        var assistant = check.Messages.Where(m => m.Role == "assistant").Select(m => m.ContentJson).ToList();
        Assert.Single(assistant);
        Assert.DoesNotContain("Half", assistant[0]);
    }

    [PostgresFact]
    public async Task A_stream_that_fails_midway_without_a_local_model_fails_the_turn_and_stores_nothing_of_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        var claude = new FakeClaude(FakeClaude.Sse(Start() + TextBlock(0, "Half")
            + Event("error", """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""")));
        await using var db = database.NewContext();

        await Assert.ThrowsAnyAsync<AnthropicException>(() => Agent(db, claude, new CountingSendTool(), new TurnContext()).ChatAsync(Say("hi"), default));

        await using var check = database.NewContext();
        Assert.Empty(check.Messages.Where(m => m.Role == "assistant"));
    }

    [PostgresFact]
    public async Task Claude_gets_a_picture_as_an_image_and_one_it_refuses_does_not_block_the_conversation()
    {
        await using var database = await TestDatabase.CreateAsync();
        var pictures = new RecentPictures(TimeProvider.System);
        byte[] png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var claude = new FakeClaude(
            FakeClaude.Sse(Start() + TextBlock(0, "A letter.") + End("end_turn")),
            FakeClaude.Refuse(),
            FakeClaude.Sse(Start() + TextBlock(0, "Hello.") + End("end_turn")));

        async Task<Twin.Contracts.ChatResponse> SayAsync(Guid? id, string text, byte[]? image)
        {
            await using var db = database.NewContext();
            return await Agent(db, claude, new CountingSendTool(), new TurnContext(), localFallback: true, pictures).ChatAsync(new ChatRequest(id, text, "test", image), default);
        }

        var first = await SayAsync(null, "What is it?", png);
        var refused = await SayAsync(first.ConversationId, "And this?", png);
        var after = await SayAsync(first.ConversationId, "Hello", null);

        Assert.Equal("A letter.", first.Reply);
        await using var check = database.NewContext();
        var counted = check.TurnUsages.ToList(); // the refused one took no tokens
        Assert.Equal(2, counted.Count);
        Assert.All(counted, u => Assert.Equal(("claude-opus-5-5", 3L, 5L, 0.000112m), (u.Model, u.InputTokens, u.OutputTokens, u.CostUsd)));
        Assert.Contains("\"data\":\"" + Convert.ToBase64String(png) + "\"", claude.Requests[0]);
        Assert.Contains("\"media_type\":\"image/png\"", claude.Requests[0]);
        Assert.Equal(TurnText.For(null).NoPictures, refused.Reply);
        Assert.Equal("Hello.", after.Reply);
        Assert.DoesNotContain("media_type", claude.Requests[2]);
    }

    [PostgresFact]
    public async Task A_tool_input_cut_off_by_max_tokens_never_runs()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool { Risk = ToolRisk.Read };
        var claude = new FakeClaude(FakeClaude.Sse(Start() + TextBlock(0, "Provo. ") + ToolBlock(1, "toolu_1", "send_note", "{\"to\":\"m") + End("max_tokens")));
        await using var db = database.NewContext();

        var response = await Agent(db, claude, tool, new TurnContext()).ChatAsync(Say("note"), default);

        Assert.Equal(0, tool.Runs);
        Assert.Equal(TurnText.For(null).Truncated, response.Reply);
        await using var check = database.NewContext();
        Assert.Empty(check.Messages.Where(m => m.Role == "assistant"));
    }

    [PostgresFact]
    public async Task A_stream_that_ends_inside_a_tool_input_never_runs_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool { Risk = ToolRisk.Read };
        var cut = Start() + BlockStart(0, """{"type":"tool_use","id":"toolu_1","name":"send_note","input":{}}""") + Delta(0, """{"type":"input_json_delta","partial_json":"{\"to\":\"m"}""");
        var claude = new FakeClaude(FakeClaude.Sse(cut));
        await using var db = database.NewContext();

        await Record.ExceptionAsync(() => Agent(db, claude, tool, new TurnContext()).ChatAsync(Say("note"), default));

        Assert.Equal(0, tool.Runs);
        await using var check = database.NewContext();
        Assert.Empty(check.Messages.Where(m => m.Role == "assistant"));
    }

    [PostgresFact]
    public async Task Stopping_the_turn_while_text_streams_cancels_without_falling_back_or_storing_the_reply()
    {
        await using var database = await TestDatabase.CreateAsync();
        var claude = new FakeClaude(FakeClaude.ThenHang(Start() + BlockStart(0, """{"type":"text","text":""}""") + TextDelta(0, "Half")));
        using var cts = new CancellationTokenSource();
        var context = new TurnContext { Progress = _ => { cts.Cancel(); return Task.CompletedTask; } };
        await using var db = database.NewContext();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Agent(db, claude, new CountingSendTool(), context, localFallback: true).ChatAsync(Say("hi"), cts.Token));

        await using var check = database.NewContext();
        Assert.Empty(check.Messages.Where(m => m.Role == "assistant"));
    }

    private static readonly string HalfAnswer = Start() + BlockStart(0, """{"type":"text","text":""}""") + TextDelta(0, "Half");

    public static TheoryData<string> Cuts => new() { "io", "http-io", "early-end" };

    private static FakeClaude Cut(string kind) => new(kind switch
    {
        "io" => FakeClaude.ThenFail(HalfAnswer, () => new IOException("The connection was reset.")),
        "http-io" => FakeClaude.ThenFail(HalfAnswer, () => new HttpIOException(HttpRequestError.ResponseEnded, "The response ended prematurely.")),
        _ => FakeClaude.Sse(HalfAnswer),
    });

    [PostgresTheory]
    [MemberData(nameof(Cuts))]
    public async Task A_connection_cut_midway_answers_with_the_local_model(string kind)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        var response = await Agent(db, Cut(kind), new CountingSendTool(), new TurnContext(), localFallback: true).ChatAsync(Say("hi"), default);

        Assert.StartsWith(LocalChatFallback.ReplyPrefix, response.Reply);
        await using var check = database.NewContext();
        Assert.DoesNotContain(check.Messages.Where(m => m.Role == "assistant").Select(m => m.ContentJson).ToList(), c => c.Contains("Half"));
    }

    [PostgresTheory]
    [MemberData(nameof(Cuts))]
    public async Task A_connection_cut_midway_without_a_local_model_is_a_model_failure(string kind)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        var exception = await Record.ExceptionAsync(() => Agent(db, Cut(kind), new CountingSendTool(), new TurnContext()).ChatAsync(Say("hi"), default));

        Assert.NotNull(exception);
        Assert.Equal(TurnFailure.ModelDown, TurnFailure.Describe(exception, cancelled: false));
    }

    [PostgresFact]
    public async Task Twins_own_sentences_follow_the_stored_language()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using (var setup = database.NewContext())
        {
            await Twin.Brain.Settings.LanguageSetting.SetAsync(setup, "es", default);
        }

        var claude = new FakeClaude(FakeClaude.Sse(Start() + TextBlock(0, "x") + End("refusal")));
        await using var db = database.NewContext();

        var response = await Agent(db, claude, new CountingSendTool(), new TurnContext()).ChatAsync(Say("hi"), default);

        Assert.Equal(TurnText.For("es").Refusal, response.Reply);
        Assert.Equal("No puedo ayudarte con esta solicitud.", response.Reply);
    }

    [Fact]
    public void Every_language_has_its_own_sentences_and_unknown_ones_fall_back_to_English()
    {
        var english = TurnText.For(null);
        Assert.Equal(english, TurnText.For("xx"));
        foreach (var code in Twin.Brain.Settings.LanguageSetting.Supported.Where(c => c != "en"))
        {
            var text = TurnText.For(code);
            Assert.NotEqual(english.Refusal, text.Refusal);
            Assert.NotEqual(english.Truncated, text.Truncated);
            Assert.NotEqual(english.NoAnswer, text.NoAnswer);
        }
    }
}
