using Pgvector;

namespace Twin.Brain.Documents;

/// <summary>A document the user gave Twin to consult (Markdown or plain text). Its chunks are searched by meaning.</summary>
public sealed class KnowledgeDocument
{
    public Guid Id { get; set; }
    public required string Name { get; set; }
    public int Chars { get; set; }
    public int ChunkCount { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class DocumentChunk
{
    public Guid Id { get; set; }
    public Guid DocumentId { get; set; }
    public int Ordinal { get; set; }

    /// <summary>The Markdown heading path the chunk sits under ("Contract › Termination"), empty without headings.</summary>
    public string Section { get; set; } = "";

    public required string Text { get; set; }
    public Vector? Embedding { get; set; }
    public string? EmbeddingModel { get; set; }
    public int? EmbeddingDimensions { get; set; }
}

public sealed record DocumentHit(Guid DocumentId, string Name, string Section, string Text, double Similarity);

public sealed record TextChunk(string Section, string Text);
