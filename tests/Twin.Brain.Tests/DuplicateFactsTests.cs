using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class DuplicateFactsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static DuplicateCandidate Fact(string text, float[]? vector, int day = 0, FactSource source = FactSource.User, string model = "m") =>
        new(Guid.NewGuid(), text, vector, model, T0.AddDays(day), source);

    [Fact]
    public void Facts_with_almost_the_same_meaning_form_one_group()
    {
        var a = Fact("Gioca al fantacalcio", [1f, 0f]);
        var b = Fact("Partecipa al fantacalcio", [0.99f, 0.05f]);
        var c = Fact("Ha un fratello", [0f, 1f]);

        var groups = DuplicateFacts.Find([a, b, c], threshold: 0.95);

        var group = Assert.Single(groups);
        Assert.Equal(new HashSet<Guid> { a.Id, b.Id }, group.Facts.Select(f => f.Id).ToHashSet());
    }

    [Fact]
    public void Facts_below_the_threshold_are_left_alone()
    {
        var groups = DuplicateFacts.Find([Fact("a", [1f, 0f]), Fact("b", [0.7f, 0.7f])], threshold: 0.95);

        Assert.Empty(groups);
    }

    [Fact]
    public void A_chain_of_similar_facts_is_one_group()
    {
        var a = Fact("a", [1f, 0f]);
        var b = Fact("b", [0.96f, 0.28f]);
        var c = Fact("c", [0.9f, 0.436f]); // close to b (0.986) but not to a (0.9)

        var groups = DuplicateFacts.Find([a, b, c], threshold: 0.95);

        Assert.Equal(3, Assert.Single(groups).Facts.Count);
    }

    [Fact]
    public void Vectors_of_different_models_or_lengths_are_never_compared()
    {
        var groups = DuplicateFacts.Find(
            [Fact("a", [1f, 0f], model: "x"), Fact("b", [1f, 0f], model: "y"), Fact("c", [1f, 0f, 0f], model: "x")], threshold: 0.95);

        Assert.Empty(groups);
    }

    [Fact]
    public void The_same_text_is_a_duplicate_even_without_vectors()
    {
        var groups = DuplicateFacts.Find([Fact("L'utente gioca a calcio.", null), Fact("  l'utente  GIOCA a calcio ", null), Fact("Altro", null)], threshold: 0.95);

        Assert.Equal(2, Assert.Single(groups).Facts.Count);
    }

    [Fact]
    public void The_suggested_one_to_keep_is_the_confirmed_one_then_the_oldest()
    {
        var oldUnverified = Fact("a", [1f, 0f], day: 0, source: FactSource.Unverified);
        var newConfirmed = Fact("b", [1f, 0f], day: 5, source: FactSource.Confirmed);
        var oldConfirmed = Fact("c", [1f, 0f], day: 2, source: FactSource.Confirmed);

        var group = Assert.Single(DuplicateFacts.Find([oldUnverified, newConfirmed, oldConfirmed], threshold: 0.95));

        Assert.Equal(oldConfirmed.Id, group.SuggestedKeep);
    }

    [Fact]
    public void Groups_are_listed_biggest_first()
    {
        var pair = new[] { Fact("p1", [1f, 0f]), Fact("p2", [1f, 0f]) };
        var trio = new[] { Fact("t1", [0f, 1f]), Fact("t2", [0f, 1f]), Fact("t3", [0f, 1f]) };

        var groups = DuplicateFacts.Find([.. pair, .. trio], threshold: 0.95);

        Assert.Equal([3, 2], groups.Select(g => g.Facts.Count));
    }

    [PostgresFact]
    public async Task Merging_forgets_the_others_and_keeps_the_chosen_one()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new MemoryStore(db, Microsoft.Extensions.Options.Options.Create(new MemoryOptions()), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<MemoryStore>.Instance);
        var keep = await store.RememberAsync("L'utente gioca al fantacalcio.", null, FactSource.User, default);
        var other = await store.RememberAsync("L'utente partecipa al fantacalcio.", null, FactSource.User, default);

        var forgotten = await store.MergeAsync(keep.Id, [other.Id, keep.Id], default);

        Assert.Equal(1, forgotten);
        var page = await store.ListAsync(null, includeForgotten: false, 0, 50, default);
        Assert.Equal(keep.Id, Assert.Single(page.Items).Id);
    }

    [PostgresFact]
    public async Task Merging_into_a_fact_that_does_not_exist_changes_nothing()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new MemoryStore(db, Microsoft.Extensions.Options.Options.Create(new MemoryOptions()), TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger<MemoryStore>.Instance);
        var fact = await store.RememberAsync("L'utente ha un cane.", null, FactSource.User, default);

        Assert.Null(await store.MergeAsync(Guid.NewGuid(), [fact.Id], default));

        Assert.Single((await store.ListAsync(null, includeForgotten: false, 0, 50, default)).Items);
    }
}
