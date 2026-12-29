using Microsoft.EntityFrameworkCore;
using Twin.Brain.Agent;
using Twin.Brain.Data;
using Twin.Brain.Episodes;

namespace Twin.Brain.Tests;

public class ConversationDeletionTests
{
    private static Guid Seed(TwinDbContext db, string externalId)
    {
        var id = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        db.Conversations.Add(new Conversation { Id = id, Channel = "telegram", CreatedAt = now });
        db.Messages.Add(new ConversationMessage { ConversationId = id, Sequence = 0, Role = "user", ContentJson = """[{"type":"text","text":"Hello"}]""", CreatedAt = now });
        db.PendingActions.Add(new PendingAction { Id = Guid.CreateVersion7(), ConversationId = id, ToolName = "send_email", InputJson = "{}", CreatedAt = now });
        db.Episodes.Add(new Episode { Id = Guid.CreateVersion7(), ConversationId = id, ConversationStartedAt = now, CreatedAt = now, Summary = "A greeting." });
        db.ChannelBindings.Add(new ChannelBinding { Channel = "telegram", ExternalId = externalId, ConversationId = id, UpdatedAt = now });
        db.AuditLog.Add(new AuditEntry { ConversationId = id, ToolName = "send_email", InputJson = "{}", Decision = "Asked", At = now });
        return id;
    }

    [PostgresFact]
    public async Task Deleting_a_conversation_removes_what_belongs_to_it_and_nothing_else()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var gone = Seed(db, "1");
        var kept = Seed(db, "2");
        await db.SaveChangesAsync();

        Assert.True(await ConversationHistory.DeleteAsync(db, gone, default));

        await using var after = database.NewContext();
        Assert.Equal([kept], await after.Conversations.Select(c => c.Id).ToListAsync());
        Assert.Equal([kept], await after.Messages.Select(m => m.ConversationId).ToListAsync());
        Assert.Equal([kept], await after.PendingActions.Select(a => a.ConversationId).ToListAsync());
        Assert.Equal([kept], await after.Episodes.Select(e => e.ConversationId).ToListAsync());
        Assert.Equal([kept], await after.ChannelBindings.Select(b => b.ConversationId).ToListAsync());
        Assert.Equal(2, await after.AuditLog.CountAsync());
    }

    [PostgresFact]
    public async Task Deleting_an_unknown_conversation_says_so()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        Assert.False(await ConversationHistory.DeleteAsync(db, Guid.CreateVersion7(), default));
    }
}
