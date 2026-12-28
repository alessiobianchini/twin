using System.Text.RegularExpressions;

namespace Twin.Brain.Persona;

/// <summary>
/// Reads what changed between a draft and the user's rewrite, with fixed rules (no model): a kind per habit seen. The kinds are what
/// repeats; the text itself is never turned into a line, only the habit.
/// </summary>
public static partial class CorrectionPatterns
{
    private const int MinWordsToCallShorter = 6;
    private const double ShorterRatio = 0.6;
    private const int MaxRemovedWords = 2;
    private const int MinWordLength = 4;
    private const int MaxWordLength = 30;
    private const string DropWordPrefix = "drop-word:";

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Words();

    public static IReadOnlyList<string> Detect(string original, string edited)
    {
        original = original.Trim();
        edited = edited.Trim();
        var kinds = new List<string>();
        if (original.Length == 0 || edited.Length == 0 || original == edited)
        {
            return kinds;
        }

        if (original.EndsWith('.') && !edited.EndsWith('.'))
        {
            kinds.Add("drop-period");
        }

        if (original.Count(c => c == '!') > edited.Count(c => c == '!'))
        {
            kinds.Add("drop-exclamation");
        }

        var originalWords = original.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        var editedWords = edited.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        if (originalWords >= MinWordsToCallShorter && editedWords <= originalWords * ShorterRatio)
        {
            kinds.Add("shorter");
        }

        if (char.IsUpper(original[0]) && char.IsLower(edited[0]))
        {
            kinds.Add("lowercase-start");
        }

        var hadEmoji = WritingStyle.HasEmoji(original);
        var hasEmoji = WritingStyle.HasEmoji(edited);
        if (hadEmoji && !hasEmoji)
        {
            kinds.Add("drop-emoji");
        }
        else if (!hadEmoji && hasEmoji)
        {
            kinds.Add("add-emoji");
        }

        // A word taken out of an otherwise kept sentence. A full rewrite removes many words and says nothing about any one of them.
        var kept = LongWords(edited).ToHashSet();
        var removed = LongWords(original).Where(w => !kept.Contains(w)).Distinct().ToList();
        if (removed.Count is > 0 and <= MaxRemovedWords)
        {
            kinds.AddRange(removed.Select(w => DropWordPrefix + w));
        }

        return kinds;
    }

    /// <summary>The persona line a kind proposes, in Italian like the rest of the profile; null for an unknown kind.</summary>
    public static (string Section, string Text)? LineFor(string kind)
    {
        switch (kind)
        {
            case "drop-period": return ("voice", "Non chiude i messaggi con il punto: lo toglie dalle bozze.");
            case "drop-exclamation": return ("voice", "Evita il punto esclamativo: nelle bozze lo toglie.");
            case "shorter": return ("voice", "Preferisce messaggi più corti: quando una bozza è lunga la riscrive in poche parole.");
            case "lowercase-start": return ("voice", "Comincia i messaggi in minuscolo.");
            case "drop-emoji": return ("voice", "Toglie le emoji dalle bozze.");
            case "add-emoji": return ("voice", "Aggiunge una emoji ai messaggi amichevoli.");
        }

        if (kind.StartsWith(DropWordPrefix, StringComparison.Ordinal))
        {
            var word = kind[DropWordPrefix.Length..];
            if (word.Length is >= MinWordLength and <= MaxWordLength && Words().Match(word) is { Success: true } m && m.Length == word.Length)
            {
                return ("never", $"Non usa la parola \"{word}\": quando compare in una bozza la toglie.");
            }
        }

        return null;
    }

    private static IEnumerable<string> LongWords(string text) =>
        Words().Matches(text).Select(m => m.Value.ToLowerInvariant()).Where(w => w.Length is >= MinWordLength and <= MaxWordLength);
}
