using System.Text;
using System.Text.Json;

namespace Twin.Brain.Agent;

/// <summary>What a confirmation card shows: the thing being changed in words, not the tool's raw JSON.</summary>
public static class ActionSummary
{
    private const int MaxValue = 300;

    public static async Task<string> DescribeAsync(
        string tool,
        IReadOnlyDictionary<string, JsonElement> input,
        Func<Guid, Task<string?>> factText)
    {
        // The card goes only to the user who asked, so it shows what they are approving in full. "Sensitive inputs" are kept out of
        // the audit log and the stored conversation, not hidden from the owner (a masked card cannot be approved knowingly).
        if (tool == "remember" && input.TryGetValue("fact", out var fact) && fact.ValueKind == JsonValueKind.String && fact.GetString() is { Length: > 0 } remembered)
        {
            return remembered;
        }

        // Memory tools carry only an id: show the fact it points to.
        if (tool is "forget" or "restore_memory"
            && input.TryGetValue("id", out var id) && id.ValueKind == JsonValueKind.String
            && Guid.TryParse(id.GetString(), out var factId)
            && await factText(factId) is { Length: > 0 } text)
        {
            return text;
        }

        var lines = new StringBuilder();
        foreach (var (key, value) in input)
        {
            var shown = Value(value);
            if (shown.Length > 0)
            {
                lines.Append(lines.Length > 0 ? "\n" : "").Append(key).Append(": ").Append(shown);
            }
        }

        return lines.ToString();
    }

    private static string Value(JsonElement value)
    {
        var text = value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();
        return text.Length <= MaxValue ? text : text[..(MaxValue - 1)] + "…";
    }
}
