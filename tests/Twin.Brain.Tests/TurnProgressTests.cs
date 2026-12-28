using Twin.Brain.Agent;
using Twin.Contracts;

namespace Twin.Brain.Tests;

public class TurnProgressTests
{
    [PostgresFact]
    public async Task A_turn_reports_the_tool_it_runs_and_the_action_it_proposes()
    {
        await using var database = await TestDatabase.CreateAsync();
        var events = new List<string>();
        var context = new TurnContext { Progress = e => { events.Add(e.Type + ":" + e.Tool); return Task.CompletedTask; } };
        await using var db = database.NewContext();

        await ConfirmedActionTests.NewAgent(db, new CountingSendTool(), new AskThenAnswerChat("send_note", """{"to":"me"}"""), context)
            .ChatAsync(new ChatRequest(null, "Send me a note", "test"), default);

        Assert.Equal(["tool_started:send_note", "tool_finished:send_note", "pending_action:send_note", "text:"], events);
    }

    [PostgresFact]
    public async Task A_listening_client_gets_the_answer_text_as_it_is_written()
    {
        await using var database = await TestDatabase.CreateAsync();
        var texts = new List<string>();
        var context = new TurnContext { Progress = e => { if (e.Type == "text") { texts.Add(Sse.Format(e)); } return Task.CompletedTask; } };
        await using var db = database.NewContext();

        var response = await ConfirmedActionTests.NewAgent(db, new CountingSendTool(), new AskThenAnswerChat("send_note", """{"to":"me"}"""), context)
            .ChatAsync(new ChatRequest(null, "Send me a note", "test"), default);

        Assert.Equal("event: text\ndata: {\"text\":\"Done.\"}\n\n", Assert.Single(texts));
        Assert.Equal("Done.", response.Reply);
    }

    [PostgresFact]
    public async Task A_cancelled_turn_starts_no_tool()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool();
        using var cts = new CancellationTokenSource();
        var context = new TurnContext { Progress = e => { if (e.Type == "tool_started") { cts.Cancel(); } return Task.CompletedTask; } };
        await using var db = database.NewContext();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ConfirmedActionTests.NewAgent(db, tool, new AskThenAnswerChat("send_note", """{"to":"me"}"""), context)
                .ChatAsync(new ChatRequest(null, "Send me a note", "test"), cts.Token));

        Assert.Equal(0, tool.Runs);
    }

    [Fact]
    public void An_event_is_written_in_the_server_sent_events_format()
    {
        var text = Sse.Format(new TurnEvent("tool_started", "search_memory"));

        Assert.Equal("event: tool_started\ndata: {\"tool\":\"search_memory\"}\n\n", text);
    }
}
