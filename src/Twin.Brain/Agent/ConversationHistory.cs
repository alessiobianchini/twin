using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Agent;

public sealed record HistoryMessage(string Role, string Text, DateTimeOffset At);

public sealed record ConversationSummary(Guid Id, string Channel, string Title, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>What the user and Twin said, for the UI: text only, without recalled facts, tool traffic or Twin's internal notes.</summary>
public static class ConversationHistory
{
    public const int TitleLength = 60;

    /// <returns>The text to show, or null when the message is not part of the visible conversation.</returns>
    public static string? Display(string role, string contentJson)
    {
        List<(string Type, string Text)> blocks = [];
        try
        {
            using var document = JsonDocument.Parse(contentJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (var block in document.RootElement.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object))
            {
                var type = block.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "";
                var text = block.TryGetProperty("text", out var x) && x.ValueKind == JsonValueKind.String ? x.GetString()! : "";
                blocks.Add((type, text));
            }
        }
        catch (JsonException)
        {
            return null;
        }

        string? shown;
        if (role == "assistant")
        {
            var parts = blocks.Where(b => b.Type == "text" && b.Text.Trim().Length > 0).Select(b => b.Text.Trim()).ToList();
            shown = parts.Count == 0 ? null : string.Join("\n\n", parts);
        }
        else
        {
            // The user's words are the last text block; before it there can be the recalled facts.
            shown = blocks.Any(b => b.Type == "tool_result") ? null : blocks.LastOrDefault(b => b.Type == "text" && !Picture.IsNote(b.Text)).Text?.Trim();
            if (blocks.Any(b => Picture.IsNote(b.Text)))
            {
                shown = $"🖼 {shown}".Trim();
            }
        }

        return string.IsNullOrEmpty(shown) || shown.StartsWith("[Twin]", StringComparison.Ordinal) ? null : shown;
    }

    public static string Title(string firstUserText)
    {
        var line = string.Join(' ', firstUserText.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= TitleLength ? line : line[..(TitleLength - 1)] + "…";
    }

    public static async Task<IReadOnlyList<ConversationSummary>> ListAsync(TwinDbContext db, int take, CancellationToken cancellationToken)
    {
        var rows = await db.Conversations.AsNoTracking()
            .Select(c => new { c.Id, c.Channel, c.CreatedAt, Last = db.Messages.Where(m => m.ConversationId == c.Id).Max(m => (DateTimeOffset?)m.CreatedAt) })
            .OrderByDescending(c => c.Last ?? c.CreatedAt).Take(Math.Clamp(take, 1, 100)).ToListAsync(cancellationToken);
        var titles = await TitlesAsync(db, [.. rows.Select(r => r.Id)], cancellationToken);
        return [.. rows.Select(r => new ConversationSummary(r.Id, r.Channel, titles[r.Id], r.CreatedAt, r.Last ?? r.CreatedAt))];
    }

    /// <summary>A title for each of the conversations: the first thing the user said in it.</summary>
    public static async Task<IReadOnlyDictionary<Guid, string>> TitlesAsync(TwinDbContext db, IReadOnlyList<Guid> ids, CancellationToken cancellationToken)
    {
        var firsts = await db.Messages.AsNoTracking().Where(m => ids.Contains(m.ConversationId) && m.Role == "user")
            .OrderBy(m => m.Sequence).Select(m => new { m.ConversationId, m.ContentJson }).ToListAsync(cancellationToken);
        var titles = firsts.Select(f => (f.ConversationId, Text: Display("user", f.ContentJson))).Where(f => f.Text is not null)
            .GroupBy(f => f.ConversationId).ToDictionary(g => g.Key, g => Title(g.First().Text!));
        return ids.ToDictionary(id => id, id => titles.GetValueOrDefault(id, "(untitled)"));
    }

    /// <returns>Null when the conversation does not exist.</returns>
    public static async Task<IReadOnlyList<HistoryMessage>?> MessagesAsync(TwinDbContext db, Guid conversationId, CancellationToken cancellationToken)
    {
        if (!await db.Conversations.AnyAsync(c => c.Id == conversationId, cancellationToken))
        {
            return null;
        }

        var rows = await db.Messages.AsNoTracking().Where(m => m.ConversationId == conversationId).OrderBy(m => m.Sequence).ToListAsync(cancellationToken);
        return [.. rows.Select(m => (m, Text: Display(m.Role, m.ContentJson))).Where(x => x.Text is not null).Select(x => new HistoryMessage(x.m.Role, x.Text!, x.m.CreatedAt))];
    }

    /// <summary>
    /// Deletes a conversation with its messages, waiting confirmations, summary and channel link. The audit log and the facts Twin
    /// remembered from it stay: they have their own screens and their own lifetime.
    /// </summary>
    /// <returns>False when the conversation does not exist.</returns>
    public static Task<bool> DeleteAsync(TwinDbContext db, Guid conversationId, CancellationToken cancellationToken) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async ct =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await db.Messages.Where(m => m.ConversationId == conversationId).ExecuteDeleteAsync(ct);
            await db.PendingActions.Where(a => a.ConversationId == conversationId).ExecuteDeleteAsync(ct);
            await db.ChannelBindings.Where(b => b.ConversationId == conversationId).ExecuteDeleteAsync(ct);
            var deleted = await db.Conversations.Where(c => c.Id == conversationId).ExecuteDeleteAsync(ct); // the summary goes with it (cascade)
            await transaction.CommitAsync(ct);
            return deleted > 0;
        }, cancellationToken);
}
