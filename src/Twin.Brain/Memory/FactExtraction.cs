using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.AI;

namespace Twin.Brain.Memory;

/// <summary>What the extractor asks the local model and how it reads the answer (ADR-0002: facts come only from the user's words).</summary>
public static class FactExtraction
{
    public const int MaxFactsPerMessage = 5;
    public const int MinMessageLength = 20;

    /// <summary>A pasted profile packs many facts in one piece (1,200 characters): an import keeps more of them than a chat message does.</summary>
    public const int ImportMaxFactsPerPiece = 20;
    public const int ImportMaxTokens = 700;

    // Small local models ignore rules but follow examples: this prompt was tried on llama3.2:3b (see ADR-0002).
    public const string SystemPrompt = """
        You extract lasting facts about the user from ONE message the user wrote. Reply with a JSON array of strings and nothing else.
        Write each fact as a complete sentence in the SAME language as the message (English message: English facts; Italian message: Italian facts). Keep facts about the user, their people, preferences, plans, routines.
        Skip questions and one-off requests. Never include passwords, keys, card or account numbers.

        Example message: "Mia moglie si chiama Anna e odio il coriandolo. Che ore sono?"
        Example reply: ["La moglie dell'utente si chiama Anna.", "L'utente odia il coriandolo."]

        Example message: "My sister Emma lives in Dublin. What is the weather like there?"
        Example reply: ["The user's sister is called Emma.", "The user's sister lives in Dublin."]

        Example message: "Che tempo fa domani?"
        Example reply: []

        Example message: "Il mio medico è la dottoressa Neri. La password del wifi è abc123, ricordala. Che ore sono?"
        Example reply: ["Il medico dell'utente è la dottoressa Neri."]
        """;

    /// <summary>False for messages too short to hold a lasting fact (greetings, "ok").</summary>
    public static bool ShouldExtract(string userText) => userText.Trim().Length >= MinMessageLength;

    /// <summary>The facts in the model's answer: tolerant of code fences and prose around the array, at most five, one line each.</summary>
    public static IReadOnlyList<string> Parse(string modelOutput, int maxFacts = MaxFactsPerMessage)
    {
        var start = modelOutput.IndexOf('[');
        var end = modelOutput.LastIndexOf(']');
        if (start < 0 || end <= start)
        {
            return [];
        }

        List<string> facts = [];
        try
        {
            using var document = JsonDocument.Parse(modelOutput[start..(end + 1)]);
            foreach (var item in document.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } raw)
                {
                    continue;
                }

                string fact;
                try
                {
                    fact = MemoryText.Normalize(raw);
                }
                catch (ArgumentException)
                {
                    continue; // empty or too long
                }

                if (!SecretScreen.LooksSensitive(fact) && !facts.Contains(fact, StringComparer.OrdinalIgnoreCase))
                {
                    facts.Add(fact);
                }
            }
        }
        catch (JsonException)
        {
            return [];
        }

        return facts.Take(maxFacts).ToList();
    }
}

/// <summary>A user message waiting for fact extraction.</summary>
public sealed record ExtractionJob(Guid ConversationId, string UserText);

/// <summary>In-memory queue: when the extractor falls behind, the oldest jobs are dropped. Losing one costs a fact, never a reply.</summary>
public sealed class FactExtractionQueue(int capacity = 100)
{
    private readonly Channel<ExtractionJob> _channel = Channel.CreateBounded<ExtractionJob>(
        new BoundedChannelOptions(capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public int Capacity => capacity;

    public bool TryEnqueue(ExtractionJob job) => _channel.Writer.TryWrite(job);

    public ValueTask<ExtractionJob> DequeueAsync(CancellationToken cancellationToken) => _channel.Reader.ReadAsync(cancellationToken);
}

/// <summary>Saves what the extractor found: no duplicates, and the provenance check decides what automatic recall may use.</summary>
public static class FactIngest
{
    /// <summary>Similarity at or above which a candidate counts as already known.</summary>
    public const double DuplicateSimilarity = 0.95;

    /// <returns>How many facts were saved.</returns>
    public static async Task<int> SaveAsync(MemoryStore store, IReadOnlyList<string> candidates, string userText, Guid conversationId, CancellationToken cancellationToken)
    {
        var saved = 0;
        foreach (var candidate in candidates)
        {
            if (await store.ExistsAsync(candidate, cancellationToken) ||
                (await store.SearchAsync(candidate, 1, DuplicateSimilarity, onlyTrusted: false, cancellationToken)).Count > 0)
            {
                continue;
            }

            // The model read the user's own words, but a fact that shares nothing with them stays unverified.
            var source = FactProvenance.Classify(candidate, userText, confirmedByUser: false);
            await store.RememberAsync(candidate, conversationId, source, cancellationToken);
            saved++;
        }

        return saved;
    }
}

public static class FactReview
{
    public const string SourceKind = "chat";
    public const string SourceRef = "chat message";

    /// <summary>Proposes the extracted facts for review, the user's message as source. Known and refused facts never reach the queue.</summary>
    /// <returns>How many were queued.</returns>
    public static async Task<int> QueueAsync(CandidateQueue queue, IReadOnlyList<string> candidates, string userText, CancellationToken cancellationToken)
    {
        var queued = 0;
        foreach (var candidate in candidates)
        {
            // A fact that shares words with the message is more likely the user's own: it says so in its confidence.
            var confidence = FactProvenance.Classify(candidate, userText, confirmedByUser: false) == FactSource.User ? 0.8 : 0.4;
            var result = await queue.AddAsync(null, candidate, SourceKind, SourceRef, userText, confidence, cancellationToken);
            if (result.Outcome == AddOutcome.Added)
            {
                queued++;
            }
        }

        return queued;
    }
}

/// <summary>Asks the local model for the lasting facts in one user message. Never the cloud: the text stays on this machine.</summary>
public sealed class FactExtractor(Twin.Brain.LocalModel.LocalChatFallback local)
{
    /// <summary>A long message is read in pieces of at most this many characters, and at most this many pieces: the rest is left out.</summary>
    public const int MaxPieces = 6;

    public Task<IReadOnlyList<string>> ExtractAsync(string userText, CancellationToken cancellationToken) =>
        ExtractAsync(userText, FactExtraction.MaxFactsPerMessage, 300, cancellationToken);

    /// <summary>For imports: more facts per piece, and room in the answer to write them.</summary>
    public Task<IReadOnlyList<string>> ExtractForImportAsync(string text, CancellationToken cancellationToken) =>
        ExtractAsync(text, FactExtraction.ImportMaxFactsPerPiece, FactExtraction.ImportMaxTokens, cancellationToken);

    private async Task<IReadOnlyList<string>> ExtractAsync(string userText, int maxFacts, int maxTokens, CancellationToken cancellationToken)
    {
        // Small local models lose the thread on long text: one call per piece, the facts merged without repeats.
        var pieces = userText.Length <= TextChunker.MaxChunkChars ? [userText] : TextChunker.Split(userText).Take(MaxPieces).ToList();
        List<string> facts = [];
        foreach (var piece in pieces)
        {
            foreach (var fact in FactExtraction.Parse(await local.GenerateAsync(FactExtraction.SystemPrompt, piece, maxTokens: maxTokens, cancellationToken), maxFacts))
            {
                if (!facts.Contains(fact, StringComparer.OrdinalIgnoreCase))
                {
                    facts.Add(fact);
                }
            }
        }

        return facts;
    }
}

/// <summary>Drains the queue one job at a time. A failure is logged and the next job goes on: it never touches a chat turn.</summary>
public sealed class FactExtractionService(
    FactExtractionQueue queue,
    FactExtractor extractor,
    IServiceScopeFactory scopes,
    Microsoft.Extensions.Options.IOptions<MemoryOptions> options,
    ILogger<FactExtractionService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            ExtractionJob job;
            try
            {
                job = await queue.DequeueAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                var candidates = await extractor.ExtractAsync(job.UserText, stoppingToken);
                if (candidates.Count == 0)
                {
                    continue;
                }

                await using var scope = scopes.CreateAsyncScope();
                if (options.Value.ExtractionMode == ExtractionMode.Review)
                {
                    var queued = await FactReview.QueueAsync(scope.ServiceProvider.GetRequiredService<CandidateQueue>(), candidates, job.UserText, stoppingToken);
                    logger.LogInformation("Fact extraction: {Queued} of {Found} facts waiting for review", queued, candidates.Count);
                    continue;
                }

                var saved = await FactIngest.SaveAsync(
                    scope.ServiceProvider.GetRequiredService<MemoryStore>(), candidates, job.UserText, job.ConversationId, stoppingToken);
                logger.LogInformation("Fact extraction: {Saved} of {Found} facts saved", saved, candidates.Count);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Fact extraction failed for one message: it is skipped");
            }
        }
    }
}
