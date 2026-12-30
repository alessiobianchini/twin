using Twin.Brain.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Pgvector;
using Pgvector.EntityFrameworkCore;

namespace Twin.Brain.Memory;

/// <summary>
/// Semantic memory on Postgres + pgvector. When the embedding service is missing or down, facts are still saved
/// (without a vector) and recall is skipped; <see cref="MemoryMaintenanceService"/> fills the vectors in later.
/// </summary>
public sealed class MemoryStore(
    TwinDbContext db,
    IOptions<MemoryOptions> options,
    TimeProvider time,
    ILogger<MemoryStore> logger,
    IEmbeddingGenerator<string, Embedding<float>>? embeddings = null)
{
    private const int DuplicateScanLimit = 3000;

    private readonly MemoryOptions _options = options.Value;

    /// <summary>Facts that automatic recall may put in front of the model.</summary>
    public static readonly System.Linq.Expressions.Expression<Func<MemoryFact, bool>> AutomaticRecallFilter =
        f => f.Source == FactSource.User || f.Source == FactSource.Confirmed;

    public async Task<MemoryFact> RememberAsync(string text, Guid? conversationId, FactSource source, CancellationToken cancellationToken, Guid? importJobId = null, DateTimeOffset? validUntil = null)
    {
        var fact = new MemoryFact
        {
            Id = Guid.CreateVersion7(),
            Text = MemoryText.Normalize(text),
            ConversationId = conversationId,
            Source = source,
            ImportJobId = importJobId,
            ValidUntil = validUntil,
            CreatedAt = time.GetUtcNow(),
        };
        if (await TryEmbedAsync(_options.PassagePrefix + fact.Text, cancellationToken) is { } embedded)
        {
            (fact.Embedding, fact.EmbeddingModel, fact.EmbeddingDimensions) = (embedded.Vector, embedded.Model, embedded.Dimensions);
        }

        db.MemoryFacts.Add(fact);
        await db.SaveChangesAsync(cancellationToken);
        return fact;
    }

    /// <param name="onlyTrusted">True for automatic recall: unverified facts are left out. False when the user searches on purpose.</param>
    public async Task<IReadOnlyList<RecalledFact>> SearchAsync(string query, int count, double minSimilarity, bool onlyTrusted, CancellationToken cancellationToken)
    {
        // Nothing with a vector to compare against: skip the round trip to the embedding service.
        if (!await db.MemoryFacts.AnyAsync(f => f.DeletedAt == null && f.Embedding != null, cancellationToken))
        {
            return [];
        }

        if (await TryEmbedAsync(_options.QueryPrefix + query, cancellationToken) is not { } query_)
        {
            return [];
        }

        var (vector, model, dimensions) = (query_.Vector, query_.Model, (int?)query_.Dimensions);
        var now = time.GetUtcNow();

        var rows = await db.MemoryFacts
            .AsNoTracking()
            .Where(onlyTrusted ? AutomaticRecallFilter : f => true)
            .Where(f => f.DeletedAt == null && f.Embedding != null && f.EmbeddingModel == model && f.EmbeddingDimensions == dimensions)
            .Where(f => f.ValidUntil == null || f.ValidUntil > now)
            .OrderBy(f => f.Embedding!.CosineDistance(vector))
            .Take(count)
            .Select(f => new { f.Id, f.Text, f.CreatedAt, f.Source, Distance = f.Embedding!.CosineDistance(vector) })
            .ToListAsync(cancellationToken);

        return RecallFilter.Apply(
            rows.Select(r => new RecalledFact(r.Id, r.Text, r.CreatedAt, 1 - r.Distance, r.Source)),
            count,
            minSimilarity);
    }

    /// <summary>The facts for the memory screen, newest first. <paramref name="query"/> matches part of the text, ignoring case.</summary>
    public async Task<FactPage> ListAsync(string? query, bool includeForgotten, int skip, int take, CancellationToken cancellationToken)
    {
        var facts = db.MemoryFacts.AsNoTracking().Where(f => includeForgotten || f.DeletedAt == null);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var escaped = query.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            facts = facts.Where(f => EF.Functions.ILike(f.Text, "%" + escaped + "%", "\\"));
        }

        var total = await facts.CountAsync(cancellationToken);
        var items = await facts
            .OrderByDescending(f => f.CreatedAt)
            .Skip(Math.Max(0, skip))
            .Take(Math.Clamp(take, 1, 200))
            .Select(f => new FactListItem(f.Id, f.Text, f.Source, f.CreatedAt, f.Embedding != null, f.DeletedAt != null, f.ValidUntil))
            .ToListAsync(cancellationToken);
        return new FactPage(items, total);
    }

    /// <summary>
    /// Replaces the text of a live fact. The user wrote it, so it counts as confirmed. The vector is recomputed; when the embedding
    /// service is down the old one (of the old text) is dropped so that maintenance computes the right one later.
    /// </summary>
    /// <returns>Null when the fact does not exist or is forgotten. ArgumentException when the text is not acceptable.</returns>
    public async Task<MemoryFact?> UpdateTextAsync(Guid id, string newText, CancellationToken cancellationToken)
    {
        if (CandidateRules.Check(newText) is { } reason)
        {
            throw new ArgumentException(reason, nameof(newText));
        }

        var fact = await db.MemoryFacts.SingleOrDefaultAsync(f => f.Id == id && f.DeletedAt == null, cancellationToken);
        if (fact is null)
        {
            return null;
        }

        fact.Text = MemoryText.Normalize(newText);
        fact.Source = FactSource.Confirmed;
        if (await TryEmbedAsync(_options.PassagePrefix + fact.Text, cancellationToken) is { } embedded)
        {
            (fact.Embedding, fact.EmbeddingModel, fact.EmbeddingDimensions) = (embedded.Vector, embedded.Model, embedded.Dimensions);
        }
        else
        {
            (fact.Embedding, fact.EmbeddingModel, fact.EmbeddingDimensions) = (null, null, null);
        }

        await db.SaveChangesAsync(cancellationToken);
        return fact;
    }

    /// <summary>True when a live fact has exactly this text (after the same normalisation as when saving).</summary>
    public Task<bool> ExistsAsync(string text, CancellationToken cancellationToken)
    {
        var normalized = MemoryText.Normalize(text);
        return db.MemoryFacts.AnyAsync(f => f.DeletedAt == null && f.Text == normalized, cancellationToken);
    }

    /// <summary>Groups of active facts that say the same thing. Only proposes: nothing is changed.</summary>
    public async Task<IReadOnlyList<DuplicateGroup>> FindDuplicatesAsync(CancellationToken cancellationToken)
    {
        var facts = await db.MemoryFacts.AsNoTracking()
            .Where(f => f.DeletedAt == null)
            .OrderBy(f => f.CreatedAt)
            .Take(DuplicateScanLimit)
            .Select(f => new { f.Id, f.Text, f.Embedding, f.EmbeddingModel, f.CreatedAt, f.Source })
            .ToListAsync(cancellationToken);
        return DuplicateFacts.Find([.. facts.Select(f => new DuplicateCandidate(f.Id, f.Text, f.Embedding?.ToArray(), f.EmbeddingModel, f.CreatedAt, f.Source))]);
    }

    /// <summary>Forgets the duplicates and keeps one (the forget can be undone for 30 days).</summary>
    /// <returns>How many were forgotten, or null when the fact to keep does not exist.</returns>
    public async Task<int?> MergeAsync(Guid keepId, IReadOnlyCollection<Guid> forgetIds, CancellationToken cancellationToken)
    {
        if (!await db.MemoryFacts.AnyAsync(f => f.Id == keepId && f.DeletedAt == null, cancellationToken))
        {
            return null;
        }

        var now = time.GetUtcNow();
        var ids = forgetIds.Where(id => id != keepId).Distinct().ToList();
        return await db.MemoryFacts.Where(f => ids.Contains(f.Id) && f.DeletedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(f => f.DeletedAt, now), cancellationToken);
    }

    /// <summary>Marks <paramref name="oldId"/> as replaced by <paramref name="newId"/>. False when either is missing or forgotten, or they are the same.</summary>
    public async Task<bool> SupersedeAsync(Guid oldId, Guid newId, CancellationToken cancellationToken)
    {
        if (oldId == newId)
        {
            return false;
        }

        var facts = await db.MemoryFacts.Where(f => (f.Id == oldId || f.Id == newId) && f.DeletedAt == null).ToListAsync(cancellationToken);
        if (facts.Count != 2)
        {
            return false;
        }

        var old = facts.Single(f => f.Id == oldId);
        old.DeletedAt = time.GetUtcNow();
        old.SupersededById = newId;
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>The earlier versions this fact replaced, the latest first (a replaced fact is kept as history for a while, then purged).</summary>
    public async Task<IReadOnlyList<FactVersion>> HistoryAsync(Guid id, CancellationToken cancellationToken)
    {
        List<FactVersion> versions = [];
        var current = id;
        for (var depth = 0; depth < 20; depth++)
        {
            var previous = await db.MemoryFacts.AsNoTracking().Where(f => f.SupersededById == current)
                .OrderByDescending(f => f.DeletedAt).Select(f => new FactVersion(f.Id, f.Text, f.CreatedAt, f.DeletedAt)).FirstOrDefaultAsync(cancellationToken);
            if (previous is null || versions.Any(v => v.Id == previous.Id))
            {
                break;
            }

            versions.Add(previous);
            current = previous.Id;
        }

        return versions;
    }

    /// <returns>False when the fact does not exist or is already forgotten.</returns>
    public Task<bool> ForgetAsync(Guid id, CancellationToken cancellationToken) =>
        SetDeletedAsync(id, deleted: true, cancellationToken);

    /// <returns>False when the fact does not exist, is not forgotten, or was already purged.</returns>
    public Task<bool> RestoreAsync(Guid id, CancellationToken cancellationToken) =>
        SetDeletedAsync(id, deleted: false, cancellationToken);

    /// <summary>Purges facts forgotten more than 30 days ago and computes missing or outdated vectors.</summary>
    public async Task MaintainAsync(CancellationToken cancellationToken)
    {
        var purgeBefore = time.GetUtcNow() - MemoryOptions.ForgetRetention;
        var purgeSupersededBefore = time.GetUtcNow() - MemoryOptions.SupersededRetention;
        var expired = await db.MemoryFacts
            .Where(f => f.DeletedAt != null && f.DeletedAt < (f.SupersededById == null ? purgeBefore : purgeSupersededBefore))
            .Select(f => f.Id)
            .ToListAsync(cancellationToken);

        // Recall blocks quote facts inside stored messages: forgetting is not done until those lines are gone too.
        foreach (var id in expired)
        {
            var pattern = $"%[{id}]%";
            var quoting = await db.Messages
                .FromSql($"""SELECT * FROM "Messages" WHERE "ContentJson"::text LIKE {pattern}""")
                .ToListAsync(cancellationToken);
            foreach (var message in quoting)
            {
                message.ContentJson = RecallScrubber.Scrub(message.ContentJson, id);
            }
        }

        await db.SaveChangesAsync(cancellationToken);

        var purged = await db.MemoryFacts.Where(f => f.DeletedAt != null && f.DeletedAt < (f.SupersededById == null ? purgeBefore : purgeSupersededBefore)).ExecuteDeleteAsync(cancellationToken);
        if (purged > 0)
        {
            logger.LogInformation("Purged {Count} forgotten facts", purged);
        }

        // Ask the service which model it runs now: the configured name may differ from the one it reports.
        if (await TryEmbedAsync(_options.PassagePrefix + "twin", cancellationToken) is not { } probe)
        {
            return;
        }

        var (currentModel, currentDimensions) = (probe.Model, (int?)probe.Dimensions);

        // Facts saved while the embedding service was down, or embedded by a model that is no longer the current one.
        var stale = await db.MemoryFacts
            .Where(f => f.DeletedAt == null && (f.Embedding == null || f.EmbeddingModel != currentModel || f.EmbeddingDimensions != currentDimensions))
            .OrderBy(f => f.CreatedAt)
            .Take(64)
            .ToListAsync(cancellationToken);
        var refreshed = await MemoryReembed.RefreshAsync(stale, text => TryEmbedAsync(text, cancellationToken), _options.PassagePrefix);
        await db.SaveChangesAsync(cancellationToken);
        if (stale.Count > 0)
        {
            logger.LogInformation("Re-embedded {Done} of {Total} facts{Early}", refreshed, stale.Count, refreshed < stale.Count ? " (stopped early)" : "");
        }
    }

    private async Task<bool> SetDeletedAsync(Guid id, bool deleted, CancellationToken cancellationToken)
    {
        var fact = await db.MemoryFacts.SingleOrDefaultAsync(f => f.Id == id, cancellationToken);
        if (fact is null || (fact.DeletedAt is not null) == deleted)
        {
            return false;
        }

        fact.DeletedAt = deleted ? time.GetUtcNow() : null;
        if (!deleted)
        {
            fact.SupersededById = null; // restored: it is the user's call again
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>The model id comes from the response, so vectors are labelled with the model that really produced them.</summary>
    private async Task<EmbeddedText?> TryEmbedAsync(string text, CancellationToken cancellationToken)
    {
        if (embeddings is null)
        {
            return null;
        }

        try
        {
            var result = await embeddings.GenerateAsync([text], cancellationToken: cancellationToken);
            var embedded = EmbeddedText.From(result[0]);
            if (embedded is null)
            {
                // A guessed label would mix vectors of different models: better no vector than a wrong one.
                logger.LogError("The embedding service did not say which model answered: the vector is not used");
            }

            return embedded;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Embedding service unavailable: memory works without vectors for now");
            return null;
        }
    }
}

/// <summary>Runs <see cref="MemoryStore.MaintainAsync"/> at startup and then every ten minutes, so facts saved while the embedding service was down get their vector soon after it is back.</summary>
public sealed class MemoryMaintenanceService(IServiceScopeFactory scopes, ILogger<MemoryMaintenanceService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<MemoryStore>().MaintainAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Memory maintenance failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed record FactListItem(Guid Id, string Text, FactSource Source, DateTimeOffset CreatedAt, bool HasVector, bool Forgotten, DateTimeOffset? ValidUntil = null);

public sealed record FactVersion(Guid Id, string Text, DateTimeOffset CreatedAt, DateTimeOffset? ReplacedAt);

public sealed record FactPage(IReadOnlyList<FactListItem> Items, int Total);
