using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Twin.Brain.Memory;

public static class TextChunker
{
    public const int MaxChunkChars = 1200;
    public const int MaxChunks = 200;

    /// <summary>Splits text at paragraph breaks into pieces of at most <paramref name="maxChars"/> (a long paragraph is cut at sentence ends or spaces). Blank pieces are dropped.</summary>
    public static IReadOnlyList<string> Split(string text, int maxChars = MaxChunkChars)
    {
        var pieces = new List<string>();
        foreach (var paragraph in System.Text.RegularExpressions.Regex.Split(text.Replace("\r\n", "\n"), @"\n\s*\n"))
        {
            var trimmed = paragraph.Trim();
            if (trimmed.Length > 0)
            {
                pieces.AddRange(trimmed.Length <= maxChars ? [trimmed] : SplitLong(trimmed, maxChars));
            }
        }

        var chunks = new List<string>();
        var current = "";
        foreach (var piece in pieces)
        {
            if (current.Length > 0 && current.Length + 2 + piece.Length <= maxChars)
            {
                current += "\n\n" + piece;
                continue;
            }

            if (current.Length > 0)
            {
                chunks.Add(current);
            }

            current = piece;
        }

        if (current.Length > 0)
        {
            chunks.Add(current);
        }

        return chunks.Take(MaxChunks).ToList();
    }

    private static List<string> SplitLong(string paragraph, int maxChars)
    {
        var result = new List<string>();
        var current = "";
        foreach (var sentence in System.Text.RegularExpressions.Regex.Split(paragraph, @"(?<=[.!?])\s+"))
        {
            var rest = sentence;
            while (rest.Length > maxChars)
            {
                if (current.Length > 0)
                {
                    result.Add(current);
                    current = "";
                }

                result.Add(rest[..maxChars]);
                rest = rest[maxChars..];
            }

            if (current.Length > 0 && current.Length + 1 + rest.Length <= maxChars)
            {
                current += " " + rest;
            }
            else
            {
                if (current.Length > 0)
                {
                    result.Add(current);
                }

                current = rest;
            }
        }

        if (current.Length > 0)
        {
            result.Add(current);
        }

        return result;
    }
}

public enum ImportState { Queued, Running, Done, Failed, Interrupted }

public sealed record ImportProgress(ImportState State, int ChunksDone, int ChunksTotal, int Added, int Duplicates, int Refused, string? Error, int Skipped = 0);

/// <summary>Where running imports report to. In memory only: the raw text is never stored (ADR-0003, decision 14).</summary>
public sealed class ImportProgressTracker
{
    private readonly ConcurrentDictionary<Guid, ImportProgress> _progress = new();

    public ImportProgress? Get(Guid jobId) => _progress.TryGetValue(jobId, out var p) ? p : null;

    public void Set(Guid jobId, ImportProgress progress) => _progress[jobId] = progress;

    /// <summary>What to report for a job the tracker does not know: the Brain restarted while it ran. The raw text is gone, so it cannot resume; what was already proposed stays in the review queue.</summary>
    public static ImportProgress AfterRestart(int proposed) =>
        new(ImportState.Interrupted, 0, 0, proposed, 0, 0, "The Brain restarted during this import. What was already found is in the review queue; import the text again to continue.");
}

public sealed record ImportWork(Guid JobId, string SourceKind, string SourceRef, string Text);

public sealed class ImportChannel
{
    private readonly Channel<ImportWork> _channel = Channel.CreateBounded<ImportWork>(
        new BoundedChannelOptions(8) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    /// <returns>False when too many imports are already waiting.</returns>
    public bool TryEnqueue(ImportWork work) => _channel.Writer.TryWrite(work);

    public ValueTask<ImportWork> DequeueAsync(CancellationToken cancellationToken) => _channel.Reader.ReadAsync(cancellationToken);
}

public static class ImportRunner
{
    /// <summary>Runs the extractor on every piece of the text and queues what it finds for review. The text is not kept.</summary>
    public static async Task<ImportProgress> RunAsync(
        CandidateQueue queue,
        Func<string, CancellationToken, Task<IReadOnlyList<string>>> extract,
        ImportWork work,
        Action<ImportProgress> report,
        CancellationToken cancellationToken,
        ILogger? logger = null)
    {
        var chunks = TextChunker.Split(work.Text);
        int added = 0, duplicates = 0, refused = 0, skipped = 0;
        string? lastError = null;
        ImportProgress Now(ImportState state, int done, string? error = null) => new(state, done, chunks.Count, added, duplicates, refused, error, skipped);
        report(Now(ImportState.Running, 0));
        for (var i = 0; i < chunks.Count; i++)
        {
            try
            {
                foreach (var text in await extract(chunks[i], cancellationToken))
                {
                    switch ((await queue.AddAsync(work.JobId, text, work.SourceKind, work.SourceRef, chunks[i], 0.5, cancellationToken)).Outcome)
                    {
                        case AddOutcome.Added: added++; break;
                        case AddOutcome.Duplicate: duplicates++; break;
                        default: refused++; break;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One piece the local model cannot read must not stop the import: it is skipped, counted and logged.
                skipped++;
                lastError = ex.Message;
                logger?.LogWarning(ex, "Import {JobId}: piece {Piece} of {Total} skipped", work.JobId, i + 1, chunks.Count);
            }

            report(Now(ImportState.Running, i + 1));
        }

        // Nothing could be read at all: that is a failure to show, not an empty "finished".
        return chunks.Count > 0 && skipped == chunks.Count
            ? Now(ImportState.Failed, chunks.Count, $"The local model could not read any part of the text ({lastError}). Check that it is running (Status view) and try again.")
            : Now(ImportState.Done, chunks.Count);
    }
}

/// <summary>Drains the import channel one job at a time, on the local model only.</summary>
public sealed class ImportService(
    ImportChannel channel,
    ImportProgressTracker tracker,
    FactExtractor extractor,
    IServiceScopeFactory scopes,
    ILogger<ImportService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            ImportWork work;
            try
            {
                work = await channel.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var final = await ImportRunner.RunAsync(
                    scope.ServiceProvider.GetRequiredService<CandidateQueue>(), extractor.ExtractForImportAsync, work,
                    p => tracker.Set(work.JobId, p), stoppingToken, logger);
                tracker.Set(work.JobId, final);
                logger.LogInformation("Import {JobId}: {Added} candidates queued, {Duplicates} duplicates, {Refused} refused, {Skipped} pieces skipped", work.JobId, final.Added, final.Duplicates, final.Refused, final.Skipped);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Import {JobId} failed", work.JobId);
                tracker.Set(work.JobId, new ImportProgress(ImportState.Failed, 0, 0, 0, 0, 0, "The import failed; see the Brain log."));
            }
        }
    }
}
