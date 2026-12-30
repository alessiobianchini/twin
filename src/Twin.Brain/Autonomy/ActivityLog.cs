using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Autonomy;

/// <param name="Decision">"Allow" (ran on its own), "RequireConfirmation" (asked), "Confirmed", "Rejected" or "Deny".</param>
/// <param name="Outcome">The start of what the tool answered.</param>
public sealed record ActivityItem(long Id, DateTimeOffset At, string Tool, string Decision, bool IsError, string? Outcome);

/// <param name="Next">Pass it as <c>before</c> to get the older ones; null when there are none.</param>
/// <param name="Tools">Every tool in the log, for the filter.</param>
public sealed record ActivityPage(IReadOnlyList<ActivityItem> Items, long? Next, IReadOnlyList<string> Tools);

/// <summary>The audit log for its owner: every tool call, newest first.</summary>
public static class ActivityLog
{
    public const int PageSize = 50;
    private const int MaxOutcome = 300;

    public static async Task<ActivityPage> GetAsync(TwinDbContext db, string? tool, bool failedOnly, long? before, CancellationToken cancellationToken)
    {
        var tools = await db.AuditLog.Select(e => e.ToolName).Distinct().OrderBy(n => n).ToListAsync(cancellationToken);
        var items = await db.AuditLog
            .Where(e => (tool == null || e.ToolName == tool) && (!failedOnly || e.IsError) && (before == null || e.Id < before))
            .OrderByDescending(e => e.Id)
            .Take(PageSize + 1)
            .Select(e => new ActivityItem(e.Id, e.At, e.ToolName, e.Decision, e.IsError,
                e.Outcome != null && e.Outcome.Length > MaxOutcome ? e.Outcome.Substring(0, MaxOutcome) + "…" : e.Outcome))
            .ToListAsync(cancellationToken);
        var more = items.Count > PageSize;
        return new(more ? items[..PageSize] : items, more ? items[PageSize - 1].Id : null, tools);
    }
}
