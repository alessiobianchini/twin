using System.Globalization;
using System.Text;

namespace Twin.Brain.Memory;

/// <summary>Everything Twin remembers, as one Markdown file the user can keep, read or hand to another tool.</summary>
public static class MemoryExport
{
    public static string ToMarkdown(IReadOnlyList<FactListItem> facts, DateTimeOffset now)
    {
        var text = new StringBuilder();
        text.Append("# Twin memory\n\n");
        text.Append(CultureInfo.InvariantCulture, $"Exported {now:yyyy-MM-dd} · {facts.Count} facts\n\n");
        foreach (var fact in facts)
        {
            var line = string.Join(' ', fact.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
            var until = fact.ValidUntil is { } end ? $", valid until {end:yyyy-MM-dd}" : "";
            text.Append(CultureInfo.InvariantCulture, $"- {line} _({fact.CreatedAt:yyyy-MM-dd}, {fact.Source}{until})_\n");
        }

        return text.ToString();
    }
}
