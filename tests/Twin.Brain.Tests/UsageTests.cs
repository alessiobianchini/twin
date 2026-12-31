using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Twin.Brain.Data;
using Twin.Brain.Policy;
using Twin.Brain.Usage;
using Twin.Contracts;

namespace Twin.Brain.Tests;

public class UsageTests
{
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

    private static TurnUsage Turn(string at, int ms, decimal? cost = 0.01m, string model = "claude-opus-5-5") =>
        new() { At = DateTimeOffset.Parse(at, System.Globalization.CultureInfo.InvariantCulture), Model = model, InputTokens = 10, CacheWriteTokens = 20, CacheReadTokens = 70, OutputTokens = 5, CostUsd = cost, DurationMs = ms };

    [Fact]
    public void The_cost_of_a_turn_is_the_sum_of_its_calls()
    {
        var counter = new UsageCounter();
        counter.Add("claude-opus-5-5", input: 1_000, cacheWrite: 2_000, cacheRead: 100_000, output: 500);
        counter.Add("claude-opus-5-5", input: 0, cacheWrite: 0, cacheRead: 0, output: 1_000);

        var usage = counter.Finish(DateTimeOffset.UnixEpoch, TimeSpan.FromSeconds(2))!;

        Assert.Equal(0.004m + 0.01m + 0.02m + 0.01m + 0.02m, usage.CostUsd);
        Assert.Equal((1_000, 2_000, 100_000, 1_500, 2_000), (usage.InputTokens, usage.CacheWriteTokens, usage.CacheReadTokens, usage.OutputTokens, usage.DurationMs));
    }

    [Fact]
    public void A_model_without_a_known_price_has_no_cost()
    {
        var counter = new UsageCounter();
        counter.Add("claude-opus-5-5", 1, 1, 1, 1);
        counter.Add("some-local-model", 1, 0, 0, 1);
        counter.Add("claude-opus-5-5", 1, 1, 1, 1);

        Assert.Null(counter.Finish(DateTimeOffset.UnixEpoch, TimeSpan.Zero)!.CostUsd);
        Assert.Null(new UsageCounter().Finish(DateTimeOffset.UnixEpoch, TimeSpan.Zero));
    }

    [Fact]
    public void A_long_prompt_costs_more_on_haiku()
    {
        Assert.Equal(0.10m, ModelPrices.Find("claude-haiku-5-5", 100_000)!.Input);
        Assert.Equal(0.50m, ModelPrices.Find("claude-haiku-5-5", 100_001)!.Input);
    }

    [Fact]
    public void Totals_follow_the_days_of_the_user_and_each_model()
    {
        var now = DateTimeOffset.Parse("2026-12-31T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        var report = UsageSummary.Build(
        [
            Turn("2026-11-30T23:30:00Z", 1_000), // already December in Rome
            Turn("2026-12-31T08:00:00Z", 3_000), Turn("2026-12-31T09:00:00Z", 9_000), Turn("2026-12-31T10:00:00Z", 4_000),
            Turn("2026-12-31T10:00:00Z", 500, cost: null, model: "local"),
            Turn("2026-05-01T10:00:00Z", 1),
        ], Rome, now);

        Assert.Equal([("2026-12", "claude-opus-5-5", 4), ("2026-12", "local", 1)], report.Months.Select(r => (r.Period, r.Model, r.Replies)));
        Assert.Equal((3_500, 9_000, 0.04m, 400L, 20L), (report.Months[0].MedianMs, report.Months[0].SlowestMs, report.Months[0].CostUsd, report.Months[0].InputTokens, report.Months[0].OutputTokens));
        Assert.Null(report.Months[1].CostUsd);
        Assert.Equal(["2026-12-31", "2026-12-31"], report.Days.Select(r => r.Period));
        Assert.Equal(4_000, report.Days[0].MedianMs);
    }

    /// <summary>Calls a tool, then answers; every call reports 100 tokens in (40 from the cache) and 7 out.</summary>
    private sealed class CountedChat : IChatClient
    {
        private readonly AskThenAnswerChat _inner = new("send_note", """{"to":"me"}""");

        public async Task<Microsoft.Extensions.AI.ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var response = await _inner.GetResponseAsync(messages, options, cancellationToken);
            response.Usage = new UsageDetails { InputTokenCount = 100, CachedInputTokenCount = 40, OutputTokenCount = 7 };
            return response;
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    [PostgresFact]
    public async Task A_local_turn_is_counted_with_all_its_calls()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using (var db = database.NewContext())
        {
            await ConfirmedActionTests.NewAgent(db, new CountingSendTool { Risk = ToolRisk.Read }, new CountedChat()).ChatAsync(new ChatRequest(null, "Hello", "test"), default);
        }

        await using var check = database.NewContext();
        var usage = Assert.Single(await check.TurnUsages.ToListAsync());
        Assert.Equal(("m", 120L, 80L, 14L), (usage.Model, usage.InputTokens, usage.CacheReadTokens, usage.OutputTokens));
        Assert.Null(usage.CostUsd);
    }
}
