using System.Text.Json;
using Microsoft.Extensions.Options;
using Twin.Brain.Agent;
using Twin.Brain.LocalModel;
using Twin.Brain.Memory;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Episodes;

/// <summary>Summarises finished conversations with the local model (never the cloud), a few per run: one call per conversation.</summary>
public sealed class EpisodeService(IServiceScopeFactory scopes, LocalChatFallback local, ILogger<EpisodeService> logger) : BackgroundService
{
    public static readonly TimeSpan Idle = TimeSpan.FromHours(6);
    public const int PerRun = 3;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(15));
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Episode summaries failed this time: they are tried again later");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var store = scope.ServiceProvider.GetRequiredService<EpisodeStore>();
        var saved = 0;
        foreach (var id in await store.DueConversationsAsync(Idle, PerRun, cancellationToken))
        {
            var transcript = EpisodeSummary.Transcript(await store.MessagesAsync(id, cancellationToken));
            var summary = transcript.Length == 0 ? null : EpisodeSummary.Clean(await local.GenerateAsync(EpisodeSummary.SystemPrompt, transcript, maxTokens: 300, cancellationToken));
            if (await store.SaveAsync(id, summary, cancellationToken))
            {
                saved++;
            }
        }

        if (saved > 0)
        {
            logger.LogInformation("Episodes: {Saved} conversations summarised", saved);
        }

        return saved;
    }
}

/// <summary>Searches the summaries of past conversations. They come from conversations that may have held external content, so they count as untrusted.</summary>
public sealed class RecallEpisodesTool(EpisodeStore store, IOptions<MemoryOptions> options, IOptions<TwinOptions> twin) : ITwinTool
{
    public string Name => "recall_episodes";

    public string Description => "Searches short summaries of past conversations with the user (what was discussed and decided, with the date). Use it for \"what did we decide about…\".";

    public ToolRisk Risk => ToolRisk.Read;
    public bool ReturnsUntrustedContent => true;

    public IReadOnlyDictionary<string, JsonElement> InputProperties { get; } = new Dictionary<string, JsonElement>
    {
        ["query"] = JsonSerializer.SerializeToElement(new { type = "string", description = "What to look for." }),
    };

    public IReadOnlyList<string> RequiredInputs { get; } = ["query"];

    public async Task<string> ExecuteAsync(IReadOnlyDictionary<string, JsonElement> input, CancellationToken cancellationToken)
    {
        var found = await store.SearchAsync(input["query"].GetString() ?? "", options.Value.RecallCount, options.Value.SearchThreshold, cancellationToken);
        return EpisodeSummary.Format(found, TimeZoneInfo.FindSystemTimeZoneById(twin.Value.TimeZone)) ?? "No past conversation matches (or none has been summarised yet).";
    }
}

public static class EpisodeEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var episodes = api.MapGroup("/episodes");
        episodes.MapGet("/", async (EpisodeStore store, CancellationToken ct) => Results.Ok(await store.ListAsync(100, ct)));
        episodes.MapDelete("/{id:guid}", async (Guid id, EpisodeStore store, CancellationToken ct) =>
            await store.DeleteAsync(id, ct) ? Results.NoContent() : Results.NotFound());
    }
}
