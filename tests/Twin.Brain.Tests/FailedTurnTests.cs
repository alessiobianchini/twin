using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Twin.Brain.Agent;
using Twin.Brain.Data;
using Twin.Brain.Policy;
using Twin.Contracts;

namespace Twin.Brain.Tests;

/// <summary>What a turn leaves behind when the model stops answering.</summary>
public class FailedTurnTests
{
    /// <summary>Asks for the given number of tool calls, one at a time, then is gone.</summary>
    private sealed class DyingChat(int toolCalls) : IChatClient
    {
        private int _calls;

        public Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            _calls++ < toolCalls
                ? Task.FromResult(new Microsoft.Extensions.AI.ChatResponse(new ChatMessage(ChatRole.Assistant,
                    [new FunctionCallContent("call_" + _calls, "send_note", new Dictionary<string, object?> { ["to"] = "me" })])))
                : throw new AggregateException(new HttpRequestException("no route"));

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static async Task FailAsync(TestDatabase database, CountingSendTool tool, int toolCalls, Guid? conversation = null)
    {
        await using var db = database.NewContext();
        await Assert.ThrowsAsync<AggregateException>(() =>
            ConfirmedActionTests.NewAgent(db, tool, new DyingChat(toolCalls)).ChatAsync(new ChatRequest(conversation, "Hello", "test"), default));
    }

    [PostgresFact]
    public async Task A_new_conversation_the_model_never_answered_is_not_kept()
    {
        await using var database = await TestDatabase.CreateAsync();

        await FailAsync(database, new CountingSendTool(), toolCalls: 0);

        await using var db = database.NewContext();
        Assert.Empty(await db.Conversations.ToListAsync());
        Assert.Empty(await db.Messages.ToListAsync());
    }

    [PostgresFact]
    public async Task A_conversation_that_was_already_there_is_kept()
    {
        await using var database = await TestDatabase.CreateAsync();
        Guid id;
        await using (var db = database.NewContext())
        {
            id = (await ConfirmedActionTests.NewAgent(db, new CountingSendTool(), new AskThenAnswerChat("none", "{}")).ChatAsync(new ChatRequest(null, "Hello", "test"), default)).ConversationId;
        }

        await FailAsync(database, new CountingSendTool(), toolCalls: 0, id);

        await using var check = database.NewContext();
        Assert.Equal(id, Assert.Single(await check.Conversations.ToListAsync()).Id);
    }

    [PostgresFact]
    public async Task What_a_tool_did_before_the_model_was_gone_is_in_the_log_and_the_conversation_stays()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool { Risk = ToolRisk.Write };

        await FailAsync(database, tool, toolCalls: 1);

        Assert.Equal(1, tool.Runs);
        await using var db = database.NewContext();
        Assert.Equal("send_note", Assert.Single(await db.AuditLog.ToListAsync()).ToolName);
        Assert.Single(await db.Conversations.ToListAsync());
    }

    [PostgresTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_confirmed_or_rejected_action_says_how_it_went_even_without_the_model(bool confirmed)
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool();
        await FailAsync(database, tool, toolCalls: 1);

        await using var db = database.NewContext();
        var action = await db.PendingActions.SingleAsync();
        var response = await ConfirmedActionTests.NewAgent(db, tool, new DyingChat(0)).ResolveActionAsync(action.Id, confirmed, default);

        Assert.Equal(confirmed ? 1 : 0, tool.Runs);
        Assert.Contains(confirmed ? "sent to me" : "not done", response!.Reply);
    }

    [PostgresFact]
    public async Task An_action_proposed_before_the_model_was_gone_can_still_be_confirmed()
    {
        await using var database = await TestDatabase.CreateAsync();

        await FailAsync(database, new CountingSendTool(), toolCalls: 1);

        await using var db = database.NewContext();
        Assert.Equal(PendingActionStatus.Pending, Assert.Single(await db.PendingActions.ToListAsync()).Status);
    }
}
