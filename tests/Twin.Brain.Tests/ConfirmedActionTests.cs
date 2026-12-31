using System.Text.Json;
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
using Twin.Brain.Tools;
using Twin.Contracts;

namespace Twin.Brain.Tests;

/// <summary>A tool that needs the user's confirmation and counts how many times it really ran.</summary>
internal sealed class CountingSendTool : ITwinTool
{
    private int _runs;
    public int Runs => _runs;
    public TaskCompletionSource Gate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool WaitForGate { get; set; }

    public string Name => "send_note";
    public string Description => "Sends a note.";
    public ToolRisk Risk { get; set; } = ToolRisk.Dangerous;
    public bool ReturnsUntrustedContent => false;
    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } =
        new Dictionary<string, JsonElement> { ["to"] = JsonDocument.Parse("""{"type":"string"}""").RootElement.Clone() };
    public IReadOnlyList<string> RequiredInputs => ["to"];

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _runs);
        if (WaitForGate)
        {
            await Gate.Task.WaitAsync(cancellationToken);
        }

        return "sent to " + input["to"].GetString();
    }
}

/// <summary>A chat model that asks for the tool once, then answers with text. Every later call answers with text.</summary>
internal sealed class AskThenAnswerChat(string toolName, string argumentsJson) : IChatClient
{
    private int _calls;

    public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        var message = Interlocked.Increment(ref _calls) == 1
            ? new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("call_1", toolName, JsonSerializer.Deserialize<Dictionary<string, object?>>(argumentsJson))])
            : new ChatMessage(ChatRole.Assistant, "Done.");
        return Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(message));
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

public class ConfirmedActionTests
{
    internal static AgentService NewAgent(TwinDbContext db, CountingSendTool tool, IChatClient chat, TurnContext? context = null, Twin.Brain.Episodes.EpisodeStore? episodes = null, RecentPictures? pictures = null)
    {
        var local = Options.Create(new LocalModelOptions
        {
            Provider = LocalModelProvider.OpenAICompatible, Endpoint = "http://localhost/v1", Model = "m",
        });
        var memory = Options.Create(new MemoryOptions());
        return new AgentService(
            db, [tool], new ToolPolicy(),
            new McpToolHub(null!, Options.Create(new McpOptions()), Options.Create(new TwinOptions()), TimeProvider.System, NullLoggerFactory.Instance),
            new MemoryStore(db, memory, TimeProvider.System, NullLogger<MemoryStore>.Instance),
            context ?? new TurnContext(), memory, Options.Create(new TwinOptions { Provider = ChatProvider.Local }), TimeProvider.System,
            new ConversationLocks(), new PersonaStore(db, TimeProvider.System), NullLogger<AgentService>.Instance,
            new LocalChatFallback(chat, local), chat, episodes: episodes, pictures: pictures);
    }

    private static async Task<(Guid ConversationId, Guid ActionId)> ProposeAsync(TestDatabase database, CountingSendTool tool)
    {
        await using var db = database.NewContext();
        var response = await NewAgent(db, tool, new AskThenAnswerChat("send_note", """{"to":"me"}""")).ChatAsync(new ChatRequest(null, "Send me a note", "test"), default);
        return (response.ConversationId, Assert.Single(response.PendingActions).Id);
    }

    [PostgresFact]
    public async Task A_proposal_does_not_run_the_tool()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool();

        await ProposeAsync(database, tool);

        Assert.Equal(0, tool.Runs);
    }

    [PostgresFact]
    public async Task Confirming_runs_the_stored_arguments_once()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool();
        var (_, actionId) = await ProposeAsync(database, tool);

        await using var db = database.NewContext();
        var response = await NewAgent(db, tool, new AskThenAnswerChat("none", "{}")).ResolveActionAsync(actionId, confirmed: true, default);

        Assert.NotNull(response);
        Assert.Equal(1, tool.Runs);
        await using var check = database.NewContext();
        var action = await check.PendingActions.FindAsync(actionId);
        Assert.Equal(PendingActionStatus.Confirmed, action!.Status);
        Assert.Contains("sent to me", action.Result);
    }

    [PostgresFact]
    public async Task Rejecting_never_runs_the_tool_and_a_later_confirm_does_nothing()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool();
        var (_, actionId) = await ProposeAsync(database, tool);

        await using (var db = database.NewContext())
        {
            Assert.NotNull(await NewAgent(db, tool, new AskThenAnswerChat("none", "{}")).ResolveActionAsync(actionId, confirmed: false, default));
        }

        await using (var db = database.NewContext())
        {
            Assert.Null(await NewAgent(db, tool, new AskThenAnswerChat("none", "{}")).ResolveActionAsync(actionId, confirmed: true, default));
        }

        Assert.Equal(0, tool.Runs);
    }

    [PostgresFact]
    public async Task Confirming_twice_in_a_row_runs_the_tool_once()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool();
        var (_, actionId) = await ProposeAsync(database, tool);

        await using (var db = database.NewContext())
        {
            Assert.NotNull(await NewAgent(db, tool, new AskThenAnswerChat("none", "{}")).ResolveActionAsync(actionId, confirmed: true, default));
        }

        await using (var db = database.NewContext())
        {
            Assert.Null(await NewAgent(db, tool, new AskThenAnswerChat("none", "{}")).ResolveActionAsync(actionId, confirmed: true, default));
        }

        Assert.Equal(1, tool.Runs);
    }

    [PostgresFact]
    public async Task Two_confirmations_at_the_same_time_run_the_tool_once()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool { WaitForGate = true };
        var (_, actionId) = await ProposeAsync(database, tool);

        await using var db1 = database.NewContext();
        await using var db2 = database.NewContext();
        var first = NewAgent(db1, tool, new AskThenAnswerChat("none", "{}")).ResolveActionAsync(actionId, confirmed: true, default);
        var second = NewAgent(db2, tool, new AskThenAnswerChat("none", "{}")).ResolveActionAsync(actionId, confirmed: true, default);
        await Task.Delay(500); // both have read the action; the first one is inside the tool
        tool.Gate.SetResult();
        var results = await Task.WhenAll(first, second);

        Assert.Equal(1, tool.Runs);
        Assert.Single(results, r => r is not null);
    }
}
