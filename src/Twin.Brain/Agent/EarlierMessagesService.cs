using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.Episodes;
using Twin.Brain.LocalModel;
using Twin.Brain.Memory;

namespace Twin.Brain.Agent;

/// <summary>Summarises the older part of long conversations with the local model (never the cloud), between turns so nobody waits for it.</summary>
public sealed class EarlierMessagesService(
    IServiceScopeFactory scopes, LocalChatFallback local, IOptions<TwinOptions> options, TimeProvider time, ILogger<EarlierMessagesService> logger) : BackgroundService
{
    private static readonly TimeSpan Recent = TimeSpan.FromHours(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
            {
                logger.LogWarning(ex, "The older part of a long conversation could not be summarised: it is tried again later");
            }
        }
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var limits = HistoryLimits.For(options.Value.Provider, local.MaxHistoryMessages);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TwinDbContext>();

        // Only conversations in use: an old one is looked at again after its next message.
        var since = time.GetUtcNow() - Recent;
        var due = await db.Conversations.AsNoTracking()
            .Where(c => db.Messages.Any(m => m.ConversationId == c.Id && m.CreatedAt >= since))
            .Select(c => new
            {
                c.Id, c.EarlierSummary, c.SummarisedUpTo,
                Count = db.Messages.Count(m => m.ConversationId == c.Id && m.Sequence >= c.SummarisedUpTo),
                Chars = db.Messages.Where(m => m.ConversationId == c.Id && m.Sequence >= c.SummarisedUpTo).Sum(m => (long)m.ContentJson.Length),
            })
            .Where(c => c.Count > limits.MaxMessages || c.Chars > limits.MaxChars)
            .ToListAsync(cancellationToken);

        var done = 0;
        foreach (var conversation in due)
        {
            var messages = await db.Messages.AsNoTracking()
                .Where(m => m.ConversationId == conversation.Id && m.Sequence >= conversation.SummarisedUpTo)
                .OrderBy(m => m.Sequence)
                .Select(m => new StoredMessage(m.Sequence, m.Role, m.ContentJson))
                .ToListAsync(cancellationToken);
            if (EarlierMessages.CutAt(messages, limits) is not { } cut)
            {
                continue;
            }

            // In pieces, so that a small context window is enough; each piece updates the notes of the one before.
            var summary = conversation.EarlierSummary;
            var older = messages.Where(m => m.Sequence < cut).Select(m => (m.Role, m.ContentJson));
            foreach (var piece in EpisodeSummary.Lines(older).Chunk(EpisodeSummary.MaxTranscriptChars))
            {
                var input = $"Notes so far:\n{summary ?? "(none)"}\n\nMessages after them:\n{new string(piece)}";
                var answer = await local.GenerateAsync(EarlierMessages.SystemPrompt, input, maxTokens: 600, cancellationToken);
                summary = EpisodeSummary.Clean(answer, EarlierMessages.MaxSummaryChars) ?? summary;
            }

            // Only if nothing else moved the cut meanwhile. A turn that is running keeps what it already read.
            done += await db.Conversations
                .Where(c => c.Id == conversation.Id && c.SummarisedUpTo == conversation.SummarisedUpTo)
                .ExecuteUpdateAsync(c => c.SetProperty(x => x.EarlierSummary, summary).SetProperty(x => x.SummarisedUpTo, cut), cancellationToken);
        }

        if (done > 0)
        {
            logger.LogInformation("Long conversations: the older part of {Count} was summarised", done);
        }

        return done;
    }
}
