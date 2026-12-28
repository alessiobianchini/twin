using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Twin.Brain.Memory;

public static class AuditRedaction
{
    public const string Placeholder = "[redacted]";

    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Input JSON with the values of the sensitive fields replaced, so personal text never reaches the audit log.</summary>
    public static string Redact(string inputJson, IReadOnlyCollection<string> sensitiveFields)
    {
        if (sensitiveFields.Count == 0)
        {
            return inputJson;
        }

        try
        {
            if (JsonNode.Parse(inputJson) is not JsonObject input)
            {
                return "{}";
            }

            RedactFields(input, sensitiveFields);
            return input.ToJsonString(Compact);
        }
        catch (JsonException)
        {
            // Better to lose the record of the input than to keep text that was meant to be redacted.
            return "{}";
        }
    }

    /// <summary>
    /// Message content (JSON array of blocks) with the sensitive inputs of every tool_use block replaced. The model's
    /// call is replayed from the database on later turns, so the personal text must not be stored there either.
    /// </summary>
    public static string RedactToolUses(string contentJson, Func<string, IReadOnlyCollection<string>> sensitiveFieldsOf)
    {
        if (JsonNode.Parse(contentJson) is not JsonArray blocks)
        {
            return contentJson;
        }

        var changed = false;
        foreach (var block in blocks.OfType<JsonObject>())
        {
            if (block["type"]?.GetValue<string>() != "tool_use" || block["input"] is not JsonObject input ||
                block["name"]?.GetValue<string>() is not { } name)
            {
                continue;
            }

            var fields = sensitiveFieldsOf(name);
            if (fields.Count > 0)
            {
                RedactFields(input, fields);
                changed = true;
            }
        }

        return changed ? blocks.ToJsonString(Compact) : contentJson;
    }

    private static void RedactFields(JsonObject input, IReadOnlyCollection<string> fields)
    {
        foreach (var field in fields)
        {
            if (input.ContainsKey(field))
            {
                input[field] = Placeholder;
            }
        }
    }
}

public static class RecallScrubber
{
    private static readonly JsonSerializerOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Message content (JSON array of blocks) without the recall line of a purged fact.</summary>
    public static string Scrub(string contentJson, Guid factId)
    {
        var marker = $"- [{factId}]";
        if (JsonNode.Parse(contentJson) is not JsonArray blocks)
        {
            return contentJson;
        }

        var changed = false;
        foreach (var block in blocks.OfType<JsonObject>())
        {
            if (block["text"]?.GetValue<string>() is not { } text || !text.Contains(marker, StringComparison.Ordinal))
            {
                continue;
            }

            block["text"] = string.Join('\n', text.Split('\n').Where(line => !line.StartsWith(marker, StringComparison.Ordinal)));
            changed = true;
        }

        return changed ? blocks.ToJsonString(Compact) : contentJson;
    }
}

public static class SecretScreen
{
    private const RegexOptions Options = RegexOptions.CultureInvariant | RegexOptions.Compiled;

    private static readonly Regex[] Patterns =
    [
        // IBAN, compact or in groups of four.
        new(@"\b[A-Z]{2}\d{2}[A-Z0-9]{11,30}\b", Options),
        new(@"\b[A-Z]{2}\d{2}(?: ?[A-Z0-9]{4}){3,7}\b", Options),
        // "password è x", "api key: x", "token = x", and up to four words in between ("la password del wifi dell'utente è x").
        new(@"\b(?:password|passwd|pwd|token|secret|api[ _-]?key|chiave|pin|otp)\b(?:\s+[\p{L}'’]+){0,4}\s*(?:è|e'|is|=|:)\s*\S{6,}", Options | RegexOptions.IgnoreCase),
        // "Authorization: Bearer <token>".
        new(@"\bbearer\s+[A-Za-z0-9._~+/=-]{16,}", Options | RegexOptions.IgnoreCase),
        // Well-known key prefixes and long opaque strings.
        new(@"\b(?:sk|pk|ghp|gho|xox[abp])[-_][A-Za-z0-9_-]{16,}", Options),
        new(@"\b(?=[A-Za-z0-9_-]*\d)(?=[A-Za-z0-9_-]*[A-Za-z])[A-Za-z0-9_-]{32,}\b", Options),
    ];

    private static readonly Regex CardCandidate = new(@"\b(?:\d[ -]?){13,19}\b", Options);

    /// <summary>Heuristic: IBAN, card numbers, passwords, API keys and tokens. A hit means "ask the user first", not "reject".</summary>
    public static bool LooksSensitive(string text) =>
        Patterns.Any(p => p.IsMatch(text)) ||
        CardCandidate.Matches(text).Any(m => PassesLuhn(m.Value.Where(char.IsDigit).ToArray()));

    private static bool PassesLuhn(char[] digits)
    {
        if (digits.Length is < 13 or > 19)
        {
            return false;
        }

        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i] - '0';
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
        }

        return sum % 10 == 0;
    }
}
