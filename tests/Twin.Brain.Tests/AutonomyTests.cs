using System.Text.Json;
using Twin.Brain.Autonomy;
using Twin.Brain.Data;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Tests;

public class AutonomyTests
{
    private static readonly Dictionary<string, JsonElement> NoInput = [];

    private sealed class FakeTool(string name, ToolRisk risk) : ITwinTool
    {
        public int Calls { get; private set; }
        public string Name => name;
        public string Description => "fake";
        public ToolRisk Risk => risk;
        public bool ReturnsUntrustedContent => false;
        public IReadOnlyDictionary<string, JsonElement> InputProperties => new Dictionary<string, JsonElement>();
        public IReadOnlyList<string> RequiredInputs => [];
        public Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult("done");
        }
    }

    [Fact]
    public async Task A_write_tool_the_user_wants_to_approve_is_not_run_on_its_own()
    {
        var tool = new FakeTool("create_task", ToolRisk.Write);
        var dispatcher = new ToolDispatcher([tool], new ToolPolicy(), alwaysAsk: new HashSet<string> { "create_task" });

        var result = await dispatcher.DispatchAsync("create_task", NoInput, false, default);

        Assert.Equal(PolicyDecision.RequireConfirmation, result.Decision);
        Assert.Equal(0, tool.Calls);
    }

    [Fact]
    public async Task Other_write_tools_still_run_on_their_own()
    {
        var tool = new FakeTool("remember", ToolRisk.Write);
        var dispatcher = new ToolDispatcher([tool], new ToolPolicy(), alwaysAsk: new HashSet<string> { "create_task" });

        var result = await dispatcher.DispatchAsync("remember", NoInput, false, default);

        Assert.Equal(PolicyDecision.Allow, result.Decision);
        Assert.Equal(1, tool.Calls);
    }

    [Theory]
    [InlineData(ToolRisk.Read)]
    [InlineData(ToolRisk.Dangerous)]
    public void The_rule_only_tightens_write_tools_it_never_relaxes_or_blocks_others(ToolRisk risk)
    {
        var plain = new ToolPolicy().Evaluate(risk, false);

        Assert.Equal(plain, new ToolPolicy().Evaluate(risk, false, alwaysAsk: true));
    }

    [Fact]
    public void Only_write_tools_can_be_given_a_rule()
    {
        Assert.True(AutonomyRules.CanSetRule(ToolRisk.Write));
        Assert.False(AutonomyRules.CanSetRule(ToolRisk.Read));
        Assert.False(AutonomyRules.CanSetRule(ToolRisk.Dangerous));
    }

    private static AuditEntry Entry(string tool, string decision, bool error = false, string outcome = "ok", int minute = 0) =>
        new() { ToolName = tool, InputJson = "{}", Decision = decision, Outcome = outcome, IsError = error, At = new DateTimeOffset(2026, 12, 23, 10, minute, 0, TimeSpan.Zero) };

    [Fact]
    public void The_digest_lists_what_ran_on_its_own_newest_first_with_how_to_undo_it()
    {
        ToolRisk? RiskOf(string name) => name switch { "remember" or "schedule_reminder" => ToolRisk.Write, "send_email" => ToolRisk.Dangerous, "search_memory" => ToolRisk.Read, _ => null };
        var entries = new[]
        {
            Entry("remember", "Allow", minute: 1),
            Entry("search_memory", "Allow", minute: 2),
            Entry("send_email", "RequireConfirmation", minute: 3),
            Entry("schedule_reminder", "Allow", minute: 4),
            Entry("gone_tool", "Allow", minute: 5),
        };

        var digest = AutonomyDigest.Build(entries, RiskOf);

        Assert.Equal(["schedule_reminder", "remember"], digest.Select(d => d.Tool));
        Assert.Equal("cancel_reminder", digest[0].Undo);
        Assert.Contains("forget", digest[1].Undo);
    }

    [Fact]
    public void A_rule_for_the_first_few_times_stops_asking_once_that_many_were_confirmed()
    {
        AutonomyRule[] rules =
        [
            new() { Tool = "always" },
            new() { Tool = "first_three", AskFirst = 3 },
            new() { Tool = "done_asking", AskFirst = 2 },
        ];
        var confirmed = new Dictionary<string, int> { ["first_three"] = 2, ["done_asking"] = 2, ["always"] = 50 };

        var asked = AutonomyRules.ToolsToAsk(rules, confirmed);

        Assert.Equal(["always", "first_three"], asked.Order());
    }

    [Fact]
    public void A_tool_never_confirmed_before_is_asked_about_under_a_first_n_rule()
    {
        Assert.Contains("t", AutonomyRules.ToolsToAsk([new AutonomyRule { Tool = "t", AskFirst = 1 }], new Dictionary<string, int>()));
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void The_count_must_be_a_small_positive_number(int first, bool valid) => Assert.Equal(valid, AutonomyRules.IsValidCount(first));

    [Fact]
    public void A_saved_fact_can_be_undone_with_one_click_and_nothing_else_can()
    {
        var id = Guid.NewGuid();
        var entries = new[]
        {
            Entry("remember", "Allow", outcome: $"Saved fact {id}.", minute: 1),
            Entry("remember", "Allow", outcome: $"Already remembered ({id}): x Nothing was saved.", minute: 2),
            Entry("remember", "Allow", error: true, outcome: $"Saved fact {id}.", minute: 3),
            Entry("schedule_reminder", "Allow", outcome: $"Saved fact {id}.", minute: 4),
        };

        var digest = AutonomyDigest.Build(entries, _ => ToolRisk.Write);

        Assert.Equal([false, false, false, true], digest.Select(d => d.UndoFactId is not null));
        Assert.Equal(id, digest.Single(d => d.UndoFactId is not null).UndoFactId);
    }

    [Fact]
    public void A_reminder_set_on_its_own_can_be_cancelled_with_one_click()
    {
        var id = Guid.NewGuid();
        var entries = new[]
        {
            Entry("schedule_reminder", "Allow", outcome: $"Reminder {id} set for 2026-12-30T09:00:00+01:00: call Marco", minute: 1),
            Entry("schedule_reminder", "Allow", outcome: "'due' must be an ISO-8601 date and time.", minute: 2),
        };

        var digest = AutonomyDigest.Build(entries, _ => ToolRisk.Write);

        Assert.Null(digest[0].UndoReminderId);
        Assert.Equal(id, digest[1].UndoReminderId);
    }

    [PostgresFact]
    public async Task Scheduling_a_reminder_reports_its_id_so_it_can_be_cancelled()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new Twin.Brain.Reminders.ReminderStore(db, new FixedTime(new DateTimeOffset(2026, 12, 26, 9, 0, 0, TimeSpan.Zero)));
        var tool = new Twin.Brain.Reminders.ScheduleReminderTool(store);

        var outcome = await tool.ExecuteAsync(new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["text"] = System.Text.Json.JsonSerializer.SerializeToElement("call Marco"),
            ["due"] = System.Text.Json.JsonSerializer.SerializeToElement("2026-12-30T09:00:00+01:00"),
        }, default);

        var entry = Entry("schedule_reminder", "Allow", outcome: outcome);
        Assert.NotNull(AutonomyDigest.Build([entry], _ => ToolRisk.Write).Single().UndoReminderId);
    }

    [Fact]
    public void An_action_without_an_undo_says_so_instead_of_staying_silent()
    {
        var digest = AutonomyDigest.Build([Entry("create_task", "Allow")], _ => ToolRisk.Write);

        Assert.Contains("cannot be undone", digest.Single().Undo);
    }

    [Fact]
    public void A_long_outcome_is_shortened_and_a_failure_is_marked()
    {
        var digest = AutonomyDigest.Build([Entry("remember", "Allow", error: true, outcome: new string('x', 1000))], _ => ToolRisk.Write);

        var item = digest.Single();
        Assert.True(item.IsError);
        Assert.True(item.Summary!.Length <= AutonomyDigest.MaxSummary + 1);
    }
}

public class AutonomyAgentTests
{
    [PostgresFact]
    public async Task A_saved_rule_makes_the_agent_ask_before_a_write_tool_runs()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var seed = database.NewContext();
        seed.AutonomyRules.Add(new Twin.Brain.Autonomy.AutonomyRule { Tool = "send_note", UpdatedAt = DateTimeOffset.UtcNow });
        await seed.SaveChangesAsync();
        var tool = new CountingSendTool { Risk = ToolRisk.Write };
        await using var db = database.NewContext();

        var response = await ConfirmedActionTests.NewAgent(db, tool, new AskThenAnswerChat("send_note", """{"to":"me"}"""))
            .ChatAsync(new Twin.Contracts.ChatRequest(null, "Send me a note", "test"), default);

        Assert.Equal(0, tool.Runs);
        Assert.Single(response.PendingActions);
    }

    [PostgresFact]
    public async Task A_first_n_rule_asks_while_fewer_than_n_were_confirmed() => await FirstNAsync(confirmedBefore: 0, expectedRuns: 0, asks: true);

    [PostgresFact]
    public async Task A_first_n_rule_lets_the_tool_run_once_n_were_confirmed() => await FirstNAsync(confirmedBefore: 1, expectedRuns: 1, asks: false);

    private static async Task FirstNAsync(int confirmedBefore, int expectedRuns, bool asks)
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var seed = database.NewContext();
        seed.AutonomyRules.Add(new Twin.Brain.Autonomy.AutonomyRule { Tool = "send_note", UpdatedAt = DateTimeOffset.UtcNow, AskFirst = 1 });
        for (var i = 0; i < confirmedBefore; i++)
        {
            seed.AuditLog.Add(new AuditEntry { ConversationId = Guid.NewGuid(), ToolName = "send_note", InputJson = "{}", Decision = "Confirmed", At = DateTimeOffset.UtcNow });
        }

        await seed.SaveChangesAsync();
        var tool = new CountingSendTool { Risk = ToolRisk.Write };
        await using var db = database.NewContext();

        var response = await ConfirmedActionTests.NewAgent(db, tool, new AskThenAnswerChat("send_note", """{"to":"me"}"""))
            .ChatAsync(new Twin.Contracts.ChatRequest(null, "Send me a note", "test"), default);

        Assert.Equal(expectedRuns, tool.Runs);
        Assert.Equal(asks, response.PendingActions.Count == 1);
    }

    [PostgresFact]
    public async Task Without_a_rule_the_same_write_tool_runs_on_its_own()
    {
        await using var database = await TestDatabase.CreateAsync();
        var tool = new CountingSendTool { Risk = ToolRisk.Write };
        await using var db = database.NewContext();

        var response = await ConfirmedActionTests.NewAgent(db, tool, new AskThenAnswerChat("send_note", """{"to":"me"}"""))
            .ChatAsync(new Twin.Contracts.ChatRequest(null, "Send me a note", "test"), default);

        Assert.Equal(1, tool.Runs);
        Assert.Empty(response.PendingActions);
    }
}

public class AutonomyInjectionTests
{
    // Rules are changed only through the signed-in API. If a tool could reach them, text read from an email could loosen them.
    [Fact]
    public void No_tool_can_reach_the_autonomy_rules()
    {
        var tools = typeof(ITwinTool).Assembly.GetTypes().Where(t => typeof(ITwinTool).IsAssignableFrom(t) && t is { IsClass: true, IsAbstract: false });

        var reaching = tools.Where(t => t.GetConstructors().SelectMany(c => c.GetParameters())
            .Any(p => p.ParameterType == typeof(TwinDbContext) || p.ParameterType.Namespace == "Twin.Brain.Autonomy")).Select(t => t.Name).ToList();

        Assert.Empty(reaching);
        Assert.NotEmpty(tools);
    }
}
