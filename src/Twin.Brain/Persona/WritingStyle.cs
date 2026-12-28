using System.Globalization;
using System.Text.RegularExpressions;

namespace Twin.Brain.Persona;

/// <summary>
/// Numbers about how the user writes, taken from messages they wrote themselves. Only measurements: the text is read and
/// forgotten, nothing of it is stored, and the lines it proposes describe habits, never content.
/// </summary>
public sealed partial record WritingStyle(
    int Count,
    double MedianWords,
    double ShortShare,
    double PeriodShare,
    double ExclamationShare,
    double QuestionShare,
    double EmojiShare,
    IReadOnlyList<string> TopEmoji,
    double LowercaseStartShare,
    IReadOnlyList<string> Habits)
{
    public const int MinMessages = 50;
    private const int ShortWords = 8;
    private const double HabitShare = 0.08;

    private static readonly string[] HabitCandidates =
        ["ok", "okk", "va bene", "top", "boh", "mica", "comunque", "infatti", "allora", "tanto", "almeno", "dai", "ecco", "però", "quindi", "esatto"];

    [GeneratedRegex(@"[\p{So}\p{Cs}]+")]
    private static partial Regex EmojiRun();

    public static WritingStyle Analyze(IReadOnlyList<string> messages)
    {
        if (messages.Count < MinMessages)
        {
            throw new ArgumentException($"At least {MinMessages} of your messages are needed to see a pattern; this has {messages.Count}.", nameof(messages));
        }

        var n = (double)messages.Count;
        var words = messages.Select(m => m.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length).Order().ToList();
        var median = words.Count % 2 == 1 ? words[words.Count / 2] : (words[(words.Count / 2) - 1] + words[words.Count / 2]) / 2.0;

        double Share(Func<string, bool> test) => messages.Count(test) / n;

        var emojiCounts = new Dictionary<string, int>();
        foreach (var message in messages)
        {
            foreach (var emoji in StringInfoElements(message).Where(IsEmoji).Distinct())
            {
                emojiCounts[emoji] = emojiCounts.GetValueOrDefault(emoji) + 1;
            }
        }

        var habits = HabitCandidates
            .Where(h => Share(m => Regex.IsMatch(m, $@"(?<![\p{{L}}]){Regex.Escape(h)}(?![\p{{L}}])", RegexOptions.IgnoreCase)) >= HabitShare)
            .ToList();

        return new WritingStyle(
            messages.Count,
            median,
            Share(m => m.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length <= ShortWords),
            Share(m => m.TrimEnd().EndsWith('.')),
            Share(m => m.TrimEnd().EndsWith('!')),
            Share(m => m.TrimEnd().EndsWith('?')),
            Share(m => StringInfoElements(m).Any(IsEmoji)),
            [.. emojiCounts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Take(3).Select(kv => kv.Key)],
            Share(m => m.Length > 0 && char.IsLower(m[0])),
            habits);
    }

    /// <summary>Lines for the Voice section, in Italian like the rest of the profile. Each states a measured habit.</summary>
    public IReadOnlyList<string> ProposeLines()
    {
        var lines = new List<string>();
        var pct = (double share) => ((int)Math.Round(share * 100)).ToString(CultureInfo.InvariantCulture) + "%";
        var median = MedianWords.ToString("0.#", CultureInfo.InvariantCulture);

        if (MedianWords <= ShortWords && ShortShare >= 0.6)
        {
            lines.Add($"In chat scrive messaggi brevi: mediana di {median} parole, {pct(ShortShare)} dei messaggi sotto le {ShortWords + 1} parole. Preferisce più messaggi corti a un paragrafo.");
        }
        else
        {
            lines.Add($"In chat scrive messaggi di lunghezza media o lunga: mediana di {median} parole, solo {pct(ShortShare)} sotto le {ShortWords + 1}.");
        }

        lines.Add(PeriodShare < 0.05
            ? "Quasi mai chiude il messaggio con il punto."
            : $"Chiude con il punto circa un messaggio su {Math.Max(1, (int)Math.Round(1 / PeriodShare))}.");

        lines.Add(ExclamationShare < 0.05
            ? "Il punto esclamativo è raro."
            : $"Il punto esclamativo è frequente ({pct(ExclamationShare)} dei messaggi finisce con '!').");

        if (QuestionShare >= 0.1)
        {
            lines.Add($"Fa spesso domande dirette e brevi ({pct(QuestionShare)} dei messaggi finisce con '?').");
        }

        lines.Add(EmojiShare < 0.03
            ? "Quasi non usa emoji."
            : $"Emoji in circa {pct(EmojiShare)} dei messaggi, soprattutto {string.Join(" ", TopEmoji)}.");

        if (LowercaseStartShare >= 0.5)
        {
            lines.Add($"Spesso comincia il messaggio in minuscolo ({pct(LowercaseStartShare)}).");
        }

        if (Habits.Count > 0)
        {
            lines.Add("Espressioni ricorrenti: " + string.Join(", ", Habits.Select(h => $"\"{h}\"")) + ".");
        }

        return lines;
    }

    internal static bool HasEmoji(string text) => StringInfoElements(text).Any(IsEmoji);

    private static IEnumerable<string> StringInfoElements(string text)
    {
        var e = StringInfo.GetTextElementEnumerator(text);
        while (e.MoveNext())
        {
            yield return (string)e.Current;
        }
    }

    private static bool IsEmoji(string element) =>
        EmojiRun().IsMatch(element) && element.Any(c => !char.IsAscii(c) && !char.IsLetterOrDigit(c));
}
