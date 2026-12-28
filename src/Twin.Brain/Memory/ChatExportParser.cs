using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Twin.Brain.Memory;

/// <summary>
/// Pulls out only what the user wrote from a chat export (ADR-0003, decision 8; ADR-0004, decision 18):
/// what others or the assistant said is never read.
/// </summary>
public static partial class ChatExportParser
{
    public static readonly string[] Kinds = ["claude", "chatgpt", "telegram", "whatsapp"];

    public const int MinMessageChars = 20;

    /// <param name="kind">claude, chatgpt or telegram.</param>
    /// <param name="me">Telegram only: the name the user has in the export ("from" field).</param>
    /// <returns>The user's messages, one paragraph each, oldest first within each conversation.</returns>
    /// <exception cref="ArgumentException">The kind is unknown, the JSON is not valid, or (telegram) <paramref name="me"/> is missing.</exception>
    public static string ExtractUserText(string kind, string json, string? me)
    {
        if (!Kinds.Contains(kind))
        {
            throw new ArgumentException($"Unknown export kind '{kind}': use claude, chatgpt, telegram or whatsapp.", nameof(kind));
        }

        if (kind == "whatsapp")
        {
            return ExtractWhatsApp(json, me);
        }

        if (kind == "telegram" && string.IsNullOrWhiteSpace(me))
        {
            throw new ArgumentException("For a Telegram export, say which name is yours.", nameof(me));
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            throw new ArgumentException("The export is not valid JSON.", nameof(json));
        }

        using (document)
        {
            var messages = kind switch
            {
                "claude" => Claude(document.RootElement),
                "chatgpt" => ChatGpt(document.RootElement),
                _ => Telegram(document.RootElement, me!.Trim()),
            };
            return string.Join("\n\n", messages.Select(m => m.Trim()).Where(m => m.Length >= MinMessageChars));
        }
    }

    // "12/03/2026, 21:14 - Name: text" (Android) or "[12/03/26, 21:14:05] Name: text" (iPhone), with invisible marks and AM/PM variants.
    [GeneratedRegex(@"^[\u200e\u200f\ufeff]*\[?(\d{1,4}[./-]\d{1,2}[./-]\d{1,4}),?\s+\d{1,2}[:.]\d{2}(?:[:.]\d{2})?(?:\s?[AaPp]\.?[Mm]\.?)?\]?\s*(?:-\s*)?(?<rest>.*)$")]
    private static partial Regex WhatsAppHeader();

    private static readonly string[] WhatsAppPlaceholders =
    [
        "<media omitted>", "<media omessi>", "<media esclusi>", "<allegato", "image omitted", "video omitted", "audio omitted", "sticker omitted", "gif omitted", "document omitted",
        "immagine omessa", "audio omesso", "video omesso", "sticker omesso", "gif omessa", "documento omesso", "this message was deleted", "you deleted this message",
        "questo messaggio è stato eliminato", "hai eliminato questo messaggio", "messaggio eliminato", "(file allegato)", "(file attached)", "null",
    ];

    // The Markdown form some export tools write: "[2:03 PM] **Name:** text" under "## date" headings; "__[Call]__" lines are system lines.
    [GeneratedRegex(@"^\[\d{1,2}:\d{2}\s?[AaPp][Mm]\]\s+\*\*(?<name>.{1,60}?):\*\*\s?(?<text>.*)$")]
    private static partial Regex MarkdownHeader();

    [GeneratedRegex(@"^\[\d{1,2}:\d{2}\s?[AaPp][Mm]\]\s+__")]
    private static partial Regex MarkdownSystem();

    [GeneratedRegex(@"^\[(?:Image|Video|Document|Sticker|GIF|Forwarded|Audio)\]\s*", RegexOptions.IgnoreCase)]
    private static partial Regex MarkdownTag();

    [GeneratedRegex(@"^\[[^\]]*\]$")]
    private static partial Regex OnlyATag();

    /// <summary>
    /// WhatsApp "Export chat" text: only the messages written by <paramref name="me"/> are kept (what the others said is never read),
    /// without system lines, media placeholders or very short messages.
    /// </summary>
    /// <exception cref="ArgumentException">The text is not a WhatsApp export, or the name is missing or not among the senders (the names found are listed).</exception>
    public static string ExtractWhatsApp(string export, string? me) =>
        string.Join("\n\n", WhatsAppMessages(export, me).Where(t => t.Length >= MinMessageChars));

    /// <summary>
    /// The messages written by <paramref name="me"/>, one entry each and in order, whatever their length, without media placeholders.
    /// Understands the classic text export and its Markdown form (where the owner is called "You", so the name may be left out).
    /// </summary>
    public static IReadOnlyList<string> WhatsAppMessages(string export, string? me)
    {
        var messages = new List<(string Sender, StringBuilder Text)>();
        var open = false; // false after a heading or a rule: following lines belong to no message
        foreach (var raw in export.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (MarkdownHeader().Match(line) is { Success: true } md)
            {
                messages.Add((md.Groups["name"].Value.Trim(), new StringBuilder(md.Groups["text"].Value)));
                open = true;
                continue;
            }

            if (MarkdownSystem().IsMatch(line))
            {
                messages.Add(("", new StringBuilder()));
                open = true;
                continue;
            }

            var header = WhatsAppHeader().Match(line);
            if (header.Success)
            {
                var rest = header.Groups["rest"].Value;
                var colon = rest.IndexOf(": ", StringComparison.Ordinal);
                if (colon > 0 && colon <= 60)
                {
                    messages.Add((rest[..colon].Trim('\u200e', '\u200f', ' '), new StringBuilder(rest[(colon + 2)..])));
                }
                else
                {
                    messages.Add(("", new StringBuilder())); // a system line: nobody's message, and its continuation lines are nobody's either
                }

                open = true;
            }
            else if (line.StartsWith('#') || line.StartsWith("---", StringComparison.Ordinal) || line.StartsWith("Export date:", StringComparison.Ordinal))
            {
                open = false;
            }
            else if (open && messages.Count > 0 && !line.StartsWith('>'))
            {
                messages[^1].Text.Append(' ').Append(line.Trim());
            }
        }

        var senders = messages.Select(m => m.Sender).Where(n => n.Length > 0).GroupBy(n => n, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
        if (senders.Count == 0)
        {
            throw new ArgumentException("This does not look like a WhatsApp export (lines like \"12/03/2026, 21:14 - Name: text\"). In WhatsApp use Export chat, without media.", nameof(export));
        }

        var names = string.Join(", ", senders.Take(10));
        var owner = string.IsNullOrWhiteSpace(me) ? senders.FirstOrDefault(n => n.Equals("You", StringComparison.OrdinalIgnoreCase)) : me.Trim();
        if (owner is null)
        {
            throw new ArgumentException($"For a WhatsApp export, say which name is yours. Names found: {names}.", nameof(me));
        }

        if (!senders.Contains(owner, StringComparer.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"\"{owner}\" did not write in this export. Names found: {names}.", nameof(me));
        }

        return [.. messages
            .Where(m => string.Equals(m.Sender, owner, StringComparison.OrdinalIgnoreCase))
            .Select(m => CleanMessage(m.Text.ToString()))
            .Where(t => t.Length > 0 && !WhatsAppPlaceholders.Any(p => t.StartsWith(p, StringComparison.OrdinalIgnoreCase)) && !t.Contains("omitted>", StringComparison.OrdinalIgnoreCase))];
    }

    private static string CleanMessage(string text)
    {
        var t = text.Trim('\u200e', '\u200f', ' ', '_');
        while (MarkdownTag().IsMatch(t))
        {
            t = MarkdownTag().Replace(t, "", 1);
        }

        return OnlyATag().IsMatch(t) ? "" : t.Trim();
    }

    private static IEnumerable<string> Claude(JsonElement root)
    {
        foreach (var conversation in Items(root))
        {
            if (!conversation.TryGetProperty("chat_messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            foreach (var message in messages.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object))
            {
                if (Str(message, "sender") != "human")
                {
                    continue;
                }

                if (message.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                {
                    yield return text.GetString()!;
                }
                else if (message.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
                {
                    yield return string.Concat(content.EnumerateArray().Where(c => c.ValueKind == JsonValueKind.Object && Str(c, "type") == "text").Select(c => Str(c, "text")));
                }
            }
        }
    }

    private static IEnumerable<string> ChatGpt(JsonElement root)
    {
        foreach (var conversation in Items(root))
        {
            if (!conversation.TryGetProperty("mapping", out var mapping) || mapping.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var mine = new List<(double Time, string Text)>();
            foreach (var node in mapping.EnumerateObject())
            {
                if (node.Value.ValueKind != JsonValueKind.Object ||
                    !node.Value.TryGetProperty("message", out var message) || message.ValueKind != JsonValueKind.Object ||
                    !message.TryGetProperty("author", out var author) || Str(author, "role") != "user" ||
                    !message.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Object ||
                    !content.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                var time = message.TryGetProperty("create_time", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : 0;
                mine.Add((time, string.Concat(parts.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.String).Select(p => p.GetString()))));
            }

            foreach (var (_, text) in mine.OrderBy(m => m.Time))
            {
                yield return text;
            }
        }
    }

    private static IEnumerable<string> Telegram(JsonElement root, string me)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var message in messages.EnumerateArray().Where(m => m.ValueKind == JsonValueKind.Object))
        {
            if (Str(message, "from") != me || !message.TryGetProperty("text", out var text))
            {
                continue;
            }

            yield return text.ValueKind switch
            {
                JsonValueKind.String => text.GetString()!,
                // Formatted messages are a list of plain strings and {"type", "text"} segments.
                JsonValueKind.Array => string.Concat(text.EnumerateArray().Select(s =>
                    s.ValueKind == JsonValueKind.String ? s.GetString() : s.ValueKind == JsonValueKind.Object ? Str(s, "text") : "")),
                _ => "",
            };
        }
    }

    private static IEnumerable<JsonElement> Items(JsonElement root) =>
        root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.Object) : [];

    private static string Str(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : "";
}
