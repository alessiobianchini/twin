using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;

namespace Twin.Brain.Memory;

/// <summary>Whether the embedding service answered the last keep-warm call. Unknown until the first one.</summary>
public sealed class EmbeddingHealth
{
    private volatile int _state; // 0 unknown, 1 healthy, 2 degraded
    private long _checkedAt;

    public bool? Healthy => _state switch { 1 => true, 2 => false, _ => null };

    public DateTimeOffset? CheckedAt => _checkedAt == 0 ? null : DateTimeOffset.FromUnixTimeMilliseconds(_checkedAt);

    public void Record(bool healthy, DateTimeOffset at)
    {
        _checkedAt = at.ToUnixTimeMilliseconds();
        _state = healthy ? 1 : 2;
    }
}

public static class EmbeddingKeepWarm
{
    /// <summary>One keep-warm call. A failure only marks embeddings degraded; a cancel is passed on.</summary>
    public static async Task PingAsync(Func<CancellationToken, Task> embed, EmbeddingHealth health, TimeProvider time, CancellationToken cancellationToken = default)
    {
        try
        {
            await embed(cancellationToken);
            health.Record(true, time.GetUtcNow());
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            health.Record(false, time.GetUtcNow());
        }
    }
}

/// <summary>
/// Calls the embedding model now and every <c>Memory:KeepWarmMinutes</c> so that a server that unloads idle models (Ollama: 5 minutes)
/// never has to load it while the user waits. It uses its own client without the short timeout and breaker of the message path,
/// because loading a cold model takes several seconds and must not count as a failure there.
/// </summary>
public sealed class EmbeddingKeepWarmService(
    IEmbeddingGenerator<string, Embedding<float>> generator,
    EmbeddingHealth health,
    IOptions<MemoryOptions> options,
    TimeProvider time,
    ILogger<EmbeddingKeepWarmService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var minutes = options.Value.KeepWarmMinutes;
        if (minutes <= 0)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(minutes));
        do
        {
            var before = health.Healthy;
            await EmbeddingKeepWarm.PingAsync(
                async ct => await generator.GenerateAsync([options.Value.PassagePrefix + "twin"], cancellationToken: ct),
                health, time, stoppingToken);
            if (health.Healthy != before)
            {
                logger.LogInformation("Embeddings are now {State}", health.Healthy == true ? "healthy" : "degraded");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
