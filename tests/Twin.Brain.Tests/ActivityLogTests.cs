using Twin.Brain.Autonomy;
using Twin.Brain.Data;

namespace Twin.Brain.Tests;

public class ActivityLogTests
{
    private static AuditEntry Entry(string tool, string decision = "Allow", bool isError = false, string? outcome = "done") => new()
    {
        ConversationId = Guid.NewGuid(), ToolName = tool, InputJson = "{}", Decision = decision, IsError = isError, Outcome = outcome,
        At = new DateTimeOffset(2026, 12, 30, 8, 0, 0, TimeSpan.Zero),
    };

    [PostgresFact]
    public async Task Every_call_is_reached_page_by_page_newest_first()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        for (var i = 0; i < ActivityLog.PageSize + 3; i++)
        {
            db.AuditLog.Add(Entry("list_events", outcome: new string('x', 1000)));
            await db.SaveChangesAsync();
        }

        var first = await ActivityLog.GetAsync(db, null, false, null, default);
        var second = await ActivityLog.GetAsync(db, null, false, first.Next, default);

        Assert.Equal(ActivityLog.PageSize, first.Items.Count);
        Assert.Equal(3, second.Items.Count);
        Assert.Null(second.Next);
        var ids = first.Items.Concat(second.Items).Select(i => i.Id).ToList();
        Assert.Equal(ids.OrderDescending(), ids);
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(first.Items, i => Assert.True(i.Outcome!.Length < 400));
    }

    [PostgresFact]
    public async Task It_can_be_narrowed_to_a_tool_or_to_what_failed()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        db.AuditLog.AddRange(Entry("send_email", "RequireConfirmation"), Entry("send_email", "Confirmed", isError: true), Entry("list_events", isError: true), Entry("remember"));
        await db.SaveChangesAsync();

        var email = await ActivityLog.GetAsync(db, "send_email", false, null, default);
        var failed = await ActivityLog.GetAsync(db, null, true, null, default);
        var both = await ActivityLog.GetAsync(db, "send_email", true, null, default);

        Assert.Equal(["Confirmed", "RequireConfirmation"], email.Items.Select(i => i.Decision).Order());
        Assert.Equal(["list_events", "send_email"], failed.Items.Select(i => i.Tool).Order());
        Assert.Equal("Confirmed", Assert.Single(both.Items).Decision);
        Assert.Equal(["list_events", "remember", "send_email"], both.Tools);
    }
}
