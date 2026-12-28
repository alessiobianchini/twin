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

    /// <summary>Lines for the Voice section, in the user's language (English until one is chosen). Each states a measured habit.</summary>
    public IReadOnlyList<string> ProposeLines(string? language)
    {
        var text = PersonaText.For(language);
        var lines = new List<string>();
        string Fill(string template, params object[] args) => string.Format(CultureInfo.InvariantCulture, template, args);
        var pct = (double share) => ((int)Math.Round(share * 100)).ToString(CultureInfo.InvariantCulture) + "%";
        var median = MedianWords.ToString("0.#", CultureInfo.InvariantCulture);
        var medianWords = Fill(MedianWords == 1 ? text.OneWord : text.ManyWords, median);

        lines.Add(Fill(MedianWords <= ShortWords && ShortShare >= 0.6 ? text.ShortMessages : text.LongMessages, medianWords, pct(ShortShare), ShortWords + 1));

        var periodEvery = Math.Max(1, (int)Math.Round(1 / PeriodShare));
        lines.Add(PeriodShare < 0.05 ? text.PeriodNever : periodEvery == 1 ? text.PeriodAlways : Fill(text.PeriodSome, periodEvery));

        lines.Add(ExclamationShare < 0.05 ? text.ExclamationRare : Fill(text.ExclamationOften, pct(ExclamationShare)));

        if (QuestionShare >= 0.1)
        {
            lines.Add(Fill(text.Questions, pct(QuestionShare)));
        }

        lines.Add(EmojiShare < 0.03 ? text.EmojiRare : Fill(text.Emoji, pct(EmojiShare), string.Join(" ", TopEmoji)));

        if (LowercaseStartShare >= 0.5)
        {
            lines.Add(Fill(text.LowercaseStart, pct(LowercaseStartShare)));
        }

        if (Habits.Count > 0)
        {
            lines.Add(Fill(text.Habits, string.Join(", ", Habits.Select(h => $"\"{h}\""))));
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
