using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Agent;
using Twin.Brain.Data;
using Twin.Brain.Episodes;
using Twin.Brain.LocalModel;
using Twin.Contracts;

namespace Twin.Brain.Tests;

public class EarlierMessagesTests
{
    private const string Thinking = """{"type":"thinking","thinking":"hm","signature":"s"}""";

    private static string Text(string text) => JsonSerializer.Serialize(new[] { new { type = "text", text } });

    private static List<StoredMessage> Exchanges(int count) =>
        [.. Enumerable.Range(0, count * 2).Select(i => new StoredMessage(i, i % 2 == 0 ? "user" : "assistant", Text($"message {i}")))];

    /// <summary>Answers every call with the same text and keeps what it was sent.</summary>
    private sealed class RecordingChat(string answer) : IChatClient
    {
        public List<List<ChatMessage>> Calls { get; } = [];
        public bool Down { get; set; }

        public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls.Add([.. messages]);
            return Down ? throw new HttpRequestException("down") : Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(new ChatMessage(ChatRole.Assistant, answer)));
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates())
            {
                yield return update;
            }
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [Fact]
    public void A_short_conversation_is_not_cut() =>
        Assert.Null(EarlierMessages.CutAt(Exchanges(6), new HistoryLimits(12, int.MaxValue)));

    [Fact]
    public void A_long_one_keeps_about_half_the_limit_and_starts_with_something_the_user_said()
    {
        Assert.Equal(8, EarlierMessages.CutAt(Exchanges(7), new HistoryLimits(12, int.MaxValue)));
        Assert.Equal(6, EarlierMessages.CutAt(Exchanges(5), new HistoryLimits(int.MaxValue, Text("message 0").Length * 8)));
    }

    [Fact]
    public void A_cut_never_falls_between_a_tool_call_and_its_result()
    {
        List<StoredMessage> messages =
        [
            new(0, "user", Text("first")), new(1, "assistant", Text("ok")), new(2, "user", Text("look")),
            new(3, "assistant", """[{"type":"tool_use","id":"a","name":"t","input":{}}]"""), new(4, "user", """[{"type":"tool_result","tool_use_id":"a","content":"r"}]"""),
            new(5, "assistant", """[{"type":"tool_use","id":"b","name":"t","input":{}}]"""), new(6, "user", """[{"type":"tool_result","tool_use_id":"b","content":"r"}]"""),
            new(7, "assistant", Text("found")),
        ];

        Assert.Equal(2, EarlierMessages.CutAt(messages, new HistoryLimits(4, int.MaxValue)));
        Assert.Null(EarlierMessages.CutAt(messages[2..], new HistoryLimits(4, int.MaxValue))); // one long turn: nothing to cut
    }

    [Fact]
    public void Claude_gets_the_summary_first_and_no_thinking_that_belongs_to_the_part_cut_away()
    {
        List<StoredMessage> messages = [new(4, "user", Text("next")), new(5, "assistant", $$"""[{{Thinking}},{"type":"text","text":"yes"}]"""), new(6, "assistant", $"[{Thinking}]")];

        var cut = EarlierMessages.ForClaude(messages, "The cat is called Miso.", cut: true);
        var whole = EarlierMessages.ForClaude(messages, null, cut: false);

        Assert.Equal(2, cut.Count);
        Assert.Matches("summary.*Miso.*next", cut[0].ContentJson);
        Assert.DoesNotContain("thinking", cut[1].ContentJson);
        Assert.Equal(messages.Select(m => m.ContentJson), whole.Select(m => m.ContentJson));
    }

    private static async Task<Guid> LongConversationAsync(TestDatabase database)
    {
        await using var db = database.NewContext();
        var id = Guid.CreateVersion7();
        db.Conversations.Add(new Conversation { Id = id, Channel = "test", CreatedAt = DateTimeOffset.UtcNow });
        db.Messages.AddRange(Exchanges(7).Select(m => new ConversationMessage
        {
            ConversationId = id, Sequence = m.Sequence, Role = m.Role, ContentJson = m.ContentJson, CreatedAt = DateTimeOffset.UtcNow,
        }));
        await db.SaveChangesAsync();
        return id;
    }

    private static EarlierMessagesService Service(TestDatabase database, IChatClient chat) => new(
        new ServiceCollection().AddScoped(_ => database.NewContext()).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
        Options.Create(new TwinOptions { Provider = ChatProvider.Local }), TimeProvider.System, NullLogger<EarlierMessagesService>.Instance,
        new LocalChatFallback(chat, Options.Create(new LocalModelOptions { Provider = LocalModelProvider.OpenAICompatible, Endpoint = "http://localhost/v1", Model = "m" })));

    [PostgresFact]
    public async Task The_next_turn_gets_a_summary_in_place_of_the_older_messages()
    {
        await using var database = await TestDatabase.CreateAsync();
        var id = await LongConversationAsync(database);
        var chat = new RecordingChat("The user's cat is called Miso.");
        var service = Service(database, chat);

        Assert.Equal(1, await service.RunOnceAsync(default));
        Assert.Equal(0, await service.RunOnceAsync(default)); // short enough now
        await using (var db = database.NewContext())
        {
            await ConfirmedActionTests.NewAgent(db, new CountingSendTool(), chat).ChatAsync(new ChatRequest(id, "And now?", "test"), default);
        }

        Assert.Contains("message 0", string.Concat(chat.Calls[0].Select(m => m.Text)));
        var turn = chat.Calls[^1].Where(m => m.Role != ChatRole.System).ToList();
        Assert.Equal(ChatRole.User, turn[0].Role);
        Assert.Contains("Miso", string.Concat(turn[0].Contents.OfType<TextContent>().Select(c => c.Text)));
        Assert.DoesNotContain(turn, m => m.Text.Contains("message 7"));
        Assert.Contains(turn, m => m.Text.Contains("message 8"));
        await using var after = database.NewContext();
        Assert.Equal(Enumerable.Range(0, 16), await after.Messages.Where(m => m.ConversationId == id).Select(m => m.Sequence).Order().ToListAsync());
    }

    private sealed class NotesClaude(string stopReason, string content) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(cancellationToken));
            return new(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent($$$"""{"id":"msg_0","type":"message","role":"assistant","model":"claude-opus-5-5","content":{{{content}}},"stop_reason":"{{{stopReason}}}","stop_sequence":null,"usage":{"input_tokens":1,"output_tokens":1}}""", System.Text.Encoding.UTF8, "application/json"),
            };
        }
    }

    private static EarlierMessagesService ClaudeService(TestDatabase database, HttpMessageHandler claude) => new(
        new ServiceCollection().AddScoped(_ => database.NewContext()).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
        Options.Create(new TwinOptions()), TimeProvider.System, NullLogger<EarlierMessagesService>.Instance,
        claude: new Anthropic.AnthropicClient { ApiKey = "test", HttpClient = new HttpClient(claude), MaxRetries = 0 });

    private static async Task<Guid> HugeConversationAsync(TestDatabase database)
    {
        var id = await LongConversationAsync(database);
        await using var db = database.NewContext();
        var first = await db.Messages.SingleAsync(m => m.ConversationId == id && m.Sequence == 0);
        first.ContentJson = Text("The cat is called Miso. " + new string('x', 121_000));
        await db.SaveChangesAsync();
        return id;
    }

    [PostgresFact]
    public async Task Without_a_local_model_Claude_writes_the_notes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var id = await HugeConversationAsync(database);
        var claude = new NotesClaude("end_turn", """[{"type":"text","text":"The cat is called Miso."}]""");

        Assert.Equal(1, await ClaudeService(database, claude).RunOnceAsync(default));

        await using var db = database.NewContext();
        var conversation = await db.Conversations.SingleAsync(c => c.Id == id);
        Assert.Equal(("The cat is called Miso.", 2), (conversation.EarlierSummary, conversation.SummarisedUpTo));
        var request = JsonDocument.Parse(claude.Requests[0]).RootElement;
        Assert.Contains("Miso", request.GetProperty("messages").ToString());
        Assert.False(request.TryGetProperty("tools", out _));
        Assert.Equal("low", request.GetProperty("output_config").GetProperty("effort").GetString());
    }

    [PostgresTheory]
    [InlineData("refusal", "[]")]
    [InlineData("max_tokens", """[{"type":"text","text":"The cat is"}]""")]
    public async Task Nothing_is_cut_when_Claude_did_not_finish_the_notes(string stopReason, string content)
    {
        await using var database = await TestDatabase.CreateAsync();
        var id = await HugeConversationAsync(database);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ClaudeService(database, new NotesClaude(stopReason, content)).RunOnceAsync(default));

        await using var db = database.NewContext();
        Assert.Equal(0, (await db.Conversations.SingleAsync(c => c.Id == id)).SummarisedUpTo);
    }

    [PostgresFact]
    public async Task Nothing_is_cut_while_the_model_is_down_and_a_summary_that_looks_secret_is_not_kept()
    {
        await using var database = await TestDatabase.CreateAsync();
        var id = await LongConversationAsync(database);

        await Assert.ThrowsAnyAsync<Exception>(() => Service(database, new RecordingChat("") { Down = true }).RunOnceAsync(default));
        await using (var db = database.NewContext())
        {
            Assert.Equal(0, (await db.Conversations.SingleAsync(c => c.Id == id)).SummarisedUpTo);
        }

        await Service(database, new RecordingChat("The password is: hunter2-hunter2")).RunOnceAsync(default);
        await using var after = database.NewContext();
        var conversation = await after.Conversations.SingleAsync(c => c.Id == id);
        Assert.Null(conversation.EarlierSummary);
        Assert.Equal(8, conversation.SummarisedUpTo);
    }

    [Fact]
    public void Recalled_summaries_are_not_summarised_as_if_the_user_had_said_them()
    {
        var recalled = EpisodeSummary.Format([new RecalledEpisode(Guid.NewGuid(), "Bought a bike.", DateTimeOffset.UtcNow, 1)], TimeZoneInfo.Utc)!;

        Assert.Equal("hello", EpisodeSummary.TextOf(JsonSerializer.Serialize(new[] { new { type = "text", text = recalled }, new { type = "text", text = "hello" } })));
    }
}
