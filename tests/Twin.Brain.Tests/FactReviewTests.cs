using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Twin.Brain.Memory;

namespace Twin.Brain.Tests;

public class FactReviewTests
{
    private static readonly Dictionary<string, float[]> Vectors = new()
    {
        ["Abito a Milano."] = [1f, 0f, 0f],
        ["Il gatto si chiama Briciola."] = [0f, 1f, 0f],
        ["Il codice del garage è quattro cinque."] = [0f, 0f, 1f],
    };

    [Fact]
    public void Review_is_the_default_way_extracted_facts_are_handled() =>
        Assert.Equal(ExtractionMode.Review, new MemoryOptions().ExtractionMode);

    [PostgresFact]
    public async Task Extracted_facts_wait_for_review_with_the_message_as_source_and_become_facts_only_when_accepted()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new MemoryStore(db, Options.Create(new MemoryOptions()), TimeProvider.System, NullLogger<MemoryStore>.Instance, new ScriptedEmbeddings(Vectors));
        var queue = new CandidateQueue(db, store, TimeProvider.System);
        const string message = "Il mio gatto si chiama Briciola, ricordatelo.";

        var queued = await FactReview.QueueAsync(queue, ["Il gatto si chiama Briciola."], message, default);

        Assert.Equal(1, queued);
        Assert.Equal(0, await db.MemoryFacts.CountAsync());
        var candidate = await db.MemoryCandidates.SingleAsync();
        Assert.Equal((CandidateStatus.Pending, "chat", "chat message", message, 0.8), (candidate.Status, candidate.SourceKind, candidate.SourceRef, candidate.Excerpt, candidate.Confidence));

        var fact = await queue.AcceptAsync(candidate.Id, null, default);

        Assert.Equal("Il gatto si chiama Briciola.", fact!.Text);
    }

    [PostgresFact]
    public async Task A_fact_that_shares_nothing_with_the_message_has_a_lower_confidence_and_known_facts_are_not_queued()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var db = database.NewContext();
        var store = new MemoryStore(db, Options.Create(new MemoryOptions()), TimeProvider.System, NullLogger<MemoryStore>.Instance, new ScriptedEmbeddings(Vectors));
        await store.RememberAsync("Abito a Milano.", null, FactSource.User, default);
        var queue = new CandidateQueue(db, store, TimeProvider.System);

        var queued = await FactReview.QueueAsync(queue, ["Abito a Milano.", "Il codice del garage è quattro cinque."], "Che tempo farà domani a Roma?", default);

        Assert.Equal(1, queued);
        Assert.Equal(0.4, (await db.MemoryCandidates.SingleAsync(c => c.Status == CandidateStatus.Pending)).Confidence);
    }
}
