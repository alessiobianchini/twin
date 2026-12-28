using Microsoft.EntityFrameworkCore;
using Twin.Brain.Data;

namespace Twin.Brain.Tests;

public class ChannelBindingTests
{
    private static async Task<Guid> NewConversationAsync(TwinDbContext db)
    {
        var conversation = new Conversation { Id = Guid.CreateVersion7(), Channel = "telegram", CreatedAt = DateTimeOffset.UtcNow };
        db.Conversations.Add(conversation);
        await db.SaveChangesAsync();
        return conversation.Id;
    }

    [PostgresFact]
    public async Task A_chat_with_no_binding_has_no_conversation()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        Assert.Null(await ChannelBindings.GetAsync(db, "telegram", "42", default));
    }

    [PostgresFact]
    public async Task A_binding_survives_a_new_context_which_is_what_a_restart_is()
    {
        await using var database = await TestDatabase.CreateAsync();
        Guid conversation;
        await using (var first = database.NewContext())
        {
            conversation = await NewConversationAsync(first);
            Assert.True(await ChannelBindings.SetAsync(first, "telegram", "42", conversation, TimeProvider.System, default));
        }

        await using var second = database.NewContext();
        Assert.Equal(conversation, await ChannelBindings.GetAsync(second, "telegram", "42", default));
    }

    [PostgresFact]
    public async Task Setting_again_moves_the_chat_to_the_new_conversation_without_a_duplicate_row()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var a = await NewConversationAsync(db);
        var b = await NewConversationAsync(db);
        await ChannelBindings.SetAsync(db, "telegram", "42", a, TimeProvider.System, default);
        await ChannelBindings.SetAsync(db, "telegram", "42", b, TimeProvider.System, default);

        Assert.Equal(b, await ChannelBindings.GetAsync(db, "telegram", "42", default));
        Assert.Equal(1, db.ChannelBindings.Count());
    }

    [PostgresFact]
    public async Task Chats_and_channels_do_not_share_a_binding()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var a = await NewConversationAsync(db);
        await ChannelBindings.SetAsync(db, "telegram", "42", a, TimeProvider.System, default);

        Assert.Null(await ChannelBindings.GetAsync(db, "telegram", "43", default));
        Assert.Null(await ChannelBindings.GetAsync(db, "slack", "42", default));
    }

    [PostgresFact]
    public async Task Clearing_forgets_the_binding_so_the_next_message_starts_a_new_conversation()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var a = await NewConversationAsync(db);
        await ChannelBindings.SetAsync(db, "telegram", "42", a, TimeProvider.System, default);

        await ChannelBindings.ClearAsync(db, "telegram", "42", default);

        Assert.Null(await ChannelBindings.GetAsync(db, "telegram", "42", default));
        await ChannelBindings.ClearAsync(db, "telegram", "42", default); // clearing nothing is fine
    }

    [PostgresFact]
    public async Task A_binding_to_a_conversation_that_does_not_exist_is_refused()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();

        Assert.False(await ChannelBindings.SetAsync(db, "telegram", "42", Guid.NewGuid(), TimeProvider.System, default));
        Assert.Null(await ChannelBindings.GetAsync(db, "telegram", "42", default));
    }

    [Theory]
    [InlineData("", "42")]
    [InlineData("telegram", " ")]
    public async Task Empty_keys_are_refused(string channel, string id)
    {
        // The arguments are checked before any query, so this needs no database (the connection string is never used).
        await using var db = new TwinDbContext(new DbContextOptionsBuilder<TwinDbContext>().UseNpgsql("Host=unused").Options);

        await Assert.ThrowsAsync<ArgumentException>(() => ChannelBindings.GetAsync(db, channel, id, default));
    }
}
