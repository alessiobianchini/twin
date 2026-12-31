using Anthropic;
using Anthropic.Models.Beta.Messages;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.Episodes;
using Twin.Brain.LocalModel;
using Twin.Brain.Memory;

namespace Twin.Brain.Agent;

/// <summary>
/// Summarises the older part of long conversations between turns, so nobody waits for it. The local model does it; without one,
/// Claude, which already gets the same messages at every turn.
/// </summary>
public sealed class EarlierMessagesService(
    IServiceScopeFactory scopes, IOptions<TwinOptions> options, TimeProvider time, ILogger<EarlierMessagesService> logger,
    LocalChatFallback? local = null, AnthropicClient? claude = null) : BackgroundService
{
    private sealed record DueConversation(Guid Id, string? EarlierSummary, int SummarisedUpTo);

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
                if (local is null)
                {
                    await Task.Delay(TimeSpan.FromMinutes(10), time, stoppingToken); // every try is paid for
                }
            }
        }
    }

    public async Task<int> RunOnceAsync(CancellationToken cancellationToken)
    {
        var limits = HistoryLimits.For(options.Value.Provider, local?.MaxHistoryMessages ?? 0);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TwinDbContext>();

        // Only conversations in use: an old one is looked at again after its next message.
        var since = time.GetUtcNow() - Recent;
        // In SQL: on a jsonb column EF reads ".Length" as a property of the JSON, which is not there, and every length is 0.
        var due = await db.Database.SqlQuery<DueConversation>($"""
            SELECT c."Id", c."EarlierSummary", c."SummarisedUpTo"
            FROM "Conversations" c JOIN "Messages" m ON m."ConversationId" = c."Id" AND m."Sequence" >= c."SummarisedUpTo"
            WHERE EXISTS (SELECT 1 FROM "Messages" r WHERE r."ConversationId" = c."Id" AND r."CreatedAt" >= {since})
            GROUP BY c."Id"
            HAVING count(*) > {limits.MaxMessages} OR sum(length(m."ContentJson"::text)) > {limits.MaxChars}
            """).ToListAsync(cancellationToken);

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
                var answer = local is not null
                    ? await local.GenerateAsync(EarlierMessages.SystemPrompt, input, maxTokens: 600, cancellationToken)
                    : await AskClaudeAsync(input, cancellationToken);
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

    /// <exception cref="InvalidOperationException">The notes are not complete: cutting now would lose what they miss.</exception>
    private async Task<string> AskClaudeAsync(string input, CancellationToken cancellationToken)
    {
        var response = await claude!.Beta.Messages.Create(new MessageCreateParams
        {
            Model = options.Value.Model,
            MaxTokens = 4000, // thinking counts too
            System = EarlierMessages.SystemPrompt,
            Messages = [new BetaUserMessageParam { Content = input }],
            OutputConfig = new BetaOutputConfig { Effort = Effort.Low },
        }, cancellationToken);
        var stopReason = response.StopReason?.Raw();
        return stopReason == "end_turn"
            ? string.Concat(response.Content.Select(b => b.TryPickText(out var text) ? text.Text : ""))
            : throw new InvalidOperationException($"Claude did not finish the notes ({stopReason}).");
    }
}
