using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class MemoryFactsAdminTests
{
    private static readonly Dictionary<string, float[]> Vectors = new()
    {
        ["Abito a Torino."] = [1f, 0f, 0f],
        ["Abito a Milano."] = [0f, 1f, 0f],
        ["Ho un gatto."] = [0f, 0f, 1f],
        ["twin"] = [1f, 1f, 1f], // the probe of the maintenance run
    };

    private static MemoryStore NewStore(Twin.Brain.Data.TwinDbContext db, ScriptedEmbeddings? embeddings = null) =>
        new(db, Options.Create(new MemoryOptions()), TimeProvider.System, NullLogger<MemoryStore>.Instance, embeddings ?? new ScriptedEmbeddings(Vectors));

    [PostgresFact]
    public async Task The_list_shows_live_facts_newest_first_with_where_they_came_from()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = NewStore(db);
        await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        await Task.Delay(5);
        await store.RememberAsync("Ho un gatto.", null, FactSource.Confirmed, default);

        var page = await store.ListAsync(null, includeForgotten: false, 0, 50, default);

        Assert.Equal(2, page.Total);
        Assert.Equal(["Ho un gatto.", "Abito a Torino."], page.Items.Select(f => f.Text));
        Assert.Equal(FactSource.Confirmed, page.Items[0].Source);
        Assert.All(page.Items, f => Assert.True(f.HasVector));
        Assert.All(page.Items, f => Assert.Null(f.ValidUntil));
    }

    [PostgresFact]
    public async Task The_list_shows_when_a_fact_expires()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var until = new DateTimeOffset(2030, 1, 2, 0, 0, 0, TimeSpan.Zero);
        await NewStore(db).RememberAsync("In Rome.", null, FactSource.User, default, validUntil: until);

        var page = await NewStore(db).ListAsync(null, false, 0, 50, default);

        Assert.Equal(until, page.Items.Single().ValidUntil);
    }

    [PostgresFact]
    public async Task The_list_filters_by_text_ignoring_case_and_wildcards_and_pages()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = NewStore(db, new ScriptedEmbeddings(new Dictionary<string, float[]>
        {
            ["Abito a Torino."] = [1f], ["Ho un gatto."] = [1f], ["Sconto del 100% sul gatto."] = [1f],
        }));
        await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        await store.RememberAsync("Ho un gatto.", null, FactSource.User, default);
        await store.RememberAsync("Sconto del 100% sul gatto.", null, FactSource.User, default);

        Assert.Equal(["Ho un gatto.", "Sconto del 100% sul gatto."], (await store.ListAsync("GATTO", false, 0, 50, default)).Items.Select(f => f.Text).Order());
        Assert.Single((await store.ListAsync("100%", false, 0, 50, default)).Items);
        Assert.All((await store.ListAsync("%", false, 0, 50, default)).Items, f => Assert.Contains("%", f.Text));
        Assert.Single((await store.ListAsync(null, false, 0, 1, default)).Items);
        Assert.Equal(3, (await store.ListAsync(null, false, 0, 1, default)).Total);
    }

    [PostgresFact]
    public async Task A_fact_remembers_the_versions_it_replaced_newest_first()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = NewStore(db);
        var a = await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        var b = await store.RememberAsync("Abito a Milano.", null, FactSource.User, default);
        var c = await store.RememberAsync("Abito a Roma.", null, FactSource.User, default);
        var other = await store.RememberAsync("Ho un gatto.", null, FactSource.User, default);
        Assert.True(await store.SupersedeAsync(a.Id, b.Id, default));
        Assert.True(await store.SupersedeAsync(b.Id, c.Id, default));

        Assert.Equal(["Abito a Milano.", "Abito a Torino."], (await store.HistoryAsync(c.Id, default)).Select(h => h.Text));
        Assert.Equal(["Abito a Torino."], (await store.HistoryAsync(b.Id, default)).Select(h => h.Text));
        Assert.Empty(await store.HistoryAsync(other.Id, default));
        Assert.NotNull((await store.HistoryAsync(c.Id, default))[0].ReplacedAt);
    }

    [PostgresFact]
    public async Task Forgotten_facts_are_hidden_unless_asked_and_can_be_restored()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = NewStore(db);
        var fact = await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        Assert.True(await store.ForgetAsync(fact.Id, default));

        Assert.Empty((await store.ListAsync(null, false, 0, 50, default)).Items);
        var shown = Assert.Single((await store.ListAsync(null, true, 0, 50, default)).Items);
        Assert.True(shown.Forgotten);
        Assert.True(await store.RestoreAsync(fact.Id, default));
        Assert.Single((await store.ListAsync(null, false, 0, 50, default)).Items);
    }

    [PostgresFact]
    public async Task Editing_changes_the_text_marks_it_confirmed_and_embeds_the_new_text()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = NewStore(db);
        var fact = await store.RememberAsync("Abito a Torino.", null, FactSource.Unverified, default);

        var edited = await store.UpdateTextAsync(fact.Id, "  Abito   a Milano.  ", default);

        Assert.Equal("Abito a Milano.", edited!.Text);
        Assert.Equal(FactSource.Confirmed, edited.Source);
        await using var check = database.NewContext();
        var stored = await check.MemoryFacts.FindAsync(fact.Id);
        Assert.Equal("Abito a Milano.", stored!.Text);
        Assert.Equal(new float[] { 0f, 1f, 0f }, stored.Embedding!.ToArray());
    }

    [PostgresFact]
    public async Task Editing_while_the_embedding_service_is_down_drops_the_stale_vector_so_maintenance_refills_it()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var embeddings = new ScriptedEmbeddings(Vectors);
        var store = NewStore(db, embeddings);
        var fact = await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);
        embeddings.FailAfter = 0;

        var edited = await store.UpdateTextAsync(fact.Id, "Abito a Milano.", default);

        Assert.Equal("Abito a Milano.", edited!.Text);
        await using var check = database.NewContext();
        Assert.Null((await check.MemoryFacts.FindAsync(fact.Id))!.Embedding);
        embeddings.FailAfter = int.MaxValue;
        await NewStore(check, embeddings).MaintainAsync(default);
        await using var after = database.NewContext();
        Assert.NotNull((await after.MemoryFacts.FindAsync(fact.Id))!.Embedding);
    }

    [PostgresFact]
    public async Task Editing_refuses_empty_text_secrets_and_forgotten_or_missing_facts()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = NewStore(db);
        var fact = await store.RememberAsync("Abito a Torino.", null, FactSource.User, default);

        await Assert.ThrowsAsync<ArgumentException>(() => store.UpdateTextAsync(fact.Id, "   ", default));
        await Assert.ThrowsAsync<ArgumentException>(() => store.UpdateTextAsync(fact.Id, "La mia password è hunter2hunter2 e il codice sk-abcdefghijklmnopqrstuvwxyz123456", default));
        Assert.Null(await store.UpdateTextAsync(Guid.NewGuid(), "Abito a Milano.", default));
        await store.ForgetAsync(fact.Id, default);
        Assert.Null(await store.UpdateTextAsync(fact.Id, "Abito a Milano.", default));
        Assert.Equal("Abito a Torino.", (await db.MemoryFacts.FindAsync(fact.Id))!.Text);
    }
}
