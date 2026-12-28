using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class EmbeddingKeepWarmTests
{
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    [Fact]
    public async Task A_successful_ping_marks_embeddings_healthy_and_records_when()
    {
        var time = new FixedTime(new DateTimeOffset(2026, 12, 21, 10, 0, 0, TimeSpan.Zero));
        var health = new EmbeddingHealth();

        await EmbeddingKeepWarm.PingAsync(_ => Task.CompletedTask, health, time);

        Assert.True(health.Healthy);
        Assert.Equal(time.GetUtcNow(), health.CheckedAt);
    }

    [Fact]
    public async Task A_failed_ping_marks_embeddings_degraded_without_throwing_and_a_later_one_recovers()
    {
        var health = new EmbeddingHealth();

        await EmbeddingKeepWarm.PingAsync(_ => throw new HttpRequestException("down"), health, TimeProvider.System);
        Assert.False(health.Healthy);

        await EmbeddingKeepWarm.PingAsync(_ => Task.CompletedTask, health, TimeProvider.System);
        Assert.True(health.Healthy);
    }

    [Fact]
    public async Task A_cancelled_ping_is_not_a_failure()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            EmbeddingKeepWarm.PingAsync(ct => Task.FromCanceled(ct), new EmbeddingHealth(), TimeProvider.System, cts.Token));
    }

    [Fact]
    public void Health_is_unknown_until_the_first_ping() => Assert.Null(new EmbeddingHealth().Healthy);

    [Theory]
    [InlineData(0, true)]
    [InlineData(4, true)]
    [InlineData(60, true)]
    [InlineData(-1, false)]
    [InlineData(61, false)]
    public void The_keep_warm_interval_is_validated(int minutes, bool valid)
    {
        var options = new MemoryOptions { KeepWarmMinutes = minutes };

        Assert.Equal(valid, options.Validate() is null);
    }

    [Fact]
    public void The_default_keeps_the_model_warm_before_ollama_unloads_it_after_five_minutes() =>
        Assert.InRange(new MemoryOptions().KeepWarmMinutes, 1, 4);
}
