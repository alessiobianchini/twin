namespace Twin.Telegram;

/// <summary>Which files sent to the bot become documents: plain text and Markdown (1 MB), Word and PDF (10 MB), the sizes the Brain accepts.</summary>
public static class TelegramDocument
{
    public const long MaxBytes = 1_000_000;
    public const long MaxBinaryBytes = 10_000_000;

    public static bool IsBinary(string fileName) => Path.GetExtension(fileName).ToLowerInvariant() is ".docx" or ".pdf";

    public static bool IsAcceptable(string? fileName, long? size) =>
        fileName is not null
        && size is > 0
        && (Path.GetExtension(fileName).ToLowerInvariant() is ".md" or ".txt" ? size <= MaxBytes : IsBinary(fileName) && size <= MaxBinaryBytes);
}

/// <summary>A document the Brain keeps, as its list returns it.</summary>
public sealed record DocumentDto(Guid Id, string Name, int ChunkCount);

public static class DocumentMessage
{
    public static string Format(DocumentDto document) => $"📄 {document.Name} · {document.ChunkCount} {(document.ChunkCount == 1 ? "piece" : "pieces")}";
}
