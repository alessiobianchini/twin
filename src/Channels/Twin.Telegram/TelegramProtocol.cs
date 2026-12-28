using System.Globalization;

namespace Twin.Telegram;

/// <summary>Pure helpers for the Telegram channel: allowlist, confirmation buttons, message size limits.</summary>
public static class TelegramProtocol
{
    /// <summary>Telegram's maximum text length for one message.</summary>
    public const int MaxMessageLength = 4096;

    private const string ConfirmPrefix = "c:";
    private const string RejectPrefix = "r:";

    /// <summary>Parses "123, -456" into chat ids. Throws on invalid entries so a typo fails at startup.</summary>
    public static IReadOnlySet<long> ParseAllowedChatIds(string? csv) =>
        (csv ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(id => long.Parse(id, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture))
            .ToHashSet();

    public static string FormatActionCallback(Guid actionId, bool confirm) =>
        (confirm ? ConfirmPrefix : RejectPrefix) + actionId.ToString("N");

    public static bool TryParseActionCallback(string? data, out Guid actionId, out bool confirm)
    {
        actionId = Guid.Empty;
        confirm = data?.StartsWith(ConfirmPrefix, StringComparison.Ordinal) == true;
        var known = confirm || data?.StartsWith(RejectPrefix, StringComparison.Ordinal) == true;
        return known && Guid.TryParseExact(data![ConfirmPrefix.Length..], "N", out actionId);
    }

    /// <summary>"s10:" + the reminder id: snooze that reminder for 10 minutes (the callback data may be 64 bytes at most).</summary>
    public static string FormatSnoozeCallback(Guid reminderId, int minutes) => $"s{minutes}:{reminderId:N}";

    public static bool TryParseSnoozeCallback(string? data, out Guid reminderId, out int minutes)
    {
        reminderId = Guid.Empty;
        minutes = 0;
        var colon = data?.IndexOf(':') ?? -1;
        return data is { Length: > 2 } && data[0] == 's' && colon > 1
            && int.TryParse(data[1..colon], NumberStyles.None, CultureInfo.InvariantCulture, out minutes) && minutes is >= 1 and <= 1440
            && Guid.TryParseExact(data[(colon + 1)..], "N", out reminderId);
    }

    public static string FormatCancelReminderCallback(Guid reminderId) => "x:" + reminderId.ToString("N");

    public static bool TryParseCancelReminderCallback(string? data, out Guid reminderId)
    {
        reminderId = Guid.Empty;
        return data?.StartsWith("x:", StringComparison.Ordinal) == true && Guid.TryParseExact(data[2..], "N", out reminderId);
    }

    public static string FormatDeleteDocumentCallback(Guid documentId) => "d:" + documentId.ToString("N");

    public static bool TryParseDeleteDocumentCallback(string? data, out Guid documentId)
    {
        documentId = Guid.Empty;
        return data?.StartsWith("d:", StringComparison.Ordinal) == true && Guid.TryParseExact(data[2..], "N", out documentId);
    }

    private const string AcceptPrefix = "m:";
    private const string DiscardPrefix = "n:";

    public static string FormatCandidateCallback(Guid candidateId, bool accept) =>
        (accept ? AcceptPrefix : DiscardPrefix) + candidateId.ToString("N");

    public static bool TryParseCandidateCallback(string? data, out Guid candidateId, out bool accept)
    {
        candidateId = Guid.Empty;
        accept = data?.StartsWith(AcceptPrefix, StringComparison.Ordinal) == true;
        var known = accept || data?.StartsWith(DiscardPrefix, StringComparison.Ordinal) == true;
        return known && Guid.TryParseExact(data![AcceptPrefix.Length..], "N", out candidateId);
    }

    /// <summary>The message that shows a proposed fact with where it comes from.</summary>
    public static string FormatCandidate(string text, string? excerpt, string? sourceRef, BotText messages)
    {
        var lines = new List<string> { $"{messages.CandidateQuestion}\n{Clip(text, 500)}" };
        if (!string.IsNullOrWhiteSpace(excerpt))
        {
            lines.Add(string.Format(CultureInfo.InvariantCulture, messages.CandidateSource, Clip(excerpt, 200)));
        }

        if (!string.IsNullOrWhiteSpace(sourceRef))
        {
            lines.Add($"({Clip(sourceRef, 100)})");
        }

        return string.Join("\n\n", lines);

        static string Clip(string value, int max) => value.Length <= max ? value : value[..(max - 1)] + "…";
    }

    /// <summary>Splits text into chunks of at most <paramref name="maxLength"/>, preferring line breaks.</summary>
    public static IReadOnlyList<string> SplitMessage(string text, int maxLength = MaxMessageLength)
    {
        List<string> chunks = [];
        var remaining = text;

        while (remaining.Length > maxLength)
        {
            var lineBreak = remaining.LastIndexOf('\n', maxLength);
            var cut = lineBreak > 0 ? lineBreak : maxLength;
            if (lineBreak <= 0 && cut > 1 && char.IsLowSurrogate(remaining[cut]))
            {
                cut--; // do not split a surrogate pair (emoji)
            }

            AddIfNotBlank(remaining[..cut]);
            remaining = remaining[(lineBreak > 0 ? cut + 1 : cut)..];
        }

        AddIfNotBlank(remaining);
        return chunks;

        void AddIfNotBlank(string chunk)
        {
            if (!string.IsNullOrWhiteSpace(chunk))
            {
                chunks.Add(chunk);
            }
        }
    }
}
