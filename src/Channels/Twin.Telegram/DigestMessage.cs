namespace Twin.Telegram;

/// <summary>One thing Twin did without asking, as the Brain's autonomy digest lists it.</summary>
public sealed record DigestEntry(DateTimeOffset At, string Tool, string? Summary, bool IsError);

public static class DigestMessage
{
    public const int MaxLines = 8;

    /// <returns>The message, or null when Twin did nothing on its own (nothing to say, nothing sent).</returns>
    public static string? Format(IReadOnlyList<DigestEntry> entries, BotText text)
    {
        if (entries.Count == 0)
        {
            return null;
        }

        var lines = entries.Take(MaxLines).Select(e =>
            $"{(e.IsError ? "⚠️" : "•")} {e.Tool}{(string.IsNullOrWhiteSpace(e.Summary) ? "" : " — " + e.Summary)}").ToList();
        if (entries.Count > MaxLines)
        {
            lines.Add(string.Format(text.Culture, text.DigestMore, entries.Count - MaxLines));
        }

        return text.DigestTitle + "\n" + string.Join("\n", lines);
    }
}
