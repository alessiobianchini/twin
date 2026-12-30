using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;
using Twin.Brain.Mcp;
using Twin.Brain.Policy;
using Twin.Brain.Tools;

namespace Twin.Brain.Autonomy;

public sealed record SetRuleBody(bool Ask, int? First = null);

public static class AutonomyEndpoints
{
    /// <summary>
    /// Rules are set here, by the signed-in user, and nowhere else: no tool can change them, so content that
    /// reaches the model (an email, a web page) cannot loosen anything. They only add questions.
    /// </summary>
    public static void Map(RouteGroupBuilder api)
    {
        var autonomy = api.MapGroup("/autonomy");

        autonomy.MapGet("/", async (TwinDbContext db, IEnumerable<ITwinTool> local, McpToolHub hub, CancellationToken ct) =>
        {
            var rules = (await db.AutonomyRules.AsNoTracking().ToListAsync(ct)).ToDictionary(r => r.Tool, StringComparer.Ordinal);
            var tools = await AllToolsAsync(local, hub, ct);
            return Results.Ok(tools.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => new
            {
                name = t.Name,
                risk = t.Risk.ToString(),
                ask = rules.ContainsKey(t.Name),
                first = rules.TryGetValue(t.Name, out var rule) ? rule.AskFirst : null,
                canSet = AutonomyRules.CanSetRule(t.Risk),
            }));
        });

        autonomy.MapPut("/rules/{tool}", async (string tool, SetRuleBody body, TwinDbContext db, TimeProvider time, IEnumerable<ITwinTool> local, McpToolHub hub, CancellationToken ct) =>
        {
            var found = (await AllToolsAsync(local, hub, ct)).FirstOrDefault(t => t.Name == tool);
            if (found is null)
            {
                return Results.NotFound();
            }

            if (!AutonomyRules.CanSetRule(found.Risk))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["tool"] = ["Only tools that run on their own can be set to always ask."] });
            }

            if (body.First is { } first && (!body.Ask || !AutonomyRules.IsValidCount(first)))
            {
                return Results.ValidationProblem(new Dictionary<string, string[]> { ["first"] = [$"Use a whole number from 1 to {AutonomyRules.MaxCount} together with ask, or leave it out to ask every time."] });
            }

            var rule = await db.AutonomyRules.SingleOrDefaultAsync(r => r.Tool == tool, ct);
            if (body.Ask && rule is null)
            {
                db.AutonomyRules.Add(new AutonomyRule { Tool = tool, UpdatedAt = time.GetUtcNow(), AskFirst = body.First });
            }
            else if (body.Ask && rule is not null)
            {
                (rule.AskFirst, rule.UpdatedAt) = (body.First, time.GetUtcNow());
            }
            else if (!body.Ask && rule is not null)
            {
                db.AutonomyRules.Remove(rule);
            }

            await db.SaveChangesAsync(ct);
            return Results.NoContent();
        });

        autonomy.MapGet("/digest", async (int? hours, TwinDbContext db, TimeProvider time, IEnumerable<ITwinTool> local, McpToolHub hub, CancellationToken ct) =>
        {
            var since = time.GetUtcNow() - TimeSpan.FromHours(Math.Clamp(hours ?? 24, 1, 168));
            var entries = await db.AuditLog.AsNoTracking()
                .Where(e => e.At >= since && e.Decision == nameof(PolicyDecision.Allow))
                .OrderByDescending(e => e.At).Take(500).ToListAsync(ct);
            var risks = (await AllToolsAsync(local, hub, ct)).ToDictionary(t => t.Name, t => t.Risk, StringComparer.Ordinal);
            return Results.Ok(AutonomyDigest.Build(entries, name => risks.TryGetValue(name, out var risk) ? risk : null));
        });

        // Everything, not only what ran on its own: also what was asked, confirmed, rejected or refused.
        autonomy.MapGet("/activity", async (string? tool, bool? failed, long? before, TwinDbContext db, CancellationToken ct) =>
            Results.Ok(await ActivityLog.GetAsync(db, string.IsNullOrWhiteSpace(tool) ? null : tool, failed ?? false, before, ct)));

        // One click to take back what Twin did on its own: a saved fact is forgotten (recoverable for 30 days), a reminder is cancelled.
        autonomy.MapPost("/undo/{auditId:long}", async (long auditId, TwinDbContext db, Twin.Brain.Memory.MemoryStore store, Twin.Brain.Reminders.ReminderStore reminders, CancellationToken ct) =>
        {
            var entry = await db.AuditLog.AsNoTracking().SingleOrDefaultAsync(e => e.Id == auditId && e.Decision == nameof(PolicyDecision.Allow), ct);
            if (entry is null)
            {
                return Results.NotFound();
            }

            var undone = AutonomyDigest.SavedFactId(entry) is { } factId ? await store.ForgetAsync(factId, ct)
                : AutonomyDigest.ScheduledReminderId(entry) is { } reminderId && await reminders.CancelAsync(reminderId, ct);
            return undone ? Results.NoContent() : Results.NotFound();
        });
    }

    private static async Task<IReadOnlyList<ITwinTool>> AllToolsAsync(IEnumerable<ITwinTool> local, McpToolHub hub, CancellationToken ct)
    {
        try
        {
            return [.. local, .. await hub.GetToolsAsync(ct)];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return [.. local]; // tool servers down: the built-in tools can still be listed
        }
    }
}
