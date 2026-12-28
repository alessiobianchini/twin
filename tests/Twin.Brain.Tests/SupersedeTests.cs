using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Data;
using Twin.Brain.Memory;
using Twin.Brain.Tools;

namespace Twin.Brain.Tests;

public class SupersedeTests
{
    private static MemoryStore Store(TwinDbContext db, TimeProvider? time = null) =>
        new(db, Options.Create(new MemoryOptions()), time ?? TimeProvider.System, NullLogger<MemoryStore>.Instance);

    [PostgresFact]
    public async Task A_replaced_fact_is_hidden_from_the_list_but_kept_in_the_history()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db);
        var old = await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        var current = await store.RememberAsync("Abito a Milano.", null, FactSource.User, default);

        Assert.True(await store.SupersedeAsync(old.Id, current.Id, default));

        var active = await store.ListAsync(null, includeForgotten: false, 0, 50, default);
        Assert.Equal(["Abito a Milano."], active.Items.Select(i => i.Text));
        var history = await store.ListAsync(null, includeForgotten: true, 0, 50, default);
        Assert.Equal(2, history.Total);
        await using var check = database.NewContext();
        Assert.Equal(current.Id, (await check.MemoryFacts.SingleAsync(f => f.Id == old.Id)).SupersededById);
    }

    [PostgresFact]
    public async Task A_fact_cannot_replace_itself_or_a_missing_or_forgotten_one()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db);
        var a = await store.RememberAsync("Fatto A.", null, FactSource.User, default);
        var b = await store.RememberAsync("Fatto B.", null, FactSource.User, default);
        await store.ForgetAsync(b.Id, default);

        Assert.False(await store.SupersedeAsync(a.Id, a.Id, default));
        Assert.False(await store.SupersedeAsync(a.Id, Guid.NewGuid(), default));
        Assert.False(await store.SupersedeAsync(Guid.NewGuid(), a.Id, default));
        Assert.False(await store.SupersedeAsync(a.Id, b.Id, default));
        Assert.False(await store.SupersedeAsync(b.Id, a.Id, default));
    }

    [PostgresFact]
    public async Task Restoring_a_replaced_fact_brings_it_back_without_the_link()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db);
        var old = await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        var current = await store.RememberAsync("Abito a Milano.", null, FactSource.User, default);
        await store.SupersedeAsync(old.Id, current.Id, default);

        Assert.True(await store.RestoreAsync(old.Id, default));

        await using var check = database.NewContext();
        var restored = await check.MemoryFacts.SingleAsync(f => f.Id == old.Id);
        Assert.Null(restored.DeletedAt);
        Assert.Null(restored.SupersededById);
    }

    [PostgresFact]
    public async Task A_replaced_fact_outlives_a_forgotten_one_and_is_purged_after_a_year()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var now = DateTimeOffset.UtcNow;
        var store = Store(db);
        var old = await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        var current = await store.RememberAsync("Abito a Milano.", null, FactSource.User, default);
        var gone = await store.RememberAsync("Fatto da dimenticare.", null, FactSource.User, default);
        await store.SupersedeAsync(old.Id, current.Id, default);
        await store.ForgetAsync(gone.Id, default);

        await Store(db, new FixedTime(now + MemoryOptions.ForgetRetention + TimeSpan.FromDays(1))).MaintainAsync(default);
        await using (var check = database.NewContext())
        {
            Assert.Equal(["Abito a Milano.", "Abito a Torino."], (await check.MemoryFacts.Select(f => f.Text).ToListAsync()).Order());
        }

        await Store(db, new FixedTime(now + MemoryOptions.SupersededRetention + TimeSpan.FromDays(1))).MaintainAsync(default);
        await using var later = database.NewContext();
        Assert.Equal(["Abito a Milano."], await later.MemoryFacts.Select(f => f.Text).ToListAsync());
    }

    [Fact]
    public void Related_facts_are_listed_with_their_ids_and_how_to_replace_one()
    {
        var id = Guid.NewGuid();

        var text = MemoryText.FormatRelated([new RecalledFact(id, "Abito a Torino.", DateTimeOffset.UnixEpoch, 0.9)]);

        Assert.Contains($"[{id}] Abito a Torino.", text);
        Assert.Contains("supersede_fact", text);
        Assert.Null(MemoryText.FormatRelated([]));
    }
}

public class SupersedeToolTests
{
    private static MemoryStore Store(TwinDbContext db, params (string Text, float[] Vector)[] vectors) =>
        new(db, Options.Create(new MemoryOptions()), TimeProvider.System, NullLogger<MemoryStore>.Instance,
            new ScriptedEmbeddings(vectors.ToDictionary(v => v.Text, v => v.Vector)));

    private static IReadOnlyDictionary<string, System.Text.Json.JsonElement> Input(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => System.Text.Json.JsonSerializer.SerializeToElement(p.Value));

    [PostgresFact]
    public async Task Saving_a_fact_lists_the_related_ones_so_the_model_can_replace_one()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db, ("Abito a Torino.", [1f, 0f]), ("Abito a Milano.", [0.8f, 0.45f]), ("Amo il tè verde.", [0f, 1f]));
        var torino = await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        await store.RememberAsync("Amo il tè verde.", null, FactSource.User, default);
        var turn = new Twin.Brain.Agent.TurnContext { UserText = "Abito a Milano." };

        var result = await new RememberTool(store, turn, Options.Create(new MemoryOptions())).ExecuteAsync(Input(("fact", "Abito a Milano.")), default);

        Assert.Contains($"[{torino.Id}] Abito a Torino.", result);
        Assert.Contains("supersede_fact", result);
        Assert.DoesNotContain("tè verde", result);
    }

    [PostgresFact]
    public async Task Saving_a_fact_with_nothing_related_says_only_that_it_was_saved()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db, ("Amo il tè verde.", [0f, 1f]), ("Abito a Milano.", [1f, 0f]));
        await store.RememberAsync("Amo il tè verde.", null, FactSource.User, default);
        var turn = new Twin.Brain.Agent.TurnContext { UserText = "Abito a Milano." };

        var result = await new RememberTool(store, turn, Options.Create(new MemoryOptions())).ExecuteAsync(Input(("fact", "Abito a Milano.")), default);

        Assert.StartsWith("Saved fact", result);
        Assert.DoesNotContain("supersede_fact", result);
    }

    [PostgresFact]
    public async Task The_tool_replaces_a_fact_and_always_asks_the_user_first()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db);
        var old = await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        var current = await store.RememberAsync("Abito a Milano.", null, FactSource.User, default);
        var tool = new SupersedeFactTool(store, new Twin.Brain.Agent.TurnContext());
        var input = Input(("old_id", old.Id.ToString()), ("new_id", current.Id.ToString()));

        Assert.True(tool.RequiresConfirmation(input));
        var result = await tool.ExecuteAsync(input, default);

        Assert.Contains(old.Id.ToString(), result);
        Assert.Equal(["Abito a Milano."], (await store.ListAsync(null, false, 0, 10, default)).Items.Select(i => i.Text));
    }

    [PostgresFact]
    public async Task The_tool_refuses_ids_that_do_not_exist()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var tool = new SupersedeFactTool(Store(db), new Twin.Brain.Agent.TurnContext());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            tool.ExecuteAsync(Input(("old_id", Guid.NewGuid().ToString()), ("new_id", "not-a-guid")), default));
    }

    [PostgresFact]
    public async Task Saving_a_near_duplicate_saves_nothing_and_points_to_the_existing_fact()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = Store(db, ("Il mio gatto si chiama Briciola.", [1f, 0f]), ("Il gatto si chiama Briciola.", [0.99f, 0.05f]));
        var first = await store.RememberAsync("Il mio gatto si chiama Briciola.", null, FactSource.User, default);
        var turn = new Twin.Brain.Agent.TurnContext { UserText = "Il gatto si chiama Briciola." };

        var result = await new RememberTool(store, turn, Options.Create(new MemoryOptions())).ExecuteAsync(Input(("fact", "Il gatto si chiama Briciola.")), default);

        Assert.Contains($"Already remembered ({first.Id})", result);
        Assert.Equal(1, await db.MemoryFacts.CountAsync());
        Assert.Equal(0, turn.MemoryWrites);
    }
}
