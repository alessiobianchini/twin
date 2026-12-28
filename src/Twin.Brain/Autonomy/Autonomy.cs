using Twin.Brain.Data;
using Twin.Brain.Policy;

namespace Twin.Brain.Autonomy;

/// <summary>What the user told Twin to always ask about. A rule can only make Twin more careful, never less.</summary>
public sealed class AutonomyRule
{
    public required string Tool { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }

    /// <summary>Null: ask every time. A number: ask only until the user has confirmed that many times, then run on its own again.</summary>
    public int? AskFirst { get; set; }
}

public static class AutonomyRules
{
    /// <summary>Only a tool that runs on its own (Write) can be set to "always ask". Reads are harmless, and dangerous tools always ask already.</summary>
    public static bool CanSetRule(ToolRisk risk) => risk == ToolRisk.Write;

    public const int MaxCount = 100;

    public static bool IsValidCount(int first) => first is >= 1 and <= MaxCount;

    /// <summary>The tools that ask now: every rule, except a "first N" rule whose N confirmations are already behind it.</summary>
    /// <param name="confirmedCounts">How many times the user confirmed each tool.</param>
    public static HashSet<string> ToolsToAsk(IEnumerable<AutonomyRule> rules, IReadOnlyDictionary<string, int> confirmedCounts) =>
        rules.Where(r => r.AskFirst is not { } first || confirmedCounts.GetValueOrDefault(r.Tool) < first).Select(r => r.Tool).ToHashSet(StringComparer.Ordinal);
}

/// <param name="AuditId">The audit entry, for the undo call.</param>
/// <param name="UndoFactId">Set when one click can undo it: the fact that was saved.</param>
/// <param name="UndoReminderId">Set when one click can undo it: the reminder that was scheduled.</param>
public sealed record DigestItem(DateTimeOffset At, string Tool, string? Summary, bool IsError, string Undo, long AuditId = 0, Guid? UndoFactId = null, Guid? UndoReminderId = null);

/// <summary>What Twin did without asking: the writes that ran on their own, newest first, each with a way back or the reason there is none.</summary>
public static class AutonomyDigest
{
    public const int MaxSummary = 160;

    public static IReadOnlyList<DigestItem> Build(IEnumerable<AuditEntry> entries, Func<string, ToolRisk?> riskOf) =>
        [.. entries
            .Where(e => e.Decision == nameof(PolicyDecision.Allow) && riskOf(e.ToolName) == ToolRisk.Write)
            .OrderByDescending(e => e.At)
            .Select(e => new DigestItem(e.At, e.ToolName, Shorten(e.Outcome), e.IsError, UndoFor(e.ToolName), e.Id, SavedFactId(e), ScheduledReminderId(e)))];

    /// <summary>The id of the reminder a successful <c>schedule_reminder</c> set (its outcome starts "Reminder {id} set"); null for anything else.</summary>
    public static Guid? ScheduledReminderId(AuditEntry entry)
    {
        const string prefix = "Reminder ";
        if (entry.ToolName != "schedule_reminder" || entry.IsError || entry.Outcome is not { } outcome || !outcome.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var end = outcome.IndexOf(' ', prefix.Length);
        return end > 0 && Guid.TryParse(outcome[prefix.Length..end], out var id) ? id : null;
    }

    /// <summary>The id of the fact a successful <c>remember</c> saved (its outcome starts "Saved fact {id}"); null for anything else.</summary>
    public static Guid? SavedFactId(AuditEntry entry)
    {
        const string prefix = "Saved fact ";
        if (entry.ToolName != "remember" || entry.IsError || entry.Outcome is not { } outcome || !outcome.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var end = outcome.IndexOfAny(['.', ' '], prefix.Length);
        var text = end < 0 ? outcome[prefix.Length..] : outcome[prefix.Length..end];
        return Guid.TryParse(text, out var id) ? id : null;
    }

    public static string UndoFor(string tool) => tool switch
    {
        "remember" => "Ask Twin to forget it (forget), or restore it within 30 days.",
        "supersede_fact" => "restore_memory brings the old fact back.",
        "forget" => "restore_memory, within 30 days.",
        "schedule_reminder" => "cancel_reminder",
        "cancel_reminder" => "Schedule it again.",
        _ => "This cannot be undone from Twin: check it where it was made.",
    };

    private static string? Shorten(string? text) =>
        text is null ? null : text.Length <= MaxSummary ? text : text[..MaxSummary] + "…";
}
