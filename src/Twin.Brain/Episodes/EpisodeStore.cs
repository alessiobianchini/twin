using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Pgvector.EntityFrameworkCore;
using Twin.Brain.Data;
using Twin.Brain.Memory;

namespace Twin.Brain.Episodes;

public sealed class EpisodeStore(
    TwinDbContext db,
    IOptions<MemoryOptions> options,
    TimeProvider time,
    ILogger<EpisodeStore> logger,
    IEmbeddingGenerator<string, Embedding<float>>? embeddings = null)
{
    /// <summary>Conversations that are over (nothing for <paramref name="idle"/>), long enough to be worth a summary and not summarised yet. Oldest first.</summary>
    public async Task<IReadOnlyList<Guid>> DueConversationsAsync(TimeSpan idle, int take, CancellationToken cancellationToken)
    {
        var cutoff = time.GetUtcNow() - idle;
        return await db.Conversations.AsNoTracking()
            .Where(c => !db.Episodes.Any(e => e.ConversationId == c.Id)
                && db.Messages.Count(m => m.ConversationId == c.Id) >= EpisodeSummary.MinMessages
                && db.Messages.Where(m => m.ConversationId == c.Id).Max(m => m.CreatedAt) < cutoff)
            .OrderBy(c => c.CreatedAt)
            .Select(c => c.Id)
            .Take(take)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<(string Role, string ContentJson)>> MessagesAsync(Guid conversationId, CancellationToken cancellationToken) =>
        (await db.Messages.AsNoTracking().Where(m => m.ConversationId == conversationId).OrderBy(m => m.Sequence)
            .Select(m => new { m.Role, m.ContentJson }).ToListAsync(cancellationToken))
        .Select(m => (m.Role, m.ContentJson)).ToList();

    /// <summary>Saves the episode of a conversation. A null summary records that nothing usable came out, so the conversation is not tried again.</summary>
    public async Task<bool> SaveAsync(Guid conversationId, string? summary, CancellationToken cancellationToken)
    {
        var startedAt = await db.Conversations.Where(c => c.Id == conversationId).Select(c => (DateTimeOffset?)c.CreatedAt).FirstOrDefaultAsync(cancellationToken);
        if (startedAt is null || await db.Episodes.AnyAsync(e => e.ConversationId == conversationId, cancellationToken))
        {
            return false;
        }

        var episode = new Episode { Id = Guid.CreateVersion7(), ConversationId = conversationId, ConversationStartedAt = startedAt.Value, CreatedAt = time.GetUtcNow() };
        if (summary is not null)
        {
            if (await TryEmbedAsync(options.Value.PassagePrefix + summary, cancellationToken) is not { } embedded)
            {
                return false; // the embedding service is down: try again later
            }

            episode.Summary = summary;
            (episode.Embedding, episode.EmbeddingModel, episode.EmbeddingDimensions) = (embedded.Vector, embedded.Model, embedded.Dimensions);
        }

        db.Episodes.Add(episode);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<IReadOnlyList<RecalledEpisode>> SearchAsync(string query, int count, double minSimilarity, CancellationToken cancellationToken)
    {
        if (!await db.Episodes.AnyAsync(e => e.Embedding != null, cancellationToken) ||
            await TryEmbedAsync(options.Value.QueryPrefix + query, cancellationToken) is not { } q)
        {
            return [];
        }

        var (vector, model, dimensions) = (q.Vector, q.Model, (int?)q.Dimensions);
        var rows = await db.Episodes.AsNoTracking()
            .Where(e => e.Summary != "" && e.Embedding != null && e.EmbeddingModel == model && e.EmbeddingDimensions == dimensions)
            .OrderBy(e => e.Embedding!.CosineDistance(vector))
            .Take(count)
            .Select(e => new { e.Id, e.Summary, e.ConversationStartedAt, Distance = e.Embedding!.CosineDistance(vector) })
            .ToListAsync(cancellationToken);
        return [.. rows.Select(r => new RecalledEpisode(r.Id, r.Summary, r.ConversationStartedAt, 1 - r.Distance)).Where(r => r.Similarity >= minSimilarity)];
    }

    /// <summary>The past conversations worth putting in front of the model with this message: at most two, and only close matches (the facts' threshold, not the looser one of the search tool).</summary>
    public Task<IReadOnlyList<RecalledEpisode>> RecallForTurnAsync(string message, CancellationToken cancellationToken) =>
        SearchAsync(message, Math.Min(2, options.Value.RecallCount), options.Value.MinSimilarity, cancellationToken);

    public async Task<IReadOnlyList<RecalledEpisode>> ListAsync(int take, CancellationToken cancellationToken) =>
        await db.Episodes.AsNoTracking().Where(e => e.Summary != "").OrderByDescending(e => e.ConversationStartedAt).Take(take)
            .Select(e => new RecalledEpisode(e.Id, e.Summary, e.ConversationStartedAt, 1)).ToListAsync(cancellationToken);

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken) =>
        await db.Episodes.Where(e => e.Id == id).ExecuteDeleteAsync(cancellationToken) > 0;

    private async Task<EmbeddedText?> TryEmbedAsync(string text, CancellationToken cancellationToken)
    {
        if (embeddings is null)
        {
            return null;
        }

        try
        {
            return EmbeddedText.From((await embeddings.GenerateAsync([text], cancellationToken: cancellationToken))[0]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Embedding service unavailable: episodes wait");
            return null;
        }
    }
}
