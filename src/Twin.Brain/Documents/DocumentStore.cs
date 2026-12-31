using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Options;
using Pgvector.EntityFrameworkCore;
using Twin.Brain.Data;
using Twin.Brain.Memory;

namespace Twin.Brain.Documents;

public sealed class DocumentLimitException(string message) : Exception(message);

/// <summary>
/// Documents the user gave Twin, searched by meaning with the same embedding service as the facts. Text only, processed
/// on this machine; a document is stored whole or not at all, and deleting it deletes its chunks.
/// </summary>
public sealed class DocumentStore(
    TwinDbContext db,
    IOptions<MemoryOptions> options,
    TimeProvider time,
    ILogger<DocumentStore> logger,
    IEmbeddingGenerator<string, Embedding<float>>? embeddings = null)
{
    public const int MaxChars = 1_000_000;
    public const int MaxChunks = 800;
    public const int MaxDocuments = 200;
    public const int MaxNameLength = 200;

    public async Task<KnowledgeDocument> IngestAsync(string name, string text, CancellationToken cancellationToken)
    {
        name = name.Trim();
        if (name.Length is 0 or > MaxNameLength)
        {
            throw new DocumentLimitException($"The name must be 1 to {MaxNameLength} characters.");
        }

        if (text.Length > MaxChars)
        {
            throw new DocumentLimitException($"The document is longer than {MaxChars:N0} characters.");
        }

        var pieces = DocumentChunker.Split(text);
        if (pieces.Count == 0)
        {
            throw new DocumentLimitException("The document has no text.");
        }

        if (pieces.Count > MaxChunks)
        {
            throw new DocumentLimitException($"The document is too long: {pieces.Count} pieces, the limit is {MaxChunks}.");
        }

        if (await db.Documents.CountAsync(cancellationToken) >= MaxDocuments)
        {
            throw new DocumentLimitException($"Twin keeps at most {MaxDocuments} documents: delete one first.");
        }

        if (embeddings is null)
        {
            throw new DocumentLimitException("Documents need the embedding service, which is not configured.");
        }

        var o = options.Value;
        var vectors = new List<EmbeddedText>();
        try
        {
            for (var i = 0; i < pieces.Count; i += 16)
            {
                var batch = pieces.Skip(i).Take(16).Select(p => o.PassagePrefix + p.Text).ToList();
                var result = await embeddings.GenerateAsync(batch, cancellationToken: cancellationToken);
                vectors.AddRange(result.Select(e => EmbeddedText.From(e) ?? throw new InvalidOperationException("The embedding service did not say which model answered.")));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not embed a document of {Chars} characters", text.Length);
            throw new DocumentLimitException("The embedding service is not available: try again later.");
        }

        var document = new KnowledgeDocument { Id = Guid.CreateVersion7(), Name = name, Chars = text.Length, ChunkCount = pieces.Count, CreatedAt = time.GetUtcNow() };
        db.Documents.Add(document);
        for (var i = 0; i < pieces.Count; i++)
        {
            db.DocumentChunks.Add(new DocumentChunk
            {
                Id = Guid.CreateVersion7(),
                DocumentId = document.Id,
                Ordinal = i,
                Section = pieces[i].Section,
                Text = pieces[i].Text,
                Embedding = vectors[i].Vector,
                EmbeddingModel = vectors[i].Model,
                EmbeddingDimensions = vectors[i].Dimensions,
            });
        }

        await db.SaveChangesAsync(cancellationToken);
        return document;
    }

    public async Task<IReadOnlyList<KnowledgeDocument>> ListAsync(CancellationToken cancellationToken) =>
        await db.Documents.AsNoTracking().OrderByDescending(d => d.CreatedAt).ToListAsync(cancellationToken);

    /// <summary>Deletes the document and, with it, every chunk: nothing of it is recalled afterwards.</summary>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        await db.DocumentChunks.Where(c => c.DocumentId == id).ExecuteDeleteAsync(cancellationToken);
        return await db.Documents.Where(d => d.Id == id).ExecuteDeleteAsync(cancellationToken) > 0;
    }

    public async Task<IReadOnlyList<DocumentHit>> SearchAsync(string query, int count, double minSimilarity, CancellationToken cancellationToken)
    {
        if (embeddings is null || !await db.DocumentChunks.AnyAsync(cancellationToken))
        {
            return [];
        }

        EmbeddedText? embedded;
        try
        {
            embedded = EmbeddedText.From((await embeddings.GenerateAsync([options.Value.QueryPrefix + query], cancellationToken: cancellationToken))[0]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Embedding service unavailable: documents cannot be searched now");
            return [];
        }

        if (embedded is null)
        {
            return [];
        }

        var (vector, model, dimensions) = (embedded.Vector, embedded.Model, (int?)embedded.Dimensions);
        var rows = await db.DocumentChunks.AsNoTracking()
            .Where(c => c.Embedding != null && c.EmbeddingModel == model && c.EmbeddingDimensions == dimensions)
            .OrderBy(c => c.Embedding!.CosineDistance(vector))
            .Take(count)
            .Select(c => new { c.DocumentId, c.Section, c.Text, Name = db.Documents.Where(d => d.Id == c.DocumentId).Select(d => d.Name).First(), Distance = c.Embedding!.CosineDistance(vector) })
            .ToListAsync(cancellationToken);

        return [.. rows.Select(r => new DocumentHit(r.DocumentId, r.Name, r.Section, r.Text, 1 - r.Distance)).Where(h => h.Similarity >= minSimilarity)];
    }
}
