using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Agent;

/// <param name="Text">Words to look for: a message matches when it has them all, in any order.</param>
public sealed record SearchRequest(string? Text);

/// <param name="Snippet">The words found, with a little of the text around them.</param>
/// <param name="At">When the message found was written.</param>
public sealed record FoundConversation(Guid Id, string Title, string Snippet, DateTimeOffset At);

/// <summary>Finds past conversations by what the user or Twin wrote in them, without the model and without leaving Postgres.</summary>
public static partial class ConversationSearch
{
    public const int MaxResults = 20;
    public const int MinLength = 2;
    public const int MaxLength = 200;
    private const int SnippetLength = 160;

    public static async Task<IReadOnlyList<FoundConversation>> FindAsync(TwinDbContext db, string text, CancellationToken cancellationToken)
    {
        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
        {
            return [];
        }

        // Postgres only narrows down, over the whole JSON. It gets the plain letters of each word: how it treats the case of "À" depends
        // on the locale of the database, and "%" or a quote mean something else to it.
        var patterns = words.Select(w => PlainPart().Matches(w).Select(m => m.Value).MaxBy(v => v.Length)).OfType<string>().Select(p => $"%{p}%").ToArray();
        var query = db.Messages.FromSql($"""select * from "Messages" where "ContentJson"::text ilike all ({patterns})""").AsNoTracking();

        Dictionary<Guid, (string Snippet, DateTimeOffset At)> found = [];
        await foreach (var message in query.OrderByDescending(m => m.CreatedAt).ThenByDescending(m => m.Id)
            .Select(m => new { m.ConversationId, m.Role, m.ContentJson, m.CreatedAt }).AsAsyncEnumerable().WithCancellation(cancellationToken))
        {
            if (!found.ContainsKey(message.ConversationId)
                && ConversationHistory.Display(message.Role, message.ContentJson) is { } shown
                && words.All(w => shown.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
            {
                found.Add(message.ConversationId, (Snippet(shown, words[0]), message.CreatedAt));
                if (found.Count == MaxResults)
                {
                    break;
                }
            }
        }

        var titles = await ConversationHistory.TitlesAsync(db, [.. found.Keys], cancellationToken);
        return [.. found.OrderByDescending(f => f.Value.At).Select(f => new FoundConversation(f.Key, titles[f.Key], f.Value.Snippet, f.Value.At))];
    }

    private static string Snippet(string shown, string word)
    {
        var line = string.Join(' ', shown.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var start = Math.Max(0, line.IndexOf(word, StringComparison.CurrentCultureIgnoreCase) - SnippetLength / 3);
        start = Math.Min(start, Math.Max(0, line.Length - SnippetLength));
        var end = Math.Min(line.Length, start + SnippetLength);
        return (start > 0 ? "…" : "") + line[start..end] + (end < line.Length ? "…" : "");
    }

    [GeneratedRegex("[A-Za-z0-9]+")]
    private static partial Regex PlainPart();
}
