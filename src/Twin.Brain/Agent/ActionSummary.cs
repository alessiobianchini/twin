using System.Text;
using System.Text.Json;

namespace Twin.Brain.Agent;

/// <summary>What a confirmation card shows: the thing being changed in words, not the tool's raw JSON.</summary>
public static class ActionSummary
{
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

        // The accounts server changes an event or a task, or answers an email, only if this value belongs to the id: it is what the user can check.
        var titleKey = tool switch { "move_event" or "cancel_event" => "subject", "complete_task" or "update_task" => "title", "reply_email" or "draft_reply" => "to", _ => null };
        var skipId = titleKey is not null && input.TryGetValue(titleKey, out var title) && !string.IsNullOrWhiteSpace(Value(title));

        var lines = new StringBuilder();
        foreach (var (key, value) in input)
        {
            var shown = skipId && key == "id" ? "" : Value(value);
            if (shown.Length > 0)
            {
                lines.Append(lines.Length > 0 ? "\n" : "").Append(key).Append(": ").Append(shown);
            }
        }

        return lines.ToString();
    }

    // Never shortened: a value the user cannot see in full is a value they approve blind (an email body, for one).
    private static string Value(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : value.GetRawText();
}
